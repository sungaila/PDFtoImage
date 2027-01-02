using Microsoft.VisualStudio.TestTools.UnitTesting;
using PDFtoImage.Exceptions;
using SkiaSharp;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage.Tests
{
    [TestClass, DoNotParallelize]
    public sealed class PdfDocumentTests : TestBase
    {
        private static readonly byte[] SinglePdf = ReadPdf("SocialPreview.pdf");
        private static readonly byte[] MultiPdf = ReadPdf("Wikimedia_Commons_web.pdf");
        private static readonly RenderOptions Small = new(Dpi: 36);

        private CancellationToken Token => TestContext!.CancellationToken;
        private static byte[] ReadPdf(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "Assets", name));

        [TestMethod]
        public async Task ReusesInputAndKeepsSnapshotsAndBitmapsAlive()
        {
            using var stream = new TrackingStream(SinglePdf);
            var document = PdfDocument.Open(stream);
            var size = await document.GetPageSizeAsync(^1, Token);
            var snapshot = document.GetPageSizes();
            using var first = await document.ToImageAsync(options: Small, cancellationToken: Token);
            using var second = document.ToImage(^1, Small);

            Assert.AreEqual(1, stream.LengthReads);
            Assert.AreEqual(size, document.GetPageSize());
            Assert.AreEqual(size, snapshot[0]);
            Assert.AreEqual(first.Width, second.Width);

            await document.DisposeAsync();
            document.Dispose();
            Assert.AreEqual(1, stream.DisposeCount);
            Assert.AreEqual(size, snapshot[0]);
            Assert.IsGreaterThan(0, first.Width);
            Assert.ThrowsExactly<ObjectDisposedException>(() => _ = document.PageCount);
            Assert.ThrowsExactly<ObjectDisposedException>(() => document.GetPageSize());

            var facadeSnapshot = Conversion.GetPageSizes(SinglePdf);
            Assert.IsTrue(facadeSnapshot.IsReadOnly);
            Assert.AreEqual(size, facadeSnapshot[0]);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void OpenRetainsStreamOnlyAsRequested(bool leaveOpen)
        {
            using var valid = new TrackingStream(SinglePdf);
            using (var document = PdfDocument.Open(valid, leaveOpen))
                Assert.AreEqual(1, document.PageCount);

            using var invalid = new TrackingStream([1, 2, 3]);
            Assert.ThrowsExactly<PdfInvalidFormatException>(() => PdfDocument.Open(invalid, leaveOpen));
            Assert.AreEqual(leaveOpen ? 0 : 1, valid.DisposeCount);
            Assert.AreEqual(leaveOpen ? 0 : 1, invalid.DisposeCount);
        }

        [TestMethod]
        public void OpenSupportsPasswordsAndExactMemorySlices()
        {
            var bytes = new byte[SinglePdf.Length + 8192];
            SinglePdf.CopyTo(bytes, 4096);
            using var arrayDocument = PdfDocument.Open(new ArraySegment<byte>(bytes, 4096, SinglePdf.Length));
            using var manager = new OpaqueMemory(bytes);
            using var memoryDocument = PdfDocument.Open(manager.Memory.Slice(4096, SinglePdf.Length));
            using var bitmap = memoryDocument.ToImage(options: Small);
            Assert.AreEqual(arrayDocument.GetPageSize(), memoryDocument.GetPageSize());
            Assert.IsGreaterThan(0, bitmap.Width);

            var encrypted = ReadPdf("SocialPreview with password 123456 (AES-256).pdf");
            Assert.ThrowsExactly<PdfPasswordProtectedException>(() => PdfDocument.Open(encrypted));
            using var unlocked = PdfDocument.Open(encrypted, password: "123456");
            Assert.AreEqual(1, unlocked.PageCount);
            Assert.ThrowsExactly<ArgumentNullException>(() => PdfDocument.Open((byte[])null!));
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task OpenAsyncHonorsOwnershipOnCancellationAndFailure(bool leaveOpen)
        {
            using var canceled = new TrackingStream(SinglePdf);
            using var invalid = new TrackingStream([1, 2, 3]);
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                IPdfDocument.OpenAsync(canceled, leaveOpen, cancellationToken: new CancellationToken(true)));
            await Assert.ThrowsAsync<PdfException>(() =>
                PdfDocument.OpenAsync(invalid, leaveOpen, cancellationToken: Token));
            Assert.AreEqual(leaveOpen ? 0 : 1, canceled.DisposeCount);
            Assert.AreEqual(leaveOpen ? 0 : 1, invalid.DisposeCount);
        }

        [TestMethod]
        public async Task DisposeAsyncReturnsWhileAnotherDocumentIsRendering()
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            using var stream = new TrackingStream(MultiPdf);
            await using var rendering = await PdfDocument.OpenAsync(stream, leaveOpen: true, cancellationToken: Token);
            await using var idle = await PdfDocument.OpenAsync(SinglePdf, cancellationToken: Token);
            stream.BeforeRead = () =>
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(15), Token))
                    throw new TimeoutException("The render was not released.");
            };
            var render = rendering.ToImageAsync(^1, Small, Token);
            try
            {
                Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10), Token));
                // Observe the return of DisposeAsync separately from completion of the close.
                var call = Task.Run(() => idle.DisposeAsync(), Token);
                Assert.AreSame(call, await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(5), Token)));
                var close = await call;
                Assert.IsFalse(close.IsCompleted);
                release.Set();
                await close;
            }
            finally
            {
                release.Set();
                using var result = await render;
            }
        }

        [TestMethod]
        public async Task AsyncDisposalWaitsForRenderAndCancelsQueuedAccess()
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            using var stream = new TrackingStream(MultiPdf);
            await using var document = PdfDocument.Open(stream);
            using var queuedCancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
            stream.BeforeRead = () =>
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(15), Token))
                    throw new TimeoutException("The render was not released.");
            };
            var render = document.ToImageAsync(^1, Small, Token);
            Task? closing = null;
            try
            {
                Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10), Token));
                var queued = document.GetPageSizeAsync(cancellationToken: queuedCancellation.Token);
                queuedCancellation.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(() => queued);
                closing = document.DisposeAsync().AsTask();
                Assert.IsFalse(closing.IsCompleted);
                Assert.AreEqual(0, stream.DisposeCount);
                await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => document.ToImageAsync(options: Small, cancellationToken: Token));
            }
            finally
            {
                release.Set();
                using var result = await render;
                if (closing != null)
                    await closing;
            }

            Assert.AreEqual(1, stream.DisposeCount);
        }

        [TestMethod]
        public async Task PausedEnumerationDoesNotKeepDocumentOpen()
        {
            using var stream = new TrackingStream(MultiPdf);
            await using var document = PdfDocument.Open(stream);
            var enumerator = document.ToImagesAsync(0..2, Small, Token).GetAsyncEnumerator(Token);
            try
            {
                Assert.IsTrue(await enumerator.MoveNextAsync());
                using var rendered = enumerator.Current;
                await document.DisposeAsync();
                Assert.IsGreaterThan(0, rendered.Width);
                await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => enumerator.MoveNextAsync().AsTask());
            }
            finally
            {
                await enumerator.DisposeAsync();
            }
        }

        [TestMethod]
        public async Task RejectsDirectReentrancyFromPdfiumRead()
        {
            const string childVariable = "PDFTOIMAGE_TEST_DOCUMENT_REENTRANCY";
            if (Environment.GetEnvironmentVariable(childVariable) != "1")
            {
                await TestUtils.RunInChildAsync($"{typeof(PdfDocumentTests).FullName}.{nameof(RejectsDirectReentrancyFromPdfiumRead)}", childVariable);
                return;
            }

            using var stream = new TrackingStream(MultiPdf);
            using var document = PdfDocument.Open(stream);
            Exception? disposeError = null;
            Exception? queryError = null;
            stream.BeforeRead = () =>
            {
                stream.BeforeRead = null;
                try { document.Dispose(); }
                catch (Exception exception) { disposeError = exception; }
                try { document.GetPageSize(^1); }
                catch (Exception exception) { queryError = exception; }
            };

            using var result = document.ToImage(^1, Small);
            Assert.IsInstanceOfType<InvalidOperationException>(disposeError);
            Assert.IsInstanceOfType<InvalidOperationException>(queryError);
            Assert.IsGreaterThan(0, result.Width);
        }

        [TestMethod]
        public async Task SavesRequestedPagesAndLeavesOwnedDestinationsAsSpecified()
        {
            var outputs = new List<MemoryStream>();
            var observed = new List<PdfPageOutputContext>();
            var firstContext = new PdfPageOutputContext(SourceIndex: 2, OutputIndex: 0);
            var (sourceIndex, outputIndex) = firstContext;
            Assert.AreEqual(2, sourceIndex);
            Assert.AreEqual(0, outputIndex);

            await Conversion.SaveJpegsAsync(page =>
            {
                observed.Add(page);
                var stream = new MemoryStream();
                outputs.Add(stream);
                return stream;
            }, MultiPdf, pages: [2, 0, 2], leaveOutputOpen: true, options: Small, quality: 85, cancellationToken: Token);

            Assert.AreSequenceEqual([firstContext, new PdfPageOutputContext(0, 1), new PdfPageOutputContext(2, 2)], observed);
            await using var document = PdfDocument.Open(MultiPdf);
            try
            {
                for (var index = 0; index < outputs.Count; index++)
                {
                    using var expected = new MemoryStream();
                    await document.SaveJpegAsync(expected, observed[index].SourceIndex, Small, 85, Token);
                    Assert.AreSequenceEqual(expected.ToArray(), outputs[index].ToArray());
                    Assert.IsTrue(outputs[index].CanWrite);
                }
            }
            finally
            {
                foreach (var output in outputs)
                    output.Dispose();
            }

            var destination = new MemoryStream();
            await document.SavePngsAsync(_ => destination, 0..1, options: Small, cancellationToken: Token);
            Assert.IsFalse(destination.CanWrite);
            Assert.IsGreaterThan(0, destination.ToArray().Length);
            await document.SaveWebpsAsync(_ => throw new AssertFailedException("No output expected."), 0..0, cancellationToken: Token);
        }

        [TestMethod]
        public async Task StopsAtWriteFailureAndKeepsTheOriginalException()
        {
            await using var document = PdfDocument.Open(MultiPdf);
            using var written = new MemoryStream();
            var failing = new FailingOutput();
            var requests = new List<int>();

            var error = await Assert.ThrowsExactlyAsync<IOException>(() => document.SavePngsAsync(page =>
            {
                requests.Add(page.OutputIndex);
                return page.OutputIndex == 0 ? written : failing;
            }, pages: [0, 1, 2], options: Small, cancellationToken: Token));

            Assert.AreSame(failing.WriteError, error);
            Assert.AreEqual(1, failing.DisposeCount);
            Assert.AreSequenceEqual([0, 1], requests);
            Assert.IsGreaterThan(0, written.ToArray().Length);
            Assert.IsGreaterThan(0, document.PageCount);
        }

        [TestMethod]
        public async Task InvalidSelectionAndCancellationDoNotRequestDestinations()
        {
            await using var document = PdfDocument.Open(SinglePdf);
            await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => document.SaveJpegsAsync(
                _ => throw new AssertFailedException("No output expected."), pages: [0, 1], options: Small, cancellationToken: Token));
            using var input = new TrackingStream(SinglePdf);
            await Assert.ThrowsAsync<OperationCanceledException>(() => Conversion.SaveWebpsAsync(
                _ => throw new AssertFailedException("No output expected."), input, cancellationToken: new CancellationToken(true)));
            Assert.AreEqual(1, input.DisposeCount);
        }

        private sealed class TrackingStream(byte[] data) : MemoryStream(data, writable: false)
        {
            internal int DisposeCount;
            internal int LengthReads;
            internal Action? BeforeRead;
            public override long Length
            {
                get
                {
                    LengthReads++;
                    return base.Length;
                }
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                BeforeRead?.Invoke();
                return base.Read(buffer, offset, count);
            }

#if !NETFRAMEWORK
            public override int Read(Span<byte> buffer)
            {
                BeforeRead?.Invoke();
                return base.Read(buffer);
            }
#endif

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                    DisposeCount++;

                base.Dispose(disposing);
            }
        }

        private sealed class OpaqueMemory(byte[] bytes) : MemoryManager<byte>
        {
            public override Span<byte> GetSpan() => bytes;
            public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
            public override void Unpin() => throw new NotSupportedException();
            protected override void Dispose(bool disposing) { }
        }

        private sealed class FailingOutput : MemoryStream, IAsyncDisposable
        {
            internal IOException WriteError { get; } = new("The write failed.");
            internal int DisposeCount;

            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                Task.FromException(WriteError);

#if !NETFRAMEWORK
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
                new(Task.FromException(WriteError));

            public override ValueTask DisposeAsync()
#else
            public ValueTask DisposeAsync()
#endif
            {
                DisposeCount++;
                base.Dispose();
                throw new IOException("Disposal also failed.");
            }
        }
    }
}
