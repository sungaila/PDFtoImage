#if NET11_0_OR_GREATER
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PDFtoImage.Parallel;
using PDFtoImage.Parallel.Internals;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static PDFtoImage.Tests.TestUtils;

namespace PDFtoImage.Tests
{
    [TestClass, DoNotParallelize, OSCondition(OperatingSystems.Windows)]
    public sealed class ParallelRobustnessTests : TestBase
    {
        private ParallelPdfProcessor _converter = null!;

        [TestInitialize]
        public void CreateConverter() => _converter = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 2 });

        [TestCleanup]
        public async Task DisposeConverter() => await _converter.DisposeAsync();

        private static MemoryStream OpenPdf(byte[] bytes) => new(bytes, writable: false);

        private static readonly byte[] Pdf = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "Assets", "Wikimedia_Commons_web.pdf"));

        private static readonly byte[] OtherPdf = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "Assets", "hundesteuer-anmeldung.pdf"));

        private sealed class DisposableResult : IDisposable
        {
            internal bool IsDisposed { get; private set; }

            public void Dispose() => IsDisposed = true;
        }

        private sealed class BlockingReadStream : Stream
        {
            private readonly TaskCompletionSource _readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource _cancellationObserved = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource _allowCleanup = new(TaskCreationOptions.RunContinuationsAsynchronously);

            internal Task ReadStarted => _readStarted.Task;

            internal Task CancellationObserved => _cancellationObserved.Task;

            internal void AllowCleanup() => _allowCleanup.TrySetResult();

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() => throw new NotSupportedException();
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                _readStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    _cancellationObserved.TrySetResult();
                    await _allowCleanup.Task;
                    throw;
                }

                return 0;
            }
        }

        private static void ComparePage(SKBitmap bitmap, int page)
        {
            AssertBitmapMatchesPng(Path.Combine("..", "Assets", "Expected", "WINDOWS", $"Wikimedia_Commons_web_{page}.png"), bitmap);
        }

        [TestMethod]
        public async Task DifferentDocumentsAndBatchesCanRunConcurrently()
        {
            var otherPdf = OtherPdf;
            using var otherExpected = global::PDFtoImage.Conversion.ToImage(otherPdf, options: new RenderOptions(Dpi: 40));
            async Task Batch()
            {
                var index = 0;
                int[] pages = [2, 0, 1, 2];
                await foreach (var bitmap in _converter.ToImagesAsync(OpenPdf(Pdf), pages, options: new RenderOptions(Dpi: 40), cancellationToken: TestContext!.CancellationToken))
                {
                    using (bitmap)
                        ComparePage(bitmap, pages[index++]);
                }
                Assert.AreEqual(pages.Length, index);
            }
            async Task Singles()
            {
                for (var i = 0; i < 4; i++)
                {
                    using var bitmap = await _converter.ToImageAsync(OpenPdf(otherPdf), options: new RenderOptions(Dpi: 40), cancellationToken: TestContext!.CancellationToken);

                    AssertBitmapsEqual(otherExpected, bitmap);
                }
            }
            await Task.WhenAll(Batch(), Batch(), Singles());
            Assert.HasCount(2, _converter.WorkerProcessIds);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ConverterRemainsUsableAfterEndingEnumeration(bool cancel)
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext!.CancellationToken);
            await using (var iterator = _converter.ToImagesAsync(OpenPdf(Pdf), options: new RenderOptions(Dpi: 40), cancellationToken: cancellation.Token).GetAsyncEnumerator(TestContext.CancellationToken))
            {
                Assert.IsTrue(await iterator.MoveNextAsync());
                iterator.Current.Dispose();
                if (cancel)
                {
                    cancellation.Cancel();
                    await Assert.ThrowsAsync<OperationCanceledException>(async () => await iterator.MoveNextAsync());
                }
            }
            using var next = await _converter.ToImageAsync(OpenPdf(Pdf), 1, options: new RenderOptions(Dpi: 40), cancellationToken: TestContext.CancellationToken);
            ComparePage(next, 1);
        }

        [TestMethod]
        public async Task SynchronousDisposeStopsWorkersAndRejectsEnumeration()
        {
            using var image = await _converter.ToImageAsync(OpenPdf(Pdf), options: new RenderOptions(Dpi: 40), cancellationToken: TestContext!.CancellationToken);
            using var process = System.Diagnostics.Process.GetProcessById(_converter.WorkerProcessIds.Single());
            _converter.Dispose();
            Assert.IsTrue(process.HasExited);
            _converter.Dispose();
            await _converter.DisposeAsync();
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () =>
            {
                await foreach (var bitmap in _converter.ToImagesAsync(OpenPdf(Pdf), [], cancellationToken: TestContext.CancellationToken))
                    bitmap.Dispose();
            });
        }

        [TestMethod]
        public async Task CancellingOneBatchDoesNotCancelAnIndependentJob()
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext!.CancellationToken);
            await using var iterator = _converter.ToImagesAsync(OpenPdf(Pdf), options: new RenderOptions(Dpi: 40), cancellationToken: cancellation.Token).GetAsyncEnumerator(TestContext.CancellationToken);
            Assert.IsTrue(await iterator.MoveNextAsync());
            iterator.Current.Dispose();
            var otherJob = _converter.ToImageAsync(OpenPdf(Pdf), 2, options: new RenderOptions(Dpi: 40), cancellationToken: TestContext.CancellationToken);
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(async () => await iterator.MoveNextAsync());
            using var image = await otherJob;
            ComparePage(image, 2);
        }

        [TestMethod]
        public async Task ConcurrentDisposalIsIdempotent()
        {
            using var image = await _converter.ToImageAsync(OpenPdf(Pdf), options: new RenderOptions(Dpi: 40), cancellationToken: TestContext!.CancellationToken);
            using var process = System.Diagnostics.Process.GetProcessById(_converter.WorkerProcessIds.Single());
            await Task.WhenAll(Task.Run(_converter.Dispose, TestContext.CancellationToken), Task.Run(async () => await _converter.DisposeAsync(), TestContext.CancellationToken));
            Assert.IsTrue(process.HasExited);
        }

        [TestMethod]
        public async Task DisposeAsyncCancelsStreamReadAndWaitsForRequestCleanup()
        {
            var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
            var stream = new BlockingReadStream();
            var request = processor.ToImageAsync(stream, cancellationToken: TestContext!.CancellationToken);
            await stream.ReadStarted.WaitAsync(TestContext.CancellationToken);

            var dispose = Task.WhenAll(
                Task.Run(processor.Dispose, TestContext.CancellationToken),
                Task.Run(async () => await processor.DisposeAsync(), TestContext.CancellationToken));
            await stream.CancellationObserved.WaitAsync(TestContext.CancellationToken);
            Assert.IsFalse(dispose.IsCompleted, "DisposeAsync must await the public request cleanup.");

            stream.AllowCleanup();
            await Assert.ThrowsAsync<OperationCanceledException>(() => request);
            await dispose;
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => processor.ToImageAsync(OpenPdf(Pdf), cancellationToken: TestContext.CancellationToken));
        }

        [TestMethod]
        public async Task UserCancellationDoesNotDisposeProcessor()
        {
            var stream = new BlockingReadStream();
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext!.CancellationToken);
            var request = _converter.ToImageAsync(stream, cancellationToken: cancellation.Token);
            await stream.ReadStarted.WaitAsync(TestContext.CancellationToken);

            cancellation.Cancel();
            await stream.CancellationObserved.WaitAsync(TestContext.CancellationToken);
            stream.AllowCleanup();
            await Assert.ThrowsAsync<OperationCanceledException>(() => request);

            using var bitmap = await _converter.ToImageAsync(OpenPdf(Pdf), options: new RenderOptions(Dpi: 40), cancellationToken: TestContext.CancellationToken);
            ComparePage(bitmap, 0);
        }

        [TestMethod]
        public async Task CompletedRequestUnloadsDocumentsButReusesWorkerProcess()
        {
            await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
            await foreach (var pageBitmap in processor.ToImagesAsync(OpenPdf(Pdf), [0, 1, 2], options: new RenderOptions(Dpi: 40), cancellationToken: TestContext!.CancellationToken))
                pageBitmap.Dispose();

            var processIds = processor.WorkerProcessIds;
            Assert.AreSequenceEqual([1], processor.WorkerDocumentLoadCounts);
            Assert.IsTrue(processor.WorkerDocumentIds.All(id => id == null));

            var otherPdf = OtherPdf;
            using var bitmap = await processor.ToImageAsync(OpenPdf(otherPdf), options: new RenderOptions(Dpi: 40), cancellationToken: TestContext.CancellationToken);
            Assert.AreSequenceEqual(processIds, processor.WorkerProcessIds);
            Assert.AreSequenceEqual([2], processor.WorkerDocumentLoadCounts);
            Assert.IsTrue(processor.WorkerDocumentIds.All(id => id == null));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task OpenDocumentsCanBeConsumedInGroupedOrAlternatingOrder(bool alternating)
        {
            var context = TestContext!;
            var token = context.CancellationToken;
            await using var processor = new ParallelPdfProcessor(new ProcessorOptions
            {
                WorkerCount = 2,
                MaxParallelismPerDocument = 1
            });
            await processor.WarmupAsync(token);
            using var first = OpenPdf(Pdf);
            using var second = OpenPdf(OtherPdf);
            var options = new RenderOptions(Width: 125, Height: 155);
            await using var a = processor.ToImagesAsync(first, [0, 1, 2], options: options, cancellationToken: token).GetAsyncEnumerator(token);
            await using var b = processor.ToImagesAsync(second, [0, 1, 2], options: options, cancellationToken: token).GetAsyncEnumerator(token);
            for (var i = 0; i < 6; i++)
            {
                var document = (alternating ? i % 2 == 0 : i < 3) ? a : b;
                Assert.IsTrue(await document.MoveNextAsync());
                using var image = document.Current;
                Assert.AreEqual(125, image.Width);
                Assert.AreEqual(155, image.Height);
            }

            Assert.AreEqual(2, processor.WorkerDocumentLoadCounts.Sum(), "Each open document should be loaded once.");
        }

        [TestMethod]
        public async Task StartupConnectionWithoutHelloHonorsCancellation()
        {
            var pipeName = "PDFtoImage.Tests." + Guid.NewGuid().ToString("N");
            using var server = new System.IO.Pipes.NamedPipeServerStream(pipeName, System.IO.Pipes.PipeDirection.InOut, 1,
                System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
            using var client = new System.IO.Pipes.NamedPipeClientStream(".", pipeName, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
            var connect = client.ConnectAsync(TestContext!.CancellationToken);
            await server.WaitForConnectionAsync(TestContext.CancellationToken);
            await connect;

            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
            var hello = WorkerConnection.ReadHelloAsync(server, cancellation.Token);
            await cancellation.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() => hello);
        }

        [TestMethod]
        public async Task ConcurrentWorkerConnectionDisposalIsIdempotent()
        {
            var worker = await WorkerConnection.StartAsync(TestContext!.CancellationToken);
            using var process = System.Diagnostics.Process.GetProcessById(worker.ProcessId);

            await Task.WhenAll(Task.Run(worker.Dispose, TestContext.CancellationToken), Task.Run(worker.Dispose, TestContext.CancellationToken));
            await process.WaitForExitAsync(TestContext.CancellationToken);
            Assert.IsTrue(process.HasExited);
        }

        [TestMethod]
        public async Task PasswordAndRequestIdentityAreNotCachedAcrossCalls()
        {
            var pdf = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "Assets", "SocialPreview with password 123456 (AES-256).pdf"));
            using var first = await _converter.ToImageAsync(OpenPdf(pdf), password: "123456", options: new RenderOptions(Dpi: 40), cancellationToken: TestContext!.CancellationToken);
            await Assert.ThrowsExactlyAsync<ParallelConversionException>(() =>
                _converter.ToImageAsync(OpenPdf(pdf), password: "wrong", cancellationToken: TestContext.CancellationToken));
            using var second = await _converter.ToImageAsync(OpenPdf(pdf), password: "123456", options: new RenderOptions(Dpi: 40), cancellationToken: TestContext.CancellationToken);
            AssertBitmapsEqual(first, second);
        }

        [TestMethod]
        public async Task ConcurrentJobsReuseIdleWorkersWithoutMixingPipeFrames()
        {
            var requests = Enumerable.Range(0, 12).Select(async i =>
            {
                using var bitmap = await _converter.ToImageAsync(OpenPdf(Pdf), i % 3, options: new RenderOptions(Dpi: 40), cancellationToken: TestContext!.CancellationToken);
                ComparePage(bitmap, i % 3);
            });
            await Task.WhenAll(requests);
            Assert.HasCount(2, _converter.WorkerProcessIds);
        }

        [TestMethod]
        public async Task SequentialDocumentsReuseTheSameProcess()
        {
            using var first = await _converter.ToImageAsync(OpenPdf(Pdf), options: new RenderOptions(Dpi: 40), cancellationToken: TestContext!.CancellationToken);
            var ids = _converter.WorkerProcessIds;
            var otherPdf = OtherPdf;
            using var second = await _converter.ToImageAsync(OpenPdf(otherPdf), options: new RenderOptions(Dpi: 40), cancellationToken: TestContext.CancellationToken);
            using var expected = global::PDFtoImage.Conversion.ToImage(otherPdf, options: new RenderOptions(Dpi: 40));
            AssertBitmapsEqual(expected, second);
            Assert.AreSequenceEqual(ids, _converter.WorkerProcessIds);
            using var third = await _converter.ToImageAsync(OpenPdf(Pdf), 2, options: new RenderOptions(Dpi: 40), cancellationToken: TestContext.CancellationToken);
            ComparePage(third, 2);
            Assert.AreSequenceEqual(ids, _converter.WorkerProcessIds);
        }

        [TestMethod]
        public async Task SinglePageSelectionOnlyStartsOneWorker()
        {
            await using var converter = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = int.MaxValue });
            await foreach (var bitmap in converter.ToImagesAsync(OpenPdf(Pdf), [0], options: new RenderOptions(Dpi: 40), cancellationToken: TestContext!.CancellationToken))
            {
                using (bitmap)
                    ComparePage(bitmap, 0);
            }
            Assert.HasCount(1, converter.WorkerProcessIds);
        }

        [TestMethod]
        public async Task DisposalCompletesActiveAndQueuedRequests()
        {
            await using var pool = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
            var pending = Enumerable.Range(0, 20).Select(async i =>
            {
                using var image = await pool.ToImageAsync(OpenPdf(Pdf), i % 3, options: new RenderOptions(Dpi: 40), cancellationToken: TestContext!.CancellationToken);
            }).ToArray();
            await pool.DisposeAsync();
            try { await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(10), TestContext!.CancellationToken); }
            catch (Exception exception) when (exception is OperationCanceledException or ParallelConversionException or ObjectDisposedException) { }
            Assert.IsTrue(pending.All(task => task.IsCompleted));
            Assert.IsEmpty(pool.WorkerProcessIds);
        }

        [TestMethod]
        public async Task ManagedWorkerErrorDoesNotCorruptFollowingRequest()
        {
            using var first = await _converter.ToImageAsync(OpenPdf(Pdf), options: new RenderOptions(Dpi: 40), cancellationToken: TestContext!.CancellationToken);
            var ids = _converter.WorkerProcessIds;
            await Assert.ThrowsExactlyAsync<ParallelConversionException>(() =>
                _converter.ToImageAsync(new MemoryStream([1, 2, 3], writable: false), cancellationToken: TestContext.CancellationToken));
            using var bitmap = await _converter.ToImageAsync(OpenPdf(Pdf), options: new RenderOptions(Dpi: 40), cancellationToken: TestContext.CancellationToken);
            ComparePage(bitmap, 0);
            Assert.AreSequenceEqual(ids, _converter.WorkerProcessIds);
        }

        [TestMethod]
        public async Task WorkerDocumentSupportsChangingOptionsAndOwnsItsStream()
        {
            async Task<SKBitmap> RenderAsync(WorkerDocument document, int page, RenderOptions options)
            {
                using var pipe = new MemoryStream();

                WorkerBitmapRenderer.Render(pipe, document, page, options, null, static () => { });
                pipe.Position = 0;

                return await WorkerProtocol.ReadIpcBitmapAsync(pipe, default, TestContext!.CancellationToken);
            }

            using var stream = new MemoryStream(Pdf);

            using (var document = new WorkerDocument(stream, null))
            {
                using var first = await RenderAsync(document, 2, new RenderOptions(Dpi: 40));
                using var rotated = await RenderAsync(document, 0, new RenderOptions(Dpi: 30, Grayscale: true));
                using var expected = global::PDFtoImage.Conversion.ToImage(Pdf, 0, options: new RenderOptions(Dpi: 30, Grayscale: true));
                using var third = await RenderAsync(document, 1, new RenderOptions(Dpi: 40));

                AssertBitmapsEqual(expected, rotated);
                ComparePage(first, 2);
                ComparePage(third, 1);
                Assert.IsTrue(stream.CanRead);
            }
            Assert.IsFalse(stream.CanRead);

            using var formDocument = new WorkerDocument(OpenPdf(OtherPdf), null);
            foreach (var drawForms in new[] { false, true, false })
            {
                var options = new RenderOptions(Dpi: 40, WithFormFill: drawForms);
                using var actual = await RenderAsync(formDocument, 0, options);
                using var expected = global::PDFtoImage.Conversion.ToImage(OtherPdf, options: options);
                AssertBitmapsEqual(expected, actual);
            }
        }

        [TestMethod]
        public async Task DuplicatesAndFromEndRangeMatchOriginalBytes()
        {
            var pageCount = global::PDFtoImage.Conversion.GetPageCount(Pdf);
            foreach (var pages in new[] { new[] { 2, 0, 2, 1 }, [pageCount - 2, pageCount - 1] })
            {
                var results = pages.Length == 2
                    ? _converter.ToImagesAsync(OpenPdf(Pdf), ^2..^0, options: new RenderOptions(Dpi: 40), cancellationToken: TestContext!.CancellationToken)
                    : _converter.ToImagesAsync(OpenPdf(Pdf), pages, options: new RenderOptions(Dpi: 40), cancellationToken: TestContext!.CancellationToken);
                var count = 0;
                await foreach (var bitmap in results)
                {
                    using (bitmap)
                        ComparePage(bitmap, pages[count++]);
                }
                Assert.AreEqual(pages.Length, count);
            }
        }

        [TestMethod]
        public async Task EmptySelectionDoesNotLaunchWorkersOrParsePdf()
        {
            await foreach (var bitmap in _converter.ToImagesAsync(new MemoryStream([], writable: false), [], cancellationToken: TestContext!.CancellationToken))
            {
                bitmap.Dispose();
                Assert.Fail("An empty selection must not return bitmaps.");
            }
        }

        [TestMethod]
        public async Task DisposedPoolRejectsNewJobs()
        {
            var pool = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
            await pool.DisposeAsync();
            await pool.DisposeAsync();
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => pool.ToImageAsync(OpenPdf(Pdf), cancellationToken: TestContext!.CancellationToken));
        }

        [TestMethod]
        public async Task SlowFirstPageAllowsBoundedLookAheadButPreservesOrder()
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext!.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var fourth = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var workers = new SemaphoreSlim(2);
            var started = 0;
            var output = new List<int>();
            async Task<int> Render(int page, CancellationToken token)
            {
                await workers.WaitAsync(token);
                try
                {
                    Interlocked.Increment(ref started);
                    if (page == 0)
                        await first.Task.WaitAsync(token);
                    if (page == 3)
                        fourth.TrySetResult();
                    return page;
                }
                finally { workers.Release(); }
            }
            async Task Consume()
            {
                await foreach (var item in OrderedScheduler.RunAsync(Enumerable.Range(0, 9), 4, Render, timeout.Token))
                    output.Add(item);
            }
            var consume = Consume();
            try
            {
                await fourth.Task.WaitAsync(timeout.Token);
                Assert.AreEqual(4, Volatile.Read(ref started), "The look-ahead window must be bounded.");
                Assert.IsEmpty(output, "Output must wait for the first page.");
            }
            finally { first.TrySetResult(); }
            await consume;
            Assert.AreSequenceEqual([.. Enumerable.Range(0, 9)], output);
        }

        [TestMethod]
        public async Task EarlyEnumerationExitCancelsAndObservesPendingJobs()
        {
            var cancelled = 0;
            async Task<int> Render(int page, CancellationToken token)
            {
                if (page == 0)
                    return page;
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { Interlocked.Increment(ref cancelled); throw; }
                return page;
            }
            await foreach (var _ in OrderedScheduler.RunAsync(Enumerable.Range(0, 10), 4, Render, TestContext!.CancellationToken))
                break;
            Assert.AreEqual(3, cancelled);
        }

        [TestMethod]
        public async Task EarlyEnumerationExitDisposesCompletedPendingResults()
        {
            var results = new List<DisposableResult>();
            async Task<DisposableResult> Render(int page, CancellationToken token)
            {
                var result = new DisposableResult();
                results.Add(result);
                if (page == 0)
                    return result;

                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { return result; }
                return result;
            }

            await foreach (var result in OrderedScheduler.RunAsync(Enumerable.Range(0, 10), 4, Render, TestContext!.CancellationToken))
            {
                result.Dispose(); // The yielded result belongs to the caller.
                break;
            }

            Assert.HasCount(4, results);
            Assert.IsTrue(results.All(result => result.IsDisposed));
        }

        [TestMethod]
        public async Task SchedulerDisposesLateResultWhenCancellationWinsDuringRender()
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext!.CancellationToken);
            var pending = new TaskCompletionSource<DisposableResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var result = new DisposableResult();
            var pages = OrderedScheduler.RunAsync([0], 1, (_, _) => pending.Task, cancel.Token);
            await using var iterator = pages.GetAsyncEnumerator(TestContext.CancellationToken);
            var moveNext = iterator.MoveNextAsync().AsTask();

            Assert.IsFalse(moveNext.IsCompleted);
            cancel.Cancel();
            pending.SetResult(result);
            await Assert.ThrowsAsync<OperationCanceledException>(() => moveNext);
            Assert.IsTrue(result.IsDisposed);
        }

        [TestMethod]
        public async Task ThrowingCancellationCallbackStillDisposesPendingResults()
        {
            var results = new List<DisposableResult>();
            CancellationTokenRegistration registration = default;
            Task<DisposableResult> Render(int page, CancellationToken token)
            {
                if (page == 0)
                    registration = token.Register(() => throw new IOException("cancellation callback"));
                var result = new DisposableResult();
                results.Add(result);
                return Task.FromResult(result);
            }

            try
            {
                await Assert.ThrowsExactlyAsync<AggregateException>(async () =>
                {
                    await foreach (var result in OrderedScheduler.RunAsync(Enumerable.Range(0, 10), 4, Render, TestContext!.CancellationToken))
                    {
                        result.Dispose();
                        break;
                    }
                });
                Assert.HasCount(4, results);
                Assert.IsTrue(results.All(result => result.IsDisposed));
            }
            finally
            {
                registration.Dispose();
            }
        }

        [TestMethod]
        public async Task CanceledSchedulerDoesNotScheduleMorePages()
        {
            using var cancellation = new CancellationTokenSource();
            var started = 0;
            Task<int> Render(int page, CancellationToken token)
            {
                started++;
                return Task.FromResult(page);
            }

            await using var iterator = OrderedScheduler.RunAsync(Enumerable.Range(0, 10), 2, Render, cancellation.Token).GetAsyncEnumerator(TestContext!.CancellationToken);
            Assert.IsTrue(await iterator.MoveNextAsync());
            Assert.AreEqual(2, started);
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(async () => await iterator.MoveNextAsync());
            Assert.AreEqual(2, started);

            await using var canceled = OrderedScheduler.RunAsync(Enumerable.Range(0, 10), 2, Render, cancellation.Token).GetAsyncEnumerator(TestContext!.CancellationToken);
            await Assert.ThrowsAsync<OperationCanceledException>(async () => await canceled.MoveNextAsync());
            Assert.AreEqual(2, started);
        }

        [TestMethod]
        [DataRow(-1)]
        [DataRow(0)]
        [DataRow(int.MaxValue)]
        public async Task InvalidFrameLengthsAreRejected(int length)
        {
            using var stream = new MemoryStream(BitConverter.GetBytes(length));
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => WorkerProtocol.ReadMessageAsync(stream, TestContext!.CancellationToken));
        }

        [TestMethod]
        public async Task TruncatedFrameIsRejected()
        {
            using var stream = new MemoryStream([4, 0, 0, 0, 1]);
            await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => WorkerProtocol.ReadMessageAsync(stream, TestContext!.CancellationToken));
        }

        [TestMethod]
        public async Task InvalidBitmapDimensionsAreRejectedBeforeNativeAllocation()
        {
            var payload = WorkerProtocol.CreateMessage(writer =>
            {
                writer.Write((byte)WorkerResponse.Success);
                writer.Write(int.MaxValue);
                writer.Write(int.MaxValue);
                writer.Write((int)SKColorType.Bgra8888);
                writer.Write((int)SKAlphaType.Premul);
                writer.Write(4);
                writer.Write(4);
                writer.Write(0);
            });
            using var pipe = new MemoryStream();

            WorkerProtocol.WriteMessage(pipe, payload);
            WorkerProtocol.WriteMessage(pipe, [1, 2, 3]);
            pipe.Position = 0;
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => WorkerProtocol.ReadIpcBitmapAsync(pipe, default, TestContext!.CancellationToken));
            pipe.Position = sizeof(int) + payload.Length;
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => WorkerProtocol.ReadIpcBitmapAsync(pipe, default, TestContext!.CancellationToken));
        }

        [TestMethod]
        public async Task ChunkedBitmapTransferPreservesEveryPixelByte()
        {
            using var original = new SKBitmap(1025, 517, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var pipe = new MemoryStream();

            new Random(42).NextBytes(original.GetPixelSpan());
            WorkerProtocol.WriteBitmapResponse(pipe, original.GetPixels(), original.Width, original.Height, original.RowBytes);
            pipe.Position = 0;

            using var decoded = await WorkerProtocol.ReadIpcBitmapAsync(pipe, default, TestContext!.CancellationToken);

            AssertBitmapsEqual(original, decoded);
            Assert.AreEqual(pipe.Length, pipe.Position);
        }
    }
}
#endif