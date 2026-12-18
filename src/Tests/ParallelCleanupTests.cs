#if NET11_0_OR_GREATER
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PDFtoImage.Parallel;
using PDFtoImage.Parallel.Internals;
using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage.Tests
{
    [TestClass, DoNotParallelize]
    public sealed class ParallelCleanupTests : TestBase
    {
        private static readonly byte[] Pdf = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "Assets", "SocialPreview.pdf"));
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;

        private sealed class ObservedWorker(WorkerConnection? worker, bool fail) : WorkerConnection(Stream.Null)
        {
            internal bool Disposed { get; private set; }

            public override void Dispose()
            {
                Disposed = true;
                worker?.Dispose();
                if (fail)
                    throw new IOException("worker cleanup");
            }
        }

        private static ObservedWorker[] ObserveWorkers(WorkerPool pool)
        {
            var slots = (IEnumerable)typeof(WorkerPool).GetField("_workers", Fields)!.GetValue(pool)!;
            return [.. slots.Cast<object>().Select((slot, index) =>
            {
                var field = slot.GetType().GetField("Worker", Fields)!;
                var observed = new ObservedWorker((WorkerConnection)field.GetValue(slot)!, fail: index == 0);
                field.SetValue(slot, observed);
                return observed;
            })];
        }

        private static void AssertSynchronizationResourcesDisposed(WorkerPool pool)
        {
            var slots = (SemaphoreSlim)typeof(WorkerPool).GetField("_slots", Fields)!.GetValue(pool)!;
            var documentCleanup = (SemaphoreSlim)typeof(WorkerPool).GetField("_documentCleanup", Fields)!.GetValue(pool)!;
            var shutdown = (CancellationTokenSource)typeof(WorkerPool).GetField("_shutdown", Fields)!.GetValue(pool)!;
            Assert.ThrowsExactly<ObjectDisposedException>(() => slots.Wait(0));
            Assert.ThrowsExactly<ObjectDisposedException>(() => documentCleanup.Wait(0));
            Assert.ThrowsExactly<ObjectDisposedException>(() => _ = shutdown.Token);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task FailingWorkerDoesNotPreventOtherWorkersFromBeingDisposed(bool asynchronous)
        {
            var pool = new WorkerPool(2);
            Process[] processes = [];
            try
            {
                var request = new PdfRequest(Pdf, null);
                await Task.WhenAll(pool.GetPageCountAsync(request, TestContext!.CancellationToken), pool.GetPageCountAsync(request, TestContext.CancellationToken));
                processes = [.. pool.WorkerProcessIds.Select(Process.GetProcessById)];
                Assert.HasCount(2, processes);
                var observed = ObserveWorkers(pool);
                var error = asynchronous
                    ? await Assert.ThrowsExactlyAsync<AggregateException>(() => pool.DisposeAsync().AsTask())
                    : Assert.ThrowsExactly<AggregateException>(pool.Dispose);

                Assert.HasCount(1, error.InnerExceptions);
                Assert.AreEqual("worker cleanup", error.InnerExceptions[0].Message);
                Assert.IsTrue(observed.All(worker => worker.Disposed));
                Assert.IsTrue(processes.All(process => process.HasExited));
                AssertSynchronizationResourcesDisposed(pool);
                pool.Dispose();
                await Assert.ThrowsExactlyAsync<AggregateException>(() => pool.DisposeAsync().AsTask());
            }
            finally
            {
                pool.Dispose();
                foreach (var process in processes)
                {
                    if (!process.HasExited)
                        process.Kill();
                    process.Dispose();
                }
            }
        }

        [TestMethod]
        public async Task ConcurrentCleanupDoesNotMissTemporarilyLeasedIdleWorker()
        {
            await using var pool = new WorkerPool(1);
            var request = new PdfRequest(Pdf, null);
            await pool.GetPageCountAsync(request, TestContext!.CancellationToken);

            var poolType = typeof(WorkerPool);
            var documentCleanup = (SemaphoreSlim)poolType.GetField("_documentCleanup", Fields)!.GetValue(pool)!;
            var slots = (SemaphoreSlim)poolType.GetField("_slots", Fields)!.GetValue(pool)!;
            var available = poolType.GetField("_available", Fields)!.GetValue(pool)!;
            var tryPop = available.GetType().GetMethod("TryPop")!;
            var push = available.GetType().GetMethod("Push")!;
            object?[] arguments = [null];

            Assert.IsTrue(documentCleanup.Wait(0, TestContext.CancellationToken));
            var slotPermitHeld = false;
            var slotHeld = false;
            Task? release = null;

            try
            {
                Assert.IsTrue(slots.Wait(0, TestContext.CancellationToken));
                slotPermitHeld = true;
                Assert.IsTrue((bool)tryPop.Invoke(available, arguments)!);
                slotHeld = true;

                // Simulate another cleanup temporarily owning this otherwise idle worker.
                // This release must wait until the worker is visible again before scanning.
                release = pool.ReleaseDocumentAsync(request);
                Assert.IsFalse(release.IsCompleted, "A concurrent cleanup must wait until another cleanup returns its temporary worker leases.");
            }
            finally
            {
                if (slotHeld)
                    push.Invoke(available, [arguments[0]]);

                if (slotPermitHeld)
                    slots.Release();

                documentCleanup.Release();
            }

            await release!;
            Assert.IsTrue(pool.WorkerDocumentIds.All(id => id == null));
        }

        private sealed class FailingStopPool : WorkerPool
        {
            internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource AllowCleanup = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal bool ResourcesDisposed;

            internal FailingStopPool() : base(1) { }

            internal void AddWorker(WorkerConnection worker)
            {
                var slots = (IList)typeof(WorkerPool).GetField("_workers", Fields)!.GetValue(this)!;
                slots.Add(new Slot { Worker = worker });
            }

            protected override async Task<WorkerConnection> StartWorkerAsync(CancellationToken cancellationToken)
            {
                Started.TrySetResult();
                await AllowCleanup.Task;
                cancellationToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException("The test must cancel startup.");
            }

            protected override void StopWorkers() => throw new IOException("stop workers");

            protected override void DisposeResources()
            {
                ResourcesDisposed = true;
                throw new IOException("pool resources");
            }
        }

        [TestMethod]
        public async Task StopFailureStillDrainsOperationsAndAggregatesResourceErrors()
        {
            var pool = new FailingStopPool();
            var first = new ObservedWorker(null, fail: true);
            var second = new ObservedWorker(null, fail: false);
            pool.AddWorker(first);
            pool.AddWorker(second);
            var request = pool.GetPageCountAsync(new PdfRequest(Pdf, null), TestContext!.CancellationToken);
            await pool.Started.Task.WaitAsync(TestContext.CancellationToken);
            var dispose = pool.DisposeAsync().AsTask();
            try
            {
                Assert.IsFalse(dispose.IsCompleted, "DisposeAsync must drain even after StopWorkers throws.");
                Assert.IsFalse(pool.ResourcesDisposed);
            }
            finally
            {
                pool.AllowCleanup.TrySetResult();
            }
            await Assert.ThrowsAsync<OperationCanceledException>(() => request);
            var error = await Assert.ThrowsExactlyAsync<AggregateException>(() => dispose.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken));
            Assert.AreSequenceEqual(["stop workers", "worker cleanup", "pool resources"], [.. error.InnerExceptions.Select(exception => exception.Message)]);
            Assert.IsTrue(first.Disposed && second.Disposed);
            Assert.IsTrue(pool.ResourcesDisposed);
            AssertSynchronizationResourcesDisposed(pool);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ProcessorAggregatesShutdownAndWorkerCleanupErrors(bool asynchronous)
        {
            var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
            try
            {
                using var warmup = await processor.ToImageAsync(new MemoryStream(Pdf), options: new RenderOptions(Dpi: 40), cancellationToken: TestContext!.CancellationToken);
                var pool = (WorkerPool)typeof(ParallelPdfProcessor).GetField("_pool", Fields)!.GetValue(processor)!;
                var workers = ObserveWorkers(pool);
                var shutdown = (CancellationTokenSource)typeof(ParallelPdfProcessor).GetField("_shutdown", Fields)!.GetValue(processor)!;
                using var registration = shutdown.Token.Register(() => throw new IOException("shutdown callback"));
                var error = asynchronous
                    ? await Assert.ThrowsExactlyAsync<AggregateException>(() => processor.DisposeAsync().AsTask())
                    : Assert.ThrowsExactly<AggregateException>(processor.Dispose);
                Assert.AreEquivalent(new[] { "shutdown callback", "worker cleanup" }, error.Flatten().InnerExceptions.Select(exception => exception.Message).ToArray());
                Assert.IsTrue(workers.All(worker => worker.Disposed));
                AssertSynchronizationResourcesDisposed(pool);

                processor.Dispose();
                var repeated = await Assert.ThrowsExactlyAsync<AggregateException>(() => processor.DisposeAsync().AsTask());
                Assert.AreEquivalent(new[] { "shutdown callback", "worker cleanup" }, repeated.InnerExceptions.Select(exception => exception.Message).ToArray());
            }
            finally
            {
                processor.Dispose();
            }
        }

        [TestMethod, OSCondition(OperatingSystems.Windows)]
        public void PdfRequestRetriesFailedTempFileDeletion()
        {
            var path = Path.Combine(Path.GetTempPath(), "PDFtoImage.Tests." + Guid.NewGuid().ToString("N") + ".pdf");
            File.WriteAllBytes(path, Pdf);
            var lifetime = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var releaseCount = 0;
            var request = new PdfRequest(path, lifetime, null, _ => releaseCount++);
            try
            {
                File.SetAttributes(path, FileAttributes.ReadOnly);
                Assert.ThrowsExactly<UnauthorizedAccessException>(request.Dispose);
                Assert.AreEqual(0, releaseCount);
                Assert.IsTrue(File.Exists(path));

                File.SetAttributes(path, FileAttributes.Normal);
                request.Dispose();
                request.Dispose();
                Assert.AreEqual(1, releaseCount);
                Assert.IsFalse(File.Exists(path));
            }
            finally
            {
                if (File.Exists(path))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                }
            }
        }

        private sealed class ReadOnlyPartialPdfStream(string directory) : MemoryStream
        {
            internal string? PartialPath;

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                PartialPath = Directory.GetFiles(directory).Single();
                File.SetAttributes(PartialPath, FileAttributes.ReadOnly);
                throw new IOException("copy failure");
            }
        }

        [TestMethod, OSCondition(OperatingSystems.Windows)]
        public async Task TempPdfCleanupPreservesCopyAndDeletionFailures()
        {
            var directory = Directory.CreateTempSubdirectory("PDFtoImage.Tests.");
            using var stream = new ReadOnlyPartialPdfStream(directory.FullName);
            try
            {
                var error = await Assert.ThrowsExactlyAsync<AggregateException>(() => PdfInputReader.WriteTempFileAsync(stream, directory.FullName, TestContext!.CancellationToken));
                Assert.HasCount(2, error.InnerExceptions);
                Assert.AreEqual("copy failure", error.InnerExceptions[0].Message);
                Assert.IsInstanceOfType<UnauthorizedAccessException>(error.InnerExceptions[1]);
            }
            finally
            {
                if (stream.PartialPath != null)
                {
                    File.SetAttributes(stream.PartialPath, FileAttributes.Normal);
                    File.Delete(stream.PartialPath);
                }
                directory.Delete();
            }
        }

        private sealed class FailingWriteStream(Exception error, Action? beforeFailure = null) : MemoryStream
        {
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                beforeFailure?.Invoke();
                return ValueTask.FromException(error);
            }
        }

        private sealed class FailingRenderWorker(Stream stream, Exception? cleanupError) : WorkerConnection(stream)
        {
            public override void Dispose()
            {
                if (IsDisposed)
                    return;
                base.Dispose();
                if (cleanupError != null)
                    throw cleanupError;
            }
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(false, true)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public async Task RenderFailurePreservesOriginalErrorAndWorkerCleanupFailure(bool cancelled, bool cleanupFails)
        {
            var directory = Path.Combine(Path.GetTempPath(), "PDFtoImage.Tests." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                Exception renderError = cancelled
                    ? new OperationCanceledException("render cancellation", new CancellationToken(true))
                    : new IOException("render failure");
                var cleanupError = new IOException("worker cleanup");
                using var stream = new FailingWriteStream(renderError);
                using var worker = new FailingRenderWorker(stream, cleanupFails ? cleanupError : null);
                var error = await Assert.ThrowsAsync<Exception>(() =>
                    worker.RenderPageAsync(0, default, ProcessorTransferMode.MemoryMappedFile, directory, TestContext!.CancellationToken));

                if (cleanupFails)
                {
                    Assert.IsInstanceOfType<AggregateException>(error);
                    var aggregate = (AggregateException)error;
                    Assert.HasCount(2, aggregate.InnerExceptions);
                    Assert.AreSame(cleanupError, aggregate.InnerExceptions[1]);
                    error = aggregate.InnerExceptions[0];
                }
                if (cancelled)
                {
                    Assert.AreSame(renderError, error);
                }
                else
                {
                    Assert.IsInstanceOfType<ParallelConversionException>(error);
                    Assert.AreSame(renderError, error.InnerException);
                }
                Assert.IsTrue(worker.IsDisposed);
                Assert.IsEmpty(Directory.GetFileSystemEntries(directory));
            }
            finally
            {
                Directory.Delete(directory);
            }
        }

        [TestMethod, OSCondition(OperatingSystems.Linux | OperatingSystems.OSX)]
        public async Task RenderFailurePreservesTempFileDeletionFailure()
        {
            var directory = Path.Combine(Path.GetTempPath(), "PDFtoImage.Tests." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var renderError = new IOException("render failure");
                using var stream = new FailingWriteStream(renderError, () =>
                {
                    // Force unlink to fail after the lifetime handle has been opened.
                    var path = Directory.GetFiles(directory).Single();
                    File.Move(path, path + ".moved");
                    Directory.CreateDirectory(path);
                });
                using var worker = new FailingRenderWorker(stream, null);
                var error = await Assert.ThrowsExactlyAsync<AggregateException>(() =>
                    worker.RenderPageAsync(0, default, ProcessorTransferMode.MemoryMappedFile, directory, TestContext!.CancellationToken));
                Assert.HasCount(2, error.InnerExceptions);
                Assert.IsInstanceOfType<ParallelConversionException>(error.InnerExceptions[0]);
                Assert.AreSame(renderError, error.InnerExceptions[0].InnerException);
                Assert.IsTrue(error.InnerExceptions[1] is IOException or UnauthorizedAccessException);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [TestMethod, OSCondition(OperatingSystems.Linux | OperatingSystems.OSX)]
        [DataRow(false)]
        [DataRow(true)]
        public void ProcessorRestrictsNewUnixTempDirectoriesWithoutChangingExistingPermissions(bool existing)
        {
            var directory = Path.Combine(Path.GetTempPath(), "PDFtoImage.Tests." + Guid.NewGuid().ToString("N"));
            var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            if (existing)
            {
                mode |= UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
                Directory.CreateDirectory(directory);
                File.SetUnixFileMode(directory, mode);
            }
            try
            {
                using var processor = new ParallelPdfProcessor(new ProcessorOptions
                {
                    WorkerCount = 1,
                    TransferMode = ProcessorTransferMode.MemoryMappedFile,
                    TempDirectory = directory
                });
                Assert.AreEqual(mode, File.GetUnixFileMode(directory));
            }
            finally
            {
                Directory.Delete(directory);
            }
        }

        private sealed class IdleWorker() : WorkerConnection(Stream.Null);

        [TestMethod]
        public async Task PreCanceledFileOperationsDoNotAccessTempDirectory()
        {
            var missingDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            var token = new CancellationToken(true);
            using var stream = new MemoryStream(Pdf);
            await Assert.ThrowsAsync<OperationCanceledException>(() => PdfInputReader.WriteTempFileAsync(stream, missingDirectory, token));
            using var worker = new IdleWorker();
            await Assert.ThrowsAsync<OperationCanceledException>(() => worker.RenderPageAsync(0, default, ProcessorTransferMode.MemoryMappedFile, missingDirectory, token));
            Assert.IsFalse(worker.IsDisposed, "Pre-cancellation must not invalidate an idle worker.");
            Assert.IsFalse(Directory.Exists(missingDirectory));
        }

        private sealed class DelayedCancellationStream : MemoryStream
        {
            internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource AllowCleanup = new(TaskCreationOptions.RunContinuationsAsynchronously);

            internal DelayedCancellationStream() : base(new byte[1]) { }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                Started.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
                finally { await AllowCleanup.Task; }
                return 0;
            }
        }

        [TestMethod]
        public async Task ProcessorDisposeAsyncDoesNotWaitForPausedEnumeration()
        {
            var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
            var iterator = processor.ToImagesAsync(new MemoryStream(Pdf), options: new RenderOptions(Dpi: 40),
                cancellationToken: TestContext!.CancellationToken).GetAsyncEnumerator(TestContext.CancellationToken);

            try
            {
                Assert.IsTrue(await iterator.MoveNextAsync());
                iterator.Current.Dispose();

                await processor.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);
                await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () => await iterator.MoveNextAsync());
            }
            finally
            {
                await iterator.DisposeAsync();
                processor.Dispose();
            }
        }

        [TestMethod]
        public async Task ProcessorDisposeFailureStillWaitsForPublicRequestCleanup()
        {
            var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
            using var stream = new DelayedCancellationStream();
            try
            {
                using var warmup = await processor.ToImageAsync(new MemoryStream(Pdf), options: new RenderOptions(Dpi: 40), cancellationToken: TestContext!.CancellationToken);
                var pool = (WorkerPool)typeof(ParallelPdfProcessor).GetField("_pool", Fields)!.GetValue(processor)!;
                ObserveWorkers(pool);
                var request = processor.ToImageAsync(stream, cancellationToken: TestContext.CancellationToken);
                await stream.Started.Task.WaitAsync(TestContext.CancellationToken);
                var dispose = processor.DisposeAsync().AsTask();
                try
                {
                    Assert.IsFalse(dispose.IsCompleted, "A worker cleanup error must not bypass public request draining.");
                }
                finally
                {
                    stream.AllowCleanup.TrySetResult();
                }
                await Assert.ThrowsAsync<OperationCanceledException>(() => request);
                await Assert.ThrowsExactlyAsync<AggregateException>(() => dispose.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken));
                Assert.IsFalse(stream.CanRead);
            }
            finally
            {
                stream.AllowCleanup.TrySetResult();
                processor.Dispose();
            }
        }
    }
}
#endif
