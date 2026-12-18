using SkiaSharp;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage.Parallel.Internals
{
    internal class WorkerPool : IDisposable, IAsyncDisposable
    {
        protected sealed class Slot
        {
            internal WorkerConnection? Worker;
            internal long StartedAt;
            internal bool Starting;
        }

        private sealed class Waiter(int priority, long sequence, CancellationToken token) : IComparable<Waiter>
        {
            public TaskCompletionSource<Slot> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public CancellationToken Token { get; } = token;

            private int Priority => priority;
            private long Sequence => sequence;

            public int CompareTo(Waiter? other)
            {
                if (other == null)
                    return -1;

                var order = other.Priority.CompareTo(Priority);

                return order != 0 ? order : Sequence.CompareTo(other.Sequence);
            }
        }

        private readonly Lock _gate = new();
        private readonly List<Slot> _workers = [];
        protected readonly ConcurrentStack<Slot> _available = new();
        protected readonly SemaphoreSlim _slots;
        private readonly SortedSet<Waiter> _waiting = [];
        private readonly SemaphoreSlim _documentCleanup = new(1, 1);
        private readonly CancellationTokenSource _shutdown = new();
        private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly ProcessorTransferMode _transferMode;
        private readonly string _tempDirectory;
        private readonly TimeSpan? _startupTimeout;
        private readonly TimeSpan? _queueTimeout;
        private readonly TimeSpan? _renderTimeout;
        private readonly TimeSpan? _workerLifetime;
        private readonly TimeProvider _clock;
        private readonly ITimer? _retirementTimer;
        private readonly ParallelTelemetry _telemetry;

        private TaskCompletionSource? _stateChanged;
        private long _sequence;
        private int _leased;
        private int _activeOperations;
        private int _reportedIdle;
        private int _reportedBusy;
        private int _reportedQueued;
        private bool _disposed;
        private bool _cleanupFinished;
        private readonly List<Exception> _retirementErrors = [];
        private List<Exception>? _cleanupErrors;

        internal WorkerPool(int workerCount, int? maxParallelism = null, ProcessorTransferMode transferMode = ProcessorTransferMode.Ipc,
            string? tempDirectory = null, ProcessorOptions? options = null, TimeProvider? timeProvider = null, ParallelTelemetry? telemetry = null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workerCount);
            if (maxParallelism is int maximum)
                ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);

            options ??= new ProcessorOptions();
            WorkerCount = workerCount;
            EffectiveCapacity = Math.Min(workerCount, maxParallelism ?? workerCount);
            _slots = new SemaphoreSlim(workerCount, workerCount);
            _transferMode = transferMode;
            _tempDirectory = tempDirectory ?? System.IO.Path.GetTempPath();
            _startupTimeout = options.WorkerStartupTimeout;
            _queueTimeout = options.QueueTimeout;
            _renderTimeout = options.RenderTimeout;
            _workerLifetime = options.MaxWorkerLifetime;
            _clock = timeProvider ?? TimeProvider.System;
            _telemetry = telemetry ?? ParallelTelemetry.For(null);
            if (_workerLifetime != null)
                _retirementTimer = _clock.CreateTimer(static state => ((WorkerPool)state!).RetireIdleWorkers(), this,
                    Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        protected virtual Task<WorkerConnection> StartWorkerAsync(CancellationToken cancellationToken) =>
            WorkerConnection.StartAsync(cancellationToken, _startupTimeout, _clock);

        protected virtual void StopWorkers() { }

        protected virtual void DisposeResources() { }

        public int WorkerCount { get; }

        internal int EffectiveCapacity { get; }

        public int[] WorkerProcessIds
        {
            get
            {
                lock (_gate)
                    return [.. _workers.Where(slot => slot.Worker != null).Select(slot => slot.Worker!.ProcessId)];
            }
        }

        public Guid?[] WorkerDocumentIds
        {
            get
            {
                lock (_gate)
                    return [.. _workers.Where(slot => slot.Worker != null).Select(slot => slot.Worker!.DocumentId)];
            }
        }

        public int[] WorkerDocumentLoadCounts
        {
            get
            {
                lock (_gate)
                    return [.. _workers.Where(slot => slot.Worker != null).Select(slot => slot.Worker!.DocumentLoadCount)];
            }
        }

        public void ThrowIfDisposed()
        {
            lock (_gate)
                ObjectDisposedException.ThrowIf(_disposed, typeof(ParallelPdfProcessor));
        }

        public Task<int> GetPageCountAsync(PdfRequest request, CancellationToken cancellationToken, int priority = 0) =>
            ExecuteAsync(request, "page_count", priority, static (_, count, _) => Task.FromResult(count), cancellationToken);

        internal Task<SizeF> GetPageSizeAsync(PdfRequest request, Index page, int priority, CancellationToken cancellationToken) =>
            ExecuteAsync(request, "page_size", priority, (worker, count, token) => worker.GetPageSizeAsync(ResolvePage(page, count), token), cancellationToken);

        internal Task<IReadOnlyList<SizeF>> GetPageSizesAsync(PdfRequest request, int priority, CancellationToken cancellationToken) =>
            ExecuteAsync(request, "page_sizes", priority, static (worker, count, token) => worker.GetPageSizesAsync(count, token), cancellationToken);

        public Task<SKBitmap> RenderPageAsync(PdfRequest request, Index page, RenderOptions options, CancellationToken cancellationToken, int priority = 0) =>
            ExecuteAsync(request, "render", priority, (worker, count, token) =>
                worker.RenderPageAsync(ResolvePage(page, count), options, _transferMode, _tempDirectory, token, request.Limits), cancellationToken);

        internal Task<EncodedPage> EncodePageAsync(PdfRequest request, Index page, RenderOptions options, ImageEncodingFormat format,
            int quality, int priority, CancellationToken cancellationToken) =>
            ExecuteAsync(request, "encode", priority, (worker, count, token) =>
                worker.EncodePageAsync(ResolvePage(page, count), options, format, quality, _transferMode, _tempDirectory, token), cancellationToken);

        private static int ResolvePage(Index page, int count)
        {
            var offset = page.GetOffset(count);

            if ((uint)offset >= (uint)count)
                throw new ArgumentOutOfRangeException(nameof(page), $"The page must be between 0 and {count - 1}.");

            return offset;
        }

        internal async Task WarmupAsync(CancellationToken cancellationToken)
        {
            BeginOperation();

            // Count each slot once, even if its worker expires while the next one starts.
            var warmed = new HashSet<Slot>();
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);

            try
            {
                while (true)
                {
                    Slot? slot;
                    Task? stateChanged = null;

                    lock (_gate)
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        ObjectDisposedException.ThrowIf(_disposed, typeof(ParallelPdfProcessor));

                        var starting = 0;

                        foreach (var candidate in _workers)
                        {
                            if (warmed.Contains(candidate))
                                continue;

                            if (candidate.Starting)
                                starting++;
                            else if (candidate.Worker is { IsDisposed: false, HasExited: false } && !HasExpired(candidate))
                                warmed.Add(candidate);
                        }

                        if (warmed.Count >= EffectiveCapacity)
                            return;

                        // Let queued conversions claim capacity first. Their starts count towards warmup.
                        slot = _waiting.Count == 0 && warmed.Count + starting < EffectiveCapacity
                            ? TryReserveSlotLocked(warmed) : null;

                        if (slot == null)
                            stateChanged = (_stateChanged ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
                        else
                            PublishStateLocked();
                    }

                    if (slot == null)
                    {
                        await stateChanged!.WaitAsync(cancellation.Token).ConfigureAwait(false);
                        continue;
                    }

                    try
                    {
                        await GetOrStartWorkerAsync(slot, cancellation.Token).ConfigureAwait(false);
                        warmed.Add(slot);
                    }
                    finally
                    {
                        ReturnSlot(slot, workerOperation: true);
                    }
                }
            }
            finally
            {
                EndOperation();
            }
        }

        public async Task ReleaseDocumentAsync(PdfRequest request)
        {
            if (!request.HasLoadedDocument)
                return;

            lock (_gate)
            {
                if (_disposed)
                    return;
                _activeOperations++;
            }

            try
            {
                // Cleanup temporarily reserves idle workers. Serialize scans so an idle worker
                // temporarily reserved by another cleanup is visible to the next scan.
                await _documentCleanup.WaitAsync().ConfigureAwait(false);
                try
                {
                    var idle = new List<Slot>();

                    lock (_gate)
                    {
                        if (_disposed)
                            return;

                        var count = _available.Count;

                        for (var index = 0; index < count && _slots.Wait(0); index++)
                        {
                            if (_available.TryPop(out var slot))
                                idle.Add(slot);
                            else
                            {
                                _slots.Release();
                                break;
                            }
                        }
                        PublishStateLocked();
                    }

                    await Task.WhenAll(idle.Select(slot => ReleaseDocumentFromIdleSlotAsync(slot, request))).ConfigureAwait(false);
                }
                finally
                {
                    _documentCleanup.Release();
                }
            }
            finally
            {
                EndOperation();
            }
        }

        private async Task<T> ExecuteAsync<T>(PdfRequest request, string operation, int priority,
            Func<WorkerConnection, int, CancellationToken, Task<T>> execute, CancellationToken cancellationToken)
        {
            BeginOperation();

            Slot? slot = null;
            WorkerConnection? worker = null;
            long? started = null;
            long pixels = 0;
            long bytes = 0;
            string outcome = "failed";
            ParallelConversionError? category = null;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
            var activity = ParallelTelemetry.StartActivity(operation, _transferMode);

            try
            {
                slot = await AcquireAsync(priority, cancellation.Token).ConfigureAwait(false);
                worker = await GetOrStartWorkerAsync(slot, cancellation.Token).ConfigureAwait(false);

                started = _clock.GetTimestamp();

                using var deadline = _renderTimeout is TimeSpan timeout ? new CancellationTokenSource(timeout, _clock) : null;
                using var operationCancellation = deadline != null
                    ? CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token, deadline.Token) : null;
                var token = operationCancellation?.Token ?? cancellation.Token;

                try
                {
                    var result = await worker.ExecuteAsync(request, (count, ct) => execute(worker, count, ct), token).ConfigureAwait(false);

                    if (token.IsCancellationRequested)
                    {
                        (result as IDisposable)?.Dispose();
                        token.ThrowIfCancellationRequested();
                    }
                    if (result is SKBitmap bitmap)
                    {
                        pixels = (long)bitmap.Width * bitmap.Height;
                        bytes = bitmap.ByteCount;
                    }
                    else if (result is EncodedPage encoded)
                    {
                        pixels = encoded.Pixels;
                        bytes = encoded.Length;
                    }

                    outcome = "success";

                    return result;
                }
                catch (OperationCanceledException exception) when (!cancellation.IsCancellationRequested && deadline?.IsCancellationRequested == true)
                {
                    throw ParallelConversionException.FromTimeout(ParallelTimeoutPhase.Render, exception);
                }
            }
            catch (Exception failure)
            {
                category = (failure as ParallelConversionException)?.Error;
                outcome = failure is OperationCanceledException ? "cancelled" :
                    category == ParallelConversionError.Timeout ? "timeout" : "failed";
                if (slot != null && worker is { IsReusable: false })
                {
                    try
                    {
                        DiscardWorker(slot, worker, category == ParallelConversionError.WorkerCrashed ? "crashed" : "discarded");
                    }
                    catch (Exception cleanup)
                    {
                        throw new AggregateException("The worker operation and its cleanup failed.", failure, cleanup);
                    }
                }
                throw;
            }
            finally
            {
                try
                {
                    if (slot != null)
                        ReturnSlot(slot, workerOperation: true);
                }
                finally
                {
                    EndOperation();
                }
                ParallelTelemetry.FinishActivity(activity, outcome, category);
                _telemetry.JobFinished(operation, _transferMode, outcome, category,
                    started is long timestamp ? _clock.GetElapsedTime(timestamp) : null, pixels, bytes);
            }
        }

        private async Task<Slot> AcquireAsync(int priority, CancellationToken cancellationToken)
        {
            CancellationTokenSource? deadline = null;
            CancellationTokenSource? queueCancellation = null;
            Waiter waiter;
            var enqueuedAt = _clock.GetTimestamp();

            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(_disposed, typeof(ParallelPdfProcessor));
                if (_waiting.Count == 0 && TryReserveSlotLocked() is { } immediate)
                {
                    PublishStateLocked();

                    return immediate;
                }

                if (_queueTimeout is TimeSpan timeout)
                {
                    deadline = new CancellationTokenSource(timeout, _clock);
                    queueCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
                }

                waiter = new Waiter(priority, _sequence++, queueCancellation?.Token ?? cancellationToken);
                _waiting.Add(waiter);
                PumpLocked();
            }

            using (deadline)
            using (queueCancellation)
            using (waiter.Token.UnsafeRegister(static (state, _) =>
            {
                var (pool, job) = ((WorkerPool, Waiter))state!;
                pool.CancelWaiter(job);
            }, (this, waiter)))
            {
                var outcome = "cancelled";

                try
                {
                    var slot = await waiter.Completion.Task.ConfigureAwait(false);

                    outcome = "success";

                    return slot;
                }
                catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested && deadline?.IsCancellationRequested == true)
                {
                    outcome = "timeout";
                    throw ParallelConversionException.FromTimeout(ParallelTimeoutPhase.Queue, exception);
                }
                finally
                {
                    _telemetry.QueueFinished(_clock.GetElapsedTime(enqueuedAt), outcome);
                }
            }
        }

        private void CancelWaiter(Waiter waiter)
        {
            lock (_gate)
            {
                if (_waiting.Remove(waiter))
                {
                    waiter.Completion.TrySetCanceled(waiter.Token);
                    PumpLocked();
                }
            }
        }

        private void PumpLocked()
        {
            while (!_disposed && _waiting.Min is { } waiter)
            {
                if (waiter.Token.IsCancellationRequested)
                {
                    _waiting.Remove(waiter);
                    waiter.Completion.TrySetCanceled(waiter.Token);
                    continue;
                }

                var slot = TryReserveSlotLocked();

                if (slot == null)
                    break;

                _waiting.Remove(waiter);
                waiter.Completion.TrySetResult(slot);
            }
            PublishStateLocked();
        }

        private Slot? TryReserveSlotLocked(HashSet<Slot>? warmed = null)
        {
            if (_leased >= EffectiveCapacity || !_slots.Wait(0))
                return null;

            Slot? chosen = null;

            if (warmed != null)
            {
                var skipped = new Stack<Slot>();

                while (_available.TryPop(out var slot))
                {
                    if (!warmed.Contains(slot))
                    {
                        chosen = slot;
                        break;
                    }
                    skipped.Push(slot);
                }

                while (skipped.TryPop(out var slot))
                    _available.Push(slot);

                if (chosen == null && _workers.Count >= WorkerCount)
                {
                    _slots.Release();

                    return null;
                }
            }
            else
            {
                _available.TryPop(out chosen);
            }

            if (chosen == null)
            {
                chosen = new Slot();
                _workers.Add(chosen);
            }

            chosen.Starting = warmed != null || chosen.Worker == null || HasExpired(chosen);
            _leased++;

            return chosen;
        }

        private async Task<WorkerConnection> GetOrStartWorkerAsync(Slot slot, CancellationToken cancellationToken)
        {
            WorkerConnection? previous;

            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(_disposed, typeof(ParallelPdfProcessor));
                previous = slot.Worker;
                if (previous != null && !slot.Starting && !HasExpired(slot))
                    return previous;

                slot.Starting = true;
            }

            if (previous != null)
                DiscardWorker(slot, previous, previous.HasExited ? "crashed" : "recycled");

            var startedAt = _clock.GetTimestamp();
            var outcome = "failed";
            WorkerConnection? started = null;

            try
            {
                started = await StartWorkerAsync(cancellationToken).ConfigureAwait(false);
                lock (_gate)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ObjectDisposedException.ThrowIf(_disposed, typeof(ParallelPdfProcessor));
                    slot.Worker = started;
                    slot.StartedAt = _clock.GetTimestamp();
                    slot.Starting = false;
                    outcome = "success";
                    PublishStateLocked();
                }

                return started;
            }
            catch (Exception exception)
            {
                outcome = exception is OperationCanceledException ? "cancelled" :
                    exception is ParallelConversionException { Error: ParallelConversionError.Timeout } ? "timeout" : "failed";
                try
                {
                    started?.Dispose();
                }
                catch (Exception cleanup)
                {
                    throw new AggregateException("The worker startup and its cleanup failed.", exception, cleanup);
                }
                throw;
            }
            finally
            {
                _telemetry.WorkerStarted(_clock.GetElapsedTime(startedAt), outcome);
            }
        }

        private bool HasExpired(Slot slot) =>
            _workerLifetime is TimeSpan lifetime && _clock.GetElapsedTime(slot.StartedAt) >= lifetime;

        private void DiscardWorker(Slot slot, WorkerConnection worker, string reason)
        {
            lock (_gate)
            {
                if (!ReferenceEquals(slot.Worker, worker))
                    return;

                slot.Worker = null;
                PublishStateLocked();
            }

            worker.Dispose();
            _telemetry.WorkerStopped(reason);
        }

        private void RetireIdleWorkers()
        {
            var expired = new List<(Slot Slot, WorkerConnection Worker)>();

            lock (_gate)
            {
                if (_disposed)
                    return;

                var keep = new Stack<Slot>();

                while (_available.TryPop(out var slot))
                {
                    if (slot.Worker is { } worker && HasExpired(slot) && _slots.Wait(0))
                    {
                        slot.Worker = null;
                        expired.Add((slot, worker));
                        _activeOperations++;
                    }
                    else
                    {
                        keep.Push(slot);
                    }
                }

                while (keep.TryPop(out var slot))
                    _available.Push(slot);
                PublishStateLocked();
            }

            foreach (var (slot, worker) in expired)
            {
                try
                {
                    worker.Dispose();
                    _telemetry.WorkerStopped("recycled");
                }
                catch (Exception exception)
                {
                    lock (_gate)
                        _retirementErrors.Add(exception);
                }
                finally
                {
                    ReturnSlot(slot, workerOperation: false);
                    EndOperation();
                }
            }
        }

        private void PublishStateLocked()
        {
            var idle = _available.Count(slot => slot.Worker != null);
            var busy = _workers.Count(slot => slot.Worker != null) - idle;
            var queued = _waiting.Count;

            _telemetry.ChangeCounts(idle - _reportedIdle, busy - _reportedBusy, queued - _reportedQueued);
            (_reportedIdle, _reportedBusy, _reportedQueued) = (idle, busy, queued);

            _stateChanged?.TrySetResult();
            _stateChanged = null;

            if (_retirementTimer == null || _disposed)
                return;

            var next = TimeSpan.MaxValue;

            foreach (var slot in _available)
            {
                if (slot.Worker == null)
                    continue;

                var remaining = _workerLifetime!.Value - _clock.GetElapsedTime(slot.StartedAt);

                if (remaining < next)
                    next = remaining;
            }
            // System timers accept at most uint.MaxValue - 1 milliseconds in one interval.
            var maximum = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

            _retirementTimer.Change(next == TimeSpan.MaxValue ? Timeout.InfiniteTimeSpan
                : next <= TimeSpan.Zero ? TimeSpan.Zero : next > maximum ? maximum : next, Timeout.InfiniteTimeSpan);
        }

        private void ReturnSlot(Slot slot, bool workerOperation)
        {
            lock (_gate)
            {
                if (workerOperation)
                {
                    slot.Starting = false;
                    _leased--;
                }
                _available.Push(slot);
                _slots.Release();
                PumpLocked();
            }
        }

        public void Dispose()
        {
            WorkerConnection[] workers;

            lock (_gate)
            {
                if (_disposed)
                    return;

                _disposed = true;
                workers = [.. _workers.Where(slot => slot.Worker != null).Select(slot => slot.Worker!)];
                foreach (var slot in _workers)
                    slot.Worker = null;
                PublishStateLocked();
            }

            var errors = new List<Exception>();

            TryCleanup(_shutdown.Cancel, errors);
            TryCleanup(StopWorkers, errors);

            foreach (var worker in workers)
            {
                TryCleanup(worker.Dispose, errors);
                _telemetry.WorkerStopped("shutdown");
            }

            lock (_gate)
            {
                _cleanupErrors = errors;
                _cleanupFinished = true;
                CompleteDisposalIfDrained();
                if (errors.Count > 0)
                    throw new AggregateException("Worker pool cleanup failed.", errors);
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                Dispose();
            }
            catch (AggregateException)
            {
                /* Report all cleanup errors after draining below. */
            }

            await _drained.Task.ConfigureAwait(false);
        }

        private async Task ReleaseDocumentFromIdleSlotAsync(Slot slot, PdfRequest request)
        {
            try
            {
                if (slot.Worker is not { } worker || worker.DocumentId != request.Id)
                    return;

                try
                {
                    using var deadline = _renderTimeout is TimeSpan timeout ? new CancellationTokenSource(timeout, _clock) : null;
                    using var cancellation = deadline != null ? CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token, deadline.Token) : null;

                    await worker.UnloadDocumentAsync(request.Id, cancellation?.Token ?? _shutdown.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
                {
                    // Pool disposal is already terminating the worker.
                }
                catch
                {
                    DiscardWorker(slot, worker, "cleanup_failed");
                }
            }
            finally
            {
                ReturnSlot(slot, workerOperation: false);
            }
        }

        private void BeginOperation()
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, typeof(ParallelPdfProcessor));
                _activeOperations++;
            }
        }

        private void EndOperation()
        {
            lock (_gate)
            {
                _activeOperations--;
                CompleteDisposalIfDrained();
            }
        }

        private void CompleteDisposalIfDrained()
        {
            if (!_cleanupFinished || _activeOperations != 0 || _drained.Task.IsCompleted)
                return;

            var errors = _cleanupErrors!;

            errors.AddRange(_retirementErrors);
            TryCleanup(DisposeResources, errors);
            if (_retirementTimer != null)
                TryCleanup(_retirementTimer.Dispose, errors);
            TryCleanup(_slots.Dispose, errors);
            TryCleanup(_documentCleanup.Dispose, errors);
            TryCleanup(_shutdown.Dispose, errors);

            if (errors.Count == 0)
                _drained.TrySetResult();
            else
                _drained.TrySetException(new AggregateException("Worker pool cleanup failed.", errors));
        }

        private static void TryCleanup(Action cleanup, List<Exception> errors)
        {
            try
            {
                cleanup();
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }
        }
    }
}