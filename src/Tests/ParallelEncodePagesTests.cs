#if NET11_0_OR_GREATER
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PDFtoImage.Parallel;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage.Tests
{
    [TestClass, DoNotParallelize]
    public sealed class ParallelEncodePagesTests : TestBase
    {
        private static readonly byte[] Pdf = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "Assets", "Wikimedia_Commons_web.pdf"));
        private static readonly RenderOptions Small = new(Dpi: 36);

        private CancellationToken Token => TestContext!.CancellationToken;
        private static MemoryStream OpenPdf() => new(Pdf, writable: false);

        [TestMethod]
        [DataRow(ProcessorTransferMode.Ipc)]
        [DataRow(ProcessorTransferMode.MemoryMappedFile)]
        public async Task WritesEncodedPagesInOrderAndKeepsWorkerReusable(ProcessorTransferMode transferMode)
        {
            await using IParallelPdfProcessor processor = new ParallelPdfProcessor(new ProcessorOptions
            {
                WorkerCount = 2,
                TransferMode = transferMode
            });
            var requested = new List<PdfPageOutputContext>();
            var outputs = new List<MemoryStream>();
            using var input = OpenPdf();
            await processor.EncodePagesAsync(input, page =>
            {
                requested.Add(page);
                var stream = new MemoryStream();
                outputs.Add(stream);
                return stream;
            }, ImageEncodingFormat.Webp, pages: [2, 0, 2], leaveOpen: true, options: Small,
                encodingOptions: new() { Quality = 85 }, cancellationToken: Token);

            Assert.IsTrue(input.CanRead);
            CollectionAssert.AreEqual(new[] { new PdfPageOutputContext(2, 0), new PdfPageOutputContext(0, 1),
                new PdfPageOutputContext(2, 2) }, requested);
            for (var index = 0; index < outputs.Count; index++)
            {
                Assert.IsFalse(outputs[index].CanWrite);
                using var expected = new MemoryStream();
                await processor.EncodeAsync(OpenPdf(), expected, ImageEncodingFormat.Webp, requested[index].SourceIndex,
                    options: Small, encodingOptions: new() { Quality = 85 }, cancellationToken: Token);
                CollectionAssert.AreEqual(expected.ToArray(), outputs[index].ToArray());
            }
        }

        [TestMethod]
        [DataRow(ProcessorTransferMode.Ipc)]
        [DataRow(ProcessorTransferMode.MemoryMappedFile)]
        public async Task StopsAfterCancellationDuringOutput(ProcessorTransferMode transferMode)
        {
            await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 2, TransferMode = transferMode });
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
            using var first = new MemoryStream();
            var interrupted = new CancellingOutput(cancellation);
            var requests = new List<int>();
            await Assert.ThrowsAsync<OperationCanceledException>(() => processor.EncodePagesAsync(OpenPdf(), context =>
            {
                requests.Add(context.OutputIndex);
                return context.OutputIndex == 0 ? first : interrupted;
            }, ImageEncodingFormat.Png, 0..3, leaveOutputOpen: true, options: Small, cancellationToken: cancellation.Token));

            CollectionAssert.AreEqual(new[] { 0, 1 }, requests);
            Assert.IsTrue(first.CanWrite);
            Assert.IsTrue(interrupted.CanWrite);
            using var image = SKBitmap.Decode(first.ToArray());
            Assert.IsGreaterThan(0, image.Width);
            Assert.IsGreaterThan(0, await processor.GetPageCountAsync(OpenPdf(), cancellationToken: Token));
            interrupted.Dispose();
        }

        [TestMethod]
        public async Task DestinationCleanupDoesNotReplaceWriteFailure()
        {
            await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 2 });
            var failed = new FailingOutput();
            var calls = 0;
            var failure = await Assert.ThrowsExactlyAsync<IOException>(() => processor.EncodePagesAsync(
                OpenPdf(), _ => { calls++; return failed; }, ImageEncodingFormat.Jpeg, 0..3, options: Small, cancellationToken: Token));

            Assert.AreSame(failed.Failure, failure);
            Assert.AreEqual(1, calls);
            Assert.AreEqual(1, failed.DisposeCount);
            Assert.IsGreaterThan(0, await processor.GetPageCountAsync(OpenPdf(), cancellationToken: Token));
        }

        private sealed class CancellingOutput(CancellationTokenSource cancellation) : MemoryStream
        {
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                cancellation.Cancel();
                return ValueTask.FromCanceled(cancellationToken);
            }
        }

        private sealed class FailingOutput : MemoryStream
        {
            internal IOException Failure { get; } = new("The write failed.");
            internal int DisposeCount;

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
                ValueTask.FromException(Failure);

            public override ValueTask DisposeAsync()
            {
                DisposeCount++;
                base.Dispose();
                throw new IOException("Disposal also failed.");
            }
        }
    }
}
#endif
