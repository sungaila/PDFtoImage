#if NET11_0_OR_GREATER
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PDFtoImage.Exceptions;
using PDFtoImage.Parallel;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static PDFtoImage.Tests.TestUtils;

namespace PDFtoImage.Tests
{
    [TestClass]
    [DoNotParallelize]
    [OSCondition(OperatingSystems.Windows)]
    public sealed class ParallelConversionTests : TestBase
    {
        private ParallelPdfProcessor _converter = null!;

        [TestInitialize]
        public void CreateConverter() => _converter = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 2 });

        [TestCleanup]
        public async Task DisposeConverter() => await _converter.DisposeAsync();

        private static MemoryStream OpenPdf(byte[] bytes) => new(bytes, writable: false);

        private static readonly byte[] WikimediaPdf = ReadAsset("Wikimedia_Commons_web.pdf");

        private static readonly byte[] OtherPdf = ReadAsset("hundesteuer-anmeldung.pdf");

        private static readonly RenderOptions TestRenderOptions = new(Dpi: 40);

        [TestMethod]
        public async Task ToImageAsyncRendersSingleJob()
        {
            var expectedPath = GetExpectedPagePath(1);

            using var inputStream = OpenAsset("Wikimedia_Commons_web.pdf");
            using var actual = await _converter.ToImageAsync(
                inputStream,
                page: 1,
                leaveOpen: true,
                options: TestRenderOptions,

                cancellationToken: TestContext!.CancellationToken);
            AssertBitmapMatchesPng(expectedPath, actual);
            Assert.IsTrue(inputStream.CanRead, "The input stream should remain open when leaveOpen is true.");
        }

        [TestMethod]
        public async Task ToImagesAsyncPreservesRequestedOrder()
        {
            var pdf = WikimediaPdf;
            int[] pages = [2, 0, 1];
            var actualPageCount = 0;

            await foreach (var bitmap in _converter.ToImagesAsync(
                OpenPdf(pdf),
                pages,
                options: TestRenderOptions,

                cancellationToken: TestContext!.CancellationToken))
            {
                using (bitmap)
                    AssertBitmapMatchesPng(GetExpectedPagePath(pages[actualPageCount++]), bitmap);
            }

            Assert.AreEqual(pages.Length, actualPageCount);
        }

        [TestMethod]
        public async Task ToImageAsyncSupportsStreamInput()
        {
            var expectedPath = GetExpectedPagePath(0);
            using var inputStream = OpenAsset("Wikimedia_Commons_web.pdf");
            using var actual = await _converter.ToImageAsync(
                inputStream,
                options: TestRenderOptions,
                cancellationToken: TestContext!.CancellationToken);

            AssertBitmapMatchesPng(expectedPath, actual);
        }

        [TestMethod]
        public async Task InvalidPdfPropagatesWorkerException()
        {
            var invalidPdf = ReadAsset("DummyImage.png");
            var exception = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() =>
                _converter.ToImageAsync(
                    OpenPdf(invalidPdf),

                    cancellationToken: TestContext!.CancellationToken));

            Assert.AreEqual(typeof(PdfInvalidFormatException).FullName, exception.RemoteExceptionType);
            Assert.AreEqual(ParallelConversionError.InvalidDocument, exception.Error);
        }

        [TestMethod]
        public async Task KilledWorkerProducesParallelConversionException()
        {
            var pdf = OtherPdf;
            await using var pool = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
            using var warmup = await pool.ToImageAsync(OpenPdf(pdf), options: TestRenderOptions, cancellationToken: TestContext!.CancellationToken);
            using var worker = Process.GetProcessById(pool.WorkerProcessIds.Single());

            worker.Kill();
            await worker.WaitForExitAsync(TestContext.CancellationToken);

            var exception = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() =>
                pool.ToImageAsync(OpenPdf(pdf), options: TestRenderOptions, cancellationToken: TestContext.CancellationToken));

            Assert.AreEqual("WorkerProcessTerminated", exception.RemoteExceptionType);
            Assert.IsInstanceOfType<IOException>(exception.InnerException);
            using var recovered = await pool.ToImageAsync(OpenPdf(pdf), options: TestRenderOptions, cancellationToken: TestContext.CancellationToken);
            Assert.AreNotEqual(worker.Id, pool.WorkerProcessIds.Single());
            using var expected = global::PDFtoImage.Conversion.ToImage(pdf, options: TestRenderOptions);
            AssertBitmapsEqual(expected, recovered);
        }

        [TestMethod]
        public async Task DisposingPoolTerminatesWorkers()
        {
            var pdf = OtherPdf;
            var pool = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 2 });
            using var warmup = await pool.ToImageAsync(OpenPdf(pdf), options: TestRenderOptions, cancellationToken: TestContext!.CancellationToken);
            var workers = pool.WorkerProcessIds.Select(Process.GetProcessById).ToArray();

            try
            {
                await pool.DisposeAsync();

                foreach (var worker in workers)
                {
                    await worker.WaitForExitAsync(TestContext.CancellationToken);
                    Assert.IsTrue(worker.HasExited);
                }
            }
            finally
            {
                await pool.DisposeAsync();
                foreach (var worker in workers)
                    worker.Dispose();
            }
        }

        [TestMethod]
        public async Task WrongPasswordPropagatesWorkerExceptionAndClosesOwnedStream()
        {
            var inputStream = OpenAsset("SocialPreview with password 123456 (AES-256).pdf");

            var exception = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() =>
                _converter.ToImageAsync(
                    inputStream,
                    password: "wrong",

                    cancellationToken: TestContext!.CancellationToken));

            Assert.AreEqual(typeof(PdfPasswordProtectedException).FullName, exception.RemoteExceptionType);
            Assert.IsFalse(inputStream.CanRead, "An owned input stream should be closed after a worker error.");
        }

        [TestMethod]
        public async Task OutOfRangePageSelectionIsRejected()
        {
            var pdf = OtherPdf;

            var exception = await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(async () =>
            {
                await foreach (var bitmap in _converter.ToImagesAsync(
                    OpenPdf(pdf),
                    [-1, 0],

                    cancellationToken: TestContext!.CancellationToken))
                {
                    bitmap.Dispose();
                }
            });

            Assert.AreEqual("pages", exception.ParamName);
        }

        [TestMethod]
        public void InvalidWorkerCountIsRejected()
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 0 }));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = -1 }));
        }

        [TestMethod]
        public async Task CancellationStopsAsyncEnumeration()
        {
            var pdf = OtherPdf;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext!.CancellationToken);
            cancellation.Cancel();

            await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            {
                await foreach (var bitmap in _converter.ToImagesAsync(
                    OpenPdf(pdf),
                    options: TestRenderOptions,

                    cancellationToken: cancellation.Token))
                {
                    bitmap.Dispose();
                }
            });
        }

        private static FileStream OpenAsset(string fileName)
        {
            return GetInputStream(Path.Combine("..", "Assets", fileName));
        }

        private static byte[] ReadAsset(string fileName)
        {
            return File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "Assets", fileName));
        }

        private static string GetExpectedPagePath(int page) =>
            Path.Combine("..", "Assets", "Expected", GetPlatformAsString(), $"Wikimedia_Commons_web_{page}.png");
    }
}
#endif
