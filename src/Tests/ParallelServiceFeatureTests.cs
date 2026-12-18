#if NET11_0_OR_GREATER
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PDFtoImage.Parallel;
using PDFtoImage.Parallel.Internals;
using SkiaSharp;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage.Tests
{
    [TestClass, DoNotParallelize]
    public sealed class ParallelServiceFeatureTests : TestBase
    {
        private static readonly string PdfPath = Path.Combine(AppContext.BaseDirectory, "..", "Assets", "Wikimedia_Commons_web.pdf");
        private static readonly byte[] Pdf = File.ReadAllBytes(PdfPath);
        private static readonly RenderOptions Small = new(Dpi: 40);

        private CancellationToken Token => TestContext!.CancellationToken;

        private static MemoryStream OpenPdf() => new(Pdf, writable: false);

        [TestMethod]
        public void NewOptionsHaveExpectedDefaultsAndRejectNonpositiveValues()
        {
            var defaults = new ProcessorOptions();
            Assert.IsNull(defaults.MaxPdfBytes);
            Assert.IsNull(defaults.MaxPageCount);
            Assert.IsNull(defaults.MaxRenderPixels);
            Assert.IsNull(defaults.MaxBitmapBytes);
            Assert.IsNull(defaults.MaxParallelismPerDocument);
            Assert.IsNull(defaults.MaxWorkerLifetime);
            Assert.IsNull(defaults.QueueTimeout);
            Assert.IsNull(defaults.RenderTimeout);
            Assert.AreEqual(TimeSpan.FromSeconds(30), defaults.WorkerStartupTimeout);

            foreach (var options in new ProcessorOptions[]
            {
                new() { MaxPdfBytes = 0 },
                new() { MaxPdfBytes = -1 },
                new() { MaxPageCount = 0 },
                new() { MaxPageCount = -1 },
                new() { MaxRenderPixels = 0 },
                new() { MaxRenderPixels = -1 },
                new() { MaxBitmapBytes = 0 },
                new() { MaxBitmapBytes = -1 },
                new() { MaxParallelismPerDocument = 0 },
                new() { MaxParallelismPerDocument = -1 },
                new() { WorkerStartupTimeout = TimeSpan.Zero },
                new() { WorkerStartupTimeout = Timeout.InfiniteTimeSpan },
                new() { WorkerStartupTimeout = TimeSpan.FromMilliseconds(uint.MaxValue) },
                new() { QueueTimeout = TimeSpan.Zero },
                new() { QueueTimeout = TimeSpan.FromSeconds(-1) },
                new() { QueueTimeout = TimeSpan.FromMilliseconds(uint.MaxValue) },
                new() { RenderTimeout = TimeSpan.Zero },
                new() { RenderTimeout = Timeout.InfiniteTimeSpan },
                new() { RenderTimeout = TimeSpan.FromMilliseconds(uint.MaxValue) },
                new() { MaxWorkerLifetime = Timeout.InfiniteTimeSpan },
                new() { MaxWorkerLifetime = TimeSpan.Zero }
            })
            {
                Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ParallelPdfProcessor(options));
            }
        }

        [TestMethod]
        public async Task WarmupReplacesAnExitedWorkerBeforeAcceptingNewWork()
        {
            await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });

            await processor.WarmupAsync(Token);

            using var worker = Process.GetProcessById(processor.WorkerProcessIds.Single());

            if (OperatingSystem.IsWindows())
            {
                // Wait for the process handle to be signaled before probing it from a different handle.
                var handle = worker.SafeHandle;

                worker.Kill();
                Assert.IsTrue(handle.TryWaitForExit(TimeSpan.FromSeconds(10), out _));
            }
            else
            {
                worker.Kill();
                await worker.WaitForExitAsync(Token);
            }

            await processor.WarmupAsync(Token);

            var replacement = processor.WorkerProcessIds.Single();

            Assert.AreNotEqual(worker.Id, replacement);
            Assert.AreEqual(Conversion.GetPageCount(Pdf), await processor.GetPageCountAsync(OpenPdf(), cancellationToken: Token));
            Assert.AreEqual(replacement, processor.WorkerProcessIds.Single());
        }

        [TestMethod]
        [DataRow(ProcessorTransferMode.Ipc)]
        [DataRow(ProcessorTransferMode.MemoryMappedFile)]
        public async Task InclusiveLimitsAndMetadataMatchSerialConversion(ProcessorTransferMode mode)
        {
            var sizes = Conversion.GetPageSizes(Pdf);
            using var expected = Conversion.ToImage(Pdf, options: Small);
            var directory = Directory.CreateTempSubdirectory("PDFtoImage.Tests.");
            try
            {
                await using var processor = new ParallelPdfProcessor(new ProcessorOptions
                {
                    WorkerCount = 1,
                    TransferMode = mode,
                    TempDirectory = directory.FullName,
                    MaxPdfBytes = Pdf.Length,
                    MaxPageCount = sizes.Count,
                    MaxRenderPixels = (long)expected.Width * expected.Height,
                    MaxBitmapBytes = expected.ByteCount,
                    WorkerStartupTimeout = null
                });
                IParallelPdfProcessor contract = processor;
                using var keepOpen = OpenPdf();
                Assert.AreEqual(sizes.Count, await contract.GetPageCountAsync(keepOpen, leaveOpen: true, priority: 31, cancellationToken: Token));
                Assert.IsTrue(keepOpen.CanRead);
                Assert.AreEqual(sizes[0], await contract.GetPageSizeAsync(OpenPdf(), 0, cancellationToken: Token));
                var owned = OpenPdf();
                Assert.AreEqual(sizes[^1], await contract.GetPageSizeAsync(owned, ^1, cancellationToken: Token));
                Assert.IsFalse(owned.CanRead);
                Assert.AreSequenceEqual(sizes, await contract.GetPageSizesAsync(OpenPdf(), cancellationToken: Token));
                await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => contract.GetPageSizeAsync(OpenPdf(), ^0, cancellationToken: Token));
                using var actual = await contract.ToImageAsync(int.MinValue, File.OpenRead(PdfPath), options: Small, cancellationToken: Token);
                TestUtils.AssertBitmapsEqual(expected, actual);
                Assert.IsEmpty(directory.GetFileSystemInfos());
            }
            finally
            {
                directory.Delete();
            }
        }

        [TestMethod]
        [DataRow(ProcessorTransferMode.Ipc)]
        [DataRow(ProcessorTransferMode.MemoryMappedFile)]
        public async Task LimitsRejectBeforeAllocationAndCleanUp(ProcessorTransferMode mode)
        {
            var directory = Directory.CreateTempSubdirectory("PDFtoImage.Tests.");
            try
            {
                var defaults = new ProcessorOptions { WorkerCount = 1, TransferMode = mode, TempDirectory = directory.FullName };
                await using (var processor = new ParallelPdfProcessor(defaults with { MaxPdfBytes = 16 }))
                {
                    var bytes = new NonSeekablePdf(Pdf);
                    var error = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() => processor.GetPageCountAsync(bytes, cancellationToken: Token));
                    Assert.AreEqual(ParallelConversionError.ResourceLimitExceeded, error.Error);
                    Assert.AreEqual(17L, bytes.BytesRead);
                    Assert.IsFalse(bytes.CanRead);
                    var fileError = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() => processor.GetPageCountAsync(File.OpenRead(PdfPath), cancellationToken: Token));
                    Assert.AreEqual(ParallelConversionError.ResourceLimitExceeded, fileError.Error);
                    Assert.IsEmpty(processor.WorkerProcessIds);
                }

                await using (var processor = new ParallelPdfProcessor(defaults with { MaxPageCount = 1 }))
                {
                    var error = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() => processor.GetPageSizesAsync(OpenPdf(), cancellationToken: Token));
                    Assert.AreEqual(ParallelConversionError.ResourceLimitExceeded, error.Error);
                }

                foreach (var limits in new[] { defaults with { MaxRenderPixels = 1 }, defaults with { MaxBitmapBytes = 1 } })
                {
                    await using var processor = new ParallelPdfProcessor(limits);
                    var error = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() =>
                        processor.ToImageAsync(OpenPdf(), options: Small, cancellationToken: Token));
                    Assert.AreEqual(ParallelConversionError.ResourceLimitExceeded, error.Error);
                    var processIds = processor.WorkerProcessIds;
                    Assert.HasCount(1, processIds);
                    using var output = new MemoryStream();
                    error = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() => processor.EncodeAsync(output, OpenPdf(),
                        ImageEncodingFormat.Png, renderOptions: Small, cancellationToken: Token));
                    Assert.AreEqual(ParallelConversionError.ResourceLimitExceeded, error.Error);
                    Assert.AreEqual(0L, output.Length);
                    Assert.AreSequenceEqual(processIds, processor.WorkerProcessIds);
                }
                Assert.IsEmpty(directory.GetFileSystemInfos());
            }
            finally
            {
                directory.Delete();
            }
        }

        [TestMethod]
        public async Task UnavailableTemporaryDirectoryIsReportedBeforeStartingAWorker()
        {
            var directory = Directory.CreateTempSubdirectory();
            try
            {
                await using var processor = new ParallelPdfProcessor(new ProcessorOptions
                {
                    TransferMode = ProcessorTransferMode.MemoryMappedFile,
                    TempDirectory = directory.FullName
                });
                directory.Delete();

                var pdf = OpenPdf();
                var error = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() =>
                    processor.GetPageCountAsync(pdf, cancellationToken: Token));
                Assert.AreEqual(ParallelConversionError.TemporaryStorageFailed, error.Error);
                Assert.IsInstanceOfType<DirectoryNotFoundException>(error.InnerException);
                Assert.IsFalse(pdf.CanRead);
                Assert.IsEmpty(processor.WorkerProcessIds);
            }
            finally
            {
                if (Directory.Exists(directory.FullName))
                    Directory.Delete(directory.FullName);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task MissingOutputDirectoryWithReusedPdfLeavesWorkerReusable(bool encode)
        {
            var directory = Directory.CreateTempSubdirectory();

            try
            {
                await using var processor = new ParallelPdfProcessor(new ProcessorOptions
                {
                    WorkerCount = 1,
                    TransferMode = ProcessorTransferMode.MemoryMappedFile,
                    TempDirectory = directory.FullName
                });
                using var output = new MemoryStream();

                await processor.WarmupAsync(Token);

                var id = processor.WorkerProcessIds.Single();

                directory.Delete();

                var error = await Assert.ThrowsExactlyAsync<ParallelConversionException>(async () =>
                {
                    if (encode)
                        await processor.EncodeAsync(output, File.OpenRead(PdfPath), ImageEncodingFormat.Png, renderOptions: Small, cancellationToken: Token);
                    else
                        (await processor.ToImageAsync(File.OpenRead(PdfPath), options: Small, cancellationToken: Token)).Dispose();
                });

                Assert.AreEqual(ParallelConversionError.TemporaryStorageFailed, error.Error);
                Assert.IsInstanceOfType<DirectoryNotFoundException>(error.InnerException);
                Assert.AreEqual(0L, output.Length);
                Assert.IsTrue(output.CanWrite);
                Assert.IsNull(processor.WorkerDocumentIds.Single());
                Assert.AreEqual(Conversion.GetPageCount(Pdf), await processor.GetPageCountAsync(File.OpenRead(PdfPath), cancellationToken: Token));
                Assert.AreEqual(id, processor.WorkerProcessIds.Single());
            }
            finally
            {
                if (Directory.Exists(directory.FullName))
                    directory.Delete();
            }
        }

        [TestMethod]
        public async Task PasswordErrorsAreTypedAndTheWorkerIsReusable()
        {
            var protectedPdf = Path.Combine(AppContext.BaseDirectory, "..", "Assets", "SocialPreview with password 123456 (AES-128).pdf");
            await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });

            var missing = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() =>
                processor.GetPageCountAsync(File.OpenRead(protectedPdf), cancellationToken: Token));
            Assert.AreEqual(ParallelConversionError.PasswordRequired, missing.Error);
            var ids = processor.WorkerProcessIds;
            var wrong = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() =>
                processor.GetPageCountAsync(File.OpenRead(protectedPdf), password: "wrong", cancellationToken: Token));
            Assert.AreEqual(ParallelConversionError.InvalidPassword, wrong.Error);
            Assert.AreEqual(1, await processor.GetPageCountAsync(File.OpenRead(protectedPdf), password: "123456", cancellationToken: Token));
            Assert.AreSequenceEqual(ids, processor.WorkerProcessIds);
        }

        private sealed class NonSeekablePdf(byte[] bytes) : MemoryStream(bytes, writable: false)
        {
            public override bool CanSeek => false;

            internal long BytesRead { get; private set; }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                var read = await base.ReadAsync(buffer, cancellationToken);
                BytesRead += read;
                return read;
            }
        }

        public static IEnumerable<(ProcessorTransferMode, ImageEncodingFormat, int?, SKEncodedImageFormat)> EncodingCases()
        {
            foreach (var mode in new[] { ProcessorTransferMode.Ipc, ProcessorTransferMode.MemoryMappedFile })
            {
                yield return (mode, ImageEncodingFormat.Png, null, SKEncodedImageFormat.Png);
                yield return (mode, ImageEncodingFormat.Jpeg, 0, SKEncodedImageFormat.Jpeg);
                yield return (mode, ImageEncodingFormat.Jpeg, null, SKEncodedImageFormat.Jpeg);
                yield return (mode, ImageEncodingFormat.Jpeg, 100, SKEncodedImageFormat.Jpeg);
                yield return (mode, ImageEncodingFormat.Webp, 99, SKEncodedImageFormat.Webp);
                yield return (mode, ImageEncodingFormat.Webp, 100, SKEncodedImageFormat.Webp);
                yield return (mode, ImageEncodingFormat.Webp, null, SKEncodedImageFormat.Webp);
            }
        }

        [TestMethod]
        [DynamicData(nameof(EncodingCases))]
        public async Task EncodedFormatsAndQualityDecodeInBothModes(ProcessorTransferMode mode, ImageEncodingFormat format,
            int? quality, SKEncodedImageFormat expectedFormat)
        {
            var directory = Directory.CreateTempSubdirectory("PDFtoImage.Tests.");

            try
            {
                await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1, TransferMode = mode, TempDirectory = directory.FullName });
                var render = new RenderOptions(Width: 4100, Height: 32, UseTiling: true);
                using var expected = Conversion.ToImage(Pdf, ^1, options: render);
                using var output = new NonSeekableOutput();
                using var pdf = OpenPdf();

                await processor.EncodeAsync(output, pdf, format, page: ^1, leaveOpen: true,
                    renderOptions: render, encodingOptions: new ImageEncodingOptions { Quality = quality }, cancellationToken: Token);

                Assert.IsTrue(pdf.CanRead);
                Assert.IsTrue(output.CanWrite);
                Assert.IsEmpty(directory.GetFileSystemInfos());

                var bytes = output.ToArray();
                using var data = SKData.CreateCopy(bytes);
                using var codec = SKCodec.Create(data);

                Assert.IsNotNull(codec);
                Assert.AreEqual(expectedFormat, codec.EncodedFormat);
                Assert.AreEqual(expected.Width, codec.Info.Width);
                Assert.AreEqual(expected.Height, codec.Info.Height);

                // Skia's default channel order depends on the platform. Compare the same pixel layout.
                using var decoded = SKBitmap.Decode(codec, expected.Info);

                Assert.IsNotNull(decoded);
                if (format == ImageEncodingFormat.Webp)
                    Assert.IsTrue(HasWebpChunk(bytes, quality == 99 ? "VP8 "u8 : "VP8L"u8));

                if (format == ImageEncodingFormat.Jpeg)
                {
                    using var serial = expected.Encode(SKEncodedImageFormat.Jpeg, quality ?? 100);

                    Assert.AreSequenceEqual(serial.ToArray(), bytes);
                }
                else if (format == ImageEncodingFormat.Png || quality is null or 100)
                {
                    TestUtils.AssertBitmapsEqual(expected, decoded);
                }
            }
            finally
            {
                directory.Delete();
            }
        }

        private static bool HasWebpChunk(byte[] bytes, ReadOnlySpan<byte> tag)
        {
            for (var offset = 12; offset + 8 <= bytes.Length;)
            {
                if (bytes.AsSpan(offset, 4).SequenceEqual(tag))
                    return true;

                var length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 4, 4));
                offset = checked(offset + 8 + length + (length & 1));
            }
            return false;
        }

        private sealed class NonSeekableOutput : MemoryStream
        {
            public override bool CanSeek => false;
        }

        [TestMethod]
        public async Task InvalidEncodingOptionsAndAliasingLeaveStreamsAndPoolAlone()
        {
            await using var processor = new ParallelPdfProcessor();
            using var pdf = OpenPdf();
            using var output = new MemoryStream();
            using var readOnly = new MemoryStream([], writable: false);

            await Assert.ThrowsExactlyAsync<ArgumentException>(() => processor.EncodeAsync(readOnly, pdf, ImageEncodingFormat.Png, cancellationToken: Token));
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => processor.EncodeAsync(output, pdf, ImageEncodingFormat.Png,
                encodingOptions: new ImageEncodingOptions { Quality = 100 }, cancellationToken: Token));
            await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => processor.EncodeAsync(output, pdf, ImageEncodingFormat.Webp,
                encodingOptions: new ImageEncodingOptions { Quality = -1 }, cancellationToken: Token));
            await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => processor.EncodeAsync(output, pdf, ImageEncodingFormat.Jpeg,
                encodingOptions: new ImageEncodingOptions { Quality = 101 }, cancellationToken: Token));
            await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => processor.EncodeAsync(output, pdf, (ImageEncodingFormat)37, cancellationToken: Token));
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => processor.EncodeAsync(output, output, ImageEncodingFormat.Png, cancellationToken: Token));
            Assert.IsTrue(pdf.CanRead && output.CanWrite && readOnly.CanRead);
            Assert.IsEmpty(processor.WorkerProcessIds);
        }

        private sealed class CancellingOutput(CancellationTokenSource caller) : MemoryStream
        {
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                Write(buffer.Span);
                caller.Cancel();

                return ValueTask.CompletedTask;
            }
        }

        [TestMethod]
        [DataRow(ProcessorTransferMode.Ipc)]
        [DataRow(ProcessorTransferMode.MemoryMappedFile)]
        public async Task CancellationDuringTheLastSuccessfulWriteIsObserved(ProcessorTransferMode mode)
        {
            await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1, TransferMode = mode });
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
            using var output = new CancellingOutput(cancellation);

            await Assert.ThrowsAsync<OperationCanceledException>(() => processor.EncodeAsync(output, OpenPdf(), ImageEncodingFormat.Png,
                renderOptions: Small, cancellationToken: cancellation.Token));
            Assert.IsTrue(output.CanWrite);
            Assert.IsGreaterThan(0L, output.Length);
        }

        [TestMethod]
        public async Task TruncatedTemporaryImageReportsAStorageFailure()
        {
            using var result = new EncodedPage(default, TemporaryImageFile.Create(Path.GetTempPath(), ".image"), 12, 1);
            using var output = new MemoryStream();
            var error = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() => result.CopyToAsync(output, Token));

            Assert.AreEqual(ParallelConversionError.TemporaryStorageFailed, error.Error);
            Assert.IsInstanceOfType<EndOfStreamException>(error.InnerException);
            Assert.AreEqual(0L, output.Length);
            Assert.IsTrue(output.CanWrite);
        }

        private sealed class BlockingOutput : MemoryStream
        {
            internal TaskCompletionSource Writing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                Writing.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
        }

        private sealed class FailingOutput : MemoryStream
        {
            internal IOException Failure { get; } = new("The destination rejected the write.");

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
                ValueTask.FromException(Failure);
        }

        [TestMethod]
        [DataRow(ProcessorTransferMode.Ipc)]
        [DataRow(ProcessorTransferMode.MemoryMappedFile)]
        public async Task CallerCancellationBeforeAndDuringEncodingCleansUpAndPreservesTheDestination(ProcessorTransferMode mode)
        {
            var directory = Directory.CreateTempSubdirectory("PDFtoImage.Tests.");

            try
            {
                await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1, TransferMode = mode, TempDirectory = directory.FullName });
                using var output = new BlockingOutput();
                using var input = OpenPdf();
                using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

                await Assert.ThrowsAsync<OperationCanceledException>(() => processor.EncodeAsync(output, input, ImageEncodingFormat.Png,
                    leaveOpen: true, cancellationToken: new CancellationToken(true)));
                Assert.IsTrue(input.CanRead);
                Assert.IsFalse(output.Writing.Task.IsCompleted);
                Assert.IsEmpty(processor.WorkerProcessIds);

                var encoding = processor.EncodeAsync(output, input, ImageEncodingFormat.Png, renderOptions: Small, cancellationToken: cancel.Token);

                await output.Writing.Task.WaitAsync(TimeSpan.FromSeconds(15), Token);

                var id = processor.WorkerProcessIds.Single();

                cancel.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(() => encoding.WaitAsync(TimeSpan.FromSeconds(5), Token));
                Assert.IsFalse(input.CanRead);
                Assert.IsTrue(output.CanWrite);
                Assert.IsEmpty(directory.GetFileSystemInfos());
                Assert.AreEqual(Conversion.GetPageCount(Pdf), await processor.GetPageCountAsync(OpenPdf(), cancellationToken: Token));
                Assert.AreEqual(id, processor.WorkerProcessIds.Single());
            }
            finally
            {
                directory.Delete();
            }
        }

        [TestMethod]
        [DataRow(ProcessorTransferMode.Ipc)]
        [DataRow(ProcessorTransferMode.MemoryMappedFile)]
        public async Task OutputFailureAndShutdownDoNotHoldSlotOrLeaveTemporaryFiles(ProcessorTransferMode mode)
        {
            var directory = Directory.CreateTempSubdirectory("PDFtoImage.Tests.");
            try
            {
                await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1, TransferMode = mode, TempDirectory = directory.FullName });
                using var failing = new FailingOutput();
                var error = await Assert.ThrowsExactlyAsync<IOException>(() => processor.EncodeAsync(failing, OpenPdf(),
                    ImageEncodingFormat.Png, renderOptions: Small, cancellationToken: Token));
                Assert.AreSame(failing.Failure, error);
                Assert.IsTrue(failing.CanWrite);
                var ids = processor.WorkerProcessIds;
                Assert.HasCount(1, ids);
                Assert.IsEmpty(directory.GetFileSystemInfos());

                using var blocked = new BlockingOutput();
                using var pdf = OpenPdf();
                var conversion = processor.EncodeAsync(blocked, pdf, ImageEncodingFormat.Png, renderOptions: Small, cancellationToken: Token);
                await blocked.Writing.Task.WaitAsync(Token);
                Assert.IsFalse(pdf.CanRead);
                Assert.IsGreaterThan(0, await processor.GetPageCountAsync(OpenPdf(), cancellationToken: Token).WaitAsync(TimeSpan.FromSeconds(10), Token));
                Assert.AreSequenceEqual(ids, processor.WorkerProcessIds);
                await processor.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), Token);
                await Assert.ThrowsAsync<OperationCanceledException>(() => conversion);
                Assert.IsTrue(blocked.CanWrite);
                Assert.IsEmpty(directory.GetFileSystemInfos());
            }
            finally
            {
                directory.Delete();
            }
        }

        private sealed class LegacyProcessor : IParallelPdfProcessor
        {
            internal Index LastPage { get; private set; }

            public Task<SKBitmap> ToImageAsync(Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null,
                RenderOptions options = default, CancellationToken cancellationToken = default)
            {
                LastPage = page;
                return Task.FromResult(new SKBitmap(1, 1));
            }

            public IAsyncEnumerable<SKBitmap> ToImagesAsync(Stream pdfStream, bool leaveOpen = false, string? password = null,
                RenderOptions options = default, CancellationToken cancellationToken = default) => AsyncEnumerable.Empty<SKBitmap>();

            public IAsyncEnumerable<SKBitmap> ToImagesAsync(Stream pdfStream, Range pages, bool leaveOpen = false, string? password = null,
                RenderOptions options = default, CancellationToken cancellationToken = default) => AsyncEnumerable.Empty<SKBitmap>();

            public IAsyncEnumerable<SKBitmap> ToImagesAsync(Stream pdfStream, IEnumerable<int> pages, bool leaveOpen = false, string? password = null,
                RenderOptions options = default, CancellationToken cancellationToken = default) => AsyncEnumerable.Empty<SKBitmap>();

            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        [TestMethod]
        public async Task ExistingCallsAndLegacyImplementationsRemainUsable()
        {
            await using var legacy = new LegacyProcessor();
            IParallelPdfProcessor contract = legacy;
            using var pdf = OpenPdf();

            // These exact calls must stay unambiguous when new optional parameters are added.
            using var oldCall = await contract.ToImageAsync(pdf, default, cancellationToken: TestContext!.CancellationToken);
            using var positional = await contract.ToImageAsync(pdf, 2, cancellationToken: TestContext.CancellationToken);

            Assert.AreEqual(new Index(2), legacy.LastPage);

            Func<Stream, Index, bool, string?, RenderOptions, CancellationToken, Task<SKBitmap>> oldGroup = contract.ToImageAsync;
            using var methodGroup = await oldGroup(pdf, 1, true, null, default, Token);
            using var forwarded = await contract.ToImageAsync(0, pdf, ^1, cancellationToken: Token);

            Assert.AreEqual(^1, legacy.LastPage);
            Assert.IsEmpty(await contract.ToImagesAsync(0, pdf, cancellationToken: Token).ToArrayAsync(Token));
            Assert.IsEmpty(await contract.ToImagesAsync(0, pdf, 0..1, cancellationToken: Token).ToArrayAsync(Token));
            Assert.IsEmpty(await contract.ToImagesAsync(0, pdf, [1, 0], cancellationToken: Token).ToArrayAsync(Token));
        }

        [TestMethod]
        public async Task UnsupportedLegacyOperationsLeaveBothStreamsOpen()
        {
            await using IParallelPdfProcessor contract = new LegacyProcessor();
            using var pdf = OpenPdf();
            using var output = new MemoryStream();

            Assert.ThrowsExactly<NotSupportedException>(() => contract.ToImageAsync(42, pdf, cancellationToken: Token));
            Assert.ThrowsExactly<NotSupportedException>(() => contract.ToImagesAsync(42, pdf, cancellationToken: Token));
            Assert.ThrowsExactly<NotSupportedException>(() => contract.ToImagesAsync(42, pdf, 0..1, cancellationToken: Token));
            Assert.ThrowsExactly<NotSupportedException>(() => contract.ToImagesAsync(42, pdf, [1, 0], cancellationToken: Token));
            Assert.ThrowsExactly<NotSupportedException>(() => contract.GetPageCountAsync(pdf, cancellationToken: Token));
            Assert.ThrowsExactly<NotSupportedException>(() => contract.GetPageSizeAsync(pdf, cancellationToken: Token));
            Assert.ThrowsExactly<NotSupportedException>(() => contract.GetPageSizesAsync(pdf, cancellationToken: Token));
            Assert.ThrowsExactly<NotSupportedException>(() => contract.WarmupAsync(Token));
            Assert.ThrowsExactly<NotSupportedException>(() => contract.EncodeAsync(output, pdf, ImageEncodingFormat.Png, cancellationToken: Token));
            Assert.IsTrue(pdf.CanRead);
            Assert.IsTrue(output.CanWrite);
            Assert.AreEqual(0L, output.Length);
        }
    }
}
#endif