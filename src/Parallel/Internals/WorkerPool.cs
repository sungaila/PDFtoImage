using SkiaSharp;
using System;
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
            internal int Jobs;
            internal bool Starting;
            internal bool ExitUnconfirmed;
        }

        private sealed class Waiter(int priority, long sequence, PdfRequest.DocumentState document, CancellationToken token) : IComparable<Waiter>
        {
            public TaskCompletionSource<Slot> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public CancellationToken Token { get; } = token;
            public PdfRequest.DocumentState Document { get; } = document;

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

        // All slot transitions and queue operations run under this lock. IPC runs outside it.
        private readonly Lock _gate = new();
        private readonly List<Slot> _workers = [];
        protected readonly List<Slot> _available = [];
        private readonly SortedSet<Waiter> _waiting = [];
        private readonly CancellationTokenSource _shutdown = new();
        private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly ProcessorTransferMode _transferMode;
        private readonly string _tempDirectory;
        private readonly TimeSpan? _startupTimeout;
        private readonly TimeSpan? _queueTimeout;
        private readonly TimeSpan? _renderTimeout;
        private readonly TimeSpan? _workerLifetime;
        private readonly int? _maxJobsPerWorker;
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
            _transferMode = transferMode;
            _tempDirectory = tempDirectory ?? System.IO.Path.GetTempPath();
            _startupTimeout = options.WorkerStartupTimeout;
            _queueTimeout = options.QueueTimeout;
            _renderTimeout = options.RenderTimeout;
            _workerLifetime = options.MaxWorkerLifetime;
            _maxJobsPerWorker = options.MaxJobsPerWorker;
            _clock = timeProvider ?? TimeProvider.System;
            _telemetry = telemetry ?? ParallelTelemetry.For(null);
            if (_workerLifetime != null)
                _retirementTimer = _clock.CreateTimer(static state => ((WorkerPool)state!).RetireIdleWorkers(), this,
                    Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        protected virtual Task<WorkerConnection> StartWorkerAsync(CancellationToken cancellationToken) =>
            WorkerConnection.StartAsync(_startupTimeout, _clock, WorkerProcessLauncher.Start, cancellationToken);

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
                            ? TryReserveSlotLocked(null, warmed) : null;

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
                        await ReturnWorkerAsync(slot).ConfigureAwait(false);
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

            List<Slot>? matching = null;

            lock (_gate)
            {
                if (_disposed)
                    return;

                request.Document.Released = true;

                // Reserve only the workers that hold this document. Other requests can
                // finish their own unloads while these workers are responding.
                for (var index = _available.Count - 1; index >= 0; index--)
                {
                    var slot = _available[index];

                    if (slot.Worker?.LoadedDocument != request.Document)
                        continue;

                    _available.RemoveAt(index);
                    (matching ??= []).Add(slot);
                }

                if (matching == null)
                    return;

                _activeOperations++;
                PublishStateLocked();
            }

            try
            {
                if (matching.Count == 1)
                    await ReleaseDocumentFromIdleSlotAsync(matching[0], request.Id).ConfigureAwait(false);
                else
                    await Task.WhenAll(matching.Select(slot => ReleaseDocumentFromIdleSlotAsync(slot, request.Id))).ConfigureAwait(false);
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
            var outcome = "success";
            ParallelConversionError? category = null;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
            var activity = ParallelTelemetry.StartActivity(operation, _transferMode);

            try
            {
                slot = await AcquireAsync(request.Document, priority, cancellation.Token).ConfigureAwait(false);
                worker = await GetOrStartWorkerAsync(slot, cancellation.Token).ConfigureAwait(false);

                started = _clock.GetTimestamp();

                using var deadline = _renderTimeout is TimeSpan timeout ? new CancellationTokenSource(timeout, _clock) : null;
                using var operationCancellation = deadline != null
                    ? CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token, deadline.Token) : null;
                var token = operationCancellation?.Token ?? cancellation.Token;

                try
                {
                    if (_maxJobsPerWorker.HasValue && !token.IsCancellationRequested)
                        slot.Jobs++;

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
                outcome = FailureOutcome(failure);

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
                        await ReturnWorkerAsync(slot).ConfigureAwait(false);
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

        private static string FailureOutcome(Exception exception) => exception switch
        {
            OperationCanceledException => "cancelled",
            ParallelConversionException { Error: ParallelConversionError.Timeout } => "timeout",
            _ => "failed"
        };

        private async Task<Slot> AcquireAsync(PdfRequest.DocumentState document, int priority, CancellationToken cancellationToken)
        {
            CancellationTokenSource? deadline = null;
            CancellationTokenSource? queueCancellation = null;
            Waiter waiter;
            var enqueuedAt = _clock.GetTimestamp();

            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(_disposed, typeof(ParallelPdfProcessor));

                if (_waiting.Count == 0 && TryReserveSlotLocked(document) is { } immediate)
                {
                    PublishStateLocked();

                    return immediate;
                }

                if (_queueTimeout is TimeSpan timeout)
                {
                    deadline = new CancellationTokenSource(timeout, _clock);
                    queueCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
                }

                waiter = new Waiter(priority, _sequence++, document, queueCancellation?.Token ?? cancellationToken);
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

                var slot = TryReserveSlotLocked(waiter.Document);

                if (slot == null)
                    break;

                _waiting.Remove(waiter);
                waiter.Completion.TrySetResult(slot);
            }
            PublishStateLocked();
        }

        private Slot? TryReserveSlotLocked(PdfRequest.DocumentState? document, HashSet<Slot>? warmed = null)
        {
            if (_leased >= EffectiveCapacity)
                return null;

            // Priority determines which job runs next. Among idle workers prefer
            // the same document, then an empty worker, then the most recent one.
            var chosenIndex = -1;
            for (var index = _available.Count - 1; index >= 0; index--)
            {
                var slot = _available[index];
                if (warmed != null && warmed.Contains(slot))
                    continue;

                var loaded = slot.Worker?.LoadedDocument;
                if (document == null || loaded == document)
                {
                    chosenIndex = index;
                    break;
                }

                if (chosenIndex < 0 || (loaded == null && _available[chosenIndex].Worker?.LoadedDocument != null))
                    chosenIndex = index;
            }

            Slot chosen;
            if (chosenIndex >= 0)
            {
                chosen = _available[chosenIndex];
                _available.RemoveAt(chosenIndex);
            }
            else
            {
                // Slots being unloaded or retired still count towards the process limit.
                if (_workers.Count >= WorkerCount)
                    return null;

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
            bool exited;

            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(_disposed, typeof(ParallelPdfProcessor));
                previous = slot.Worker;
                exited = previous?.HasExited == true;

                if (previous != null && !exited && !slot.Starting && !HasExpired(slot))
                    return previous;

                slot.Starting = true;
            }

            if (previous != null)
            {
                if (exited)
                    DiscardWorker(slot, previous, "crashed");
                else if (DetachWorker(slot, previous))
                    await RetireWorkerAsync(slot, previous).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();

            var startedAt = _clock.GetTimestamp();
            var outcome = "success";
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
                    slot.Jobs = 0;
                    slot.Starting = false;
                    PublishStateLocked();
                }

                return started;
            }
            catch (Exception exception)
            {
                outcome = FailureOutcome(exception);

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
            if (!DetachWorker(slot, worker))
                return;

            worker.Dispose();
            _telemetry.WorkerStopped(reason);
        }

        private bool DetachWorker(Slot slot, WorkerConnection worker)
        {
            lock (_gate)
            {
                if (!ReferenceEquals(slot.Worker, worker))
                    return false;

                slot.Worker = null;
                PublishStateLocked();

                return true;
            }
        }

        private async Task RetireWorkerAsync(Slot slot, WorkerConnection worker)
        {
            try
            {
                await worker.RetireAsync(_shutdown.Token).ConfigureAwait(false);
                _telemetry.WorkerStopped("recycled");
            }
            catch
            {
                // If the process wait fails, the slot must not be used to start a second worker.
                if (!worker.HasExited)
                {
                    lock (_gate)
                        slot.ExitUnconfirmed = true;
                }

                throw;
            }
        }

        private void RetireIdleWorkers()
        {
            var expired = new List<(Slot Slot, WorkerConnection Worker)>();

            lock (_gate)
            {
                if (_disposed)
                    return;

                for (var index = _available.Count - 1; index >= 0; index--)
                {
                    var slot = _available[index];

                    if (slot.Worker is not { } worker || !HasExpired(slot))
                        continue;

                    _available.RemoveAt(index);
                    slot.Worker = null;
                    expired.Add((slot, worker));
                    _activeOperations++;
                }

                PublishStateLocked();
            }

            foreach (var (slot, worker) in expired)
                _ = RetireSlotAsync(slot, worker);
        }

        private async Task RetireSlotAsync(Slot slot, WorkerConnection worker)
        {
            try
            {
                await RetireWorkerAsync(slot, worker).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                lock (_gate)
                    _retirementErrors.Add(exception);
            }
            finally
            {
                try
                {
                    ReturnIdleSlot(slot);
                }
                finally
                {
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

            TimeSpan? next = null;

            foreach (var slot in _available)
            {
                if (slot.Worker == null)
                    continue;

                var remaining = _workerLifetime!.Value - _clock.GetElapsedTime(slot.StartedAt);

                if (next == null || remaining < next)
                    next = remaining;
            }

            var dueTime = next is TimeSpan delay
                ? TimeSpan.FromTicks(Math.Clamp(delay.Ticks, 0, ProcessorOptions.MaximumTimerDuration.Ticks))
                : Timeout.InfiniteTimeSpan;

            _retirementTimer.Change(dueTime, Timeout.InfiniteTimeSpan);
        }

        private async Task ReturnWorkerAsync(Slot slot)
        {
            Guid? pendingUnload = null;
            WorkerConnection? retired = null;

            lock (_gate)
            {
                slot.Starting = false;
                _leased--;

                if (slot.Worker is { } worker && (HasExpired(slot) || (_maxJobsPerWorker is int maximum && slot.Jobs >= maximum)))
                {
                    retired = worker;
                    slot.Worker = null;
                    _activeOperations++;
                }
                else if (slot.Worker?.LoadedDocument is { Released: true } document)
                {
                    // Cancellation before the next load can leave a released PDF in the worker.
                    pendingUnload = document.Id;
                }
                else if (!slot.ExitUnconfirmed)
                    _available.Add(slot);

                PumpLocked();
            }

            if (retired != null)
                _ = RetireSlotAsync(slot, retired);
            else if (pendingUnload is Guid id)
            {
                await ReleaseDocumentFromIdleSlotAsync(slot, id).ConfigureAwait(false);
            }
        }

        private void ReturnIdleSlot(Slot slot)
        {
            lock (_gate)
            {
                if (!slot.ExitUnconfirmed)
                    _available.Add(slot);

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

        private async Task ReleaseDocumentFromIdleSlotAsync(Slot slot, Guid documentId)
        {
            try
            {
                if (slot.Worker is not { } worker || worker.DocumentId != documentId)
                    return;

                try
                {
                    using var deadline = _renderTimeout is TimeSpan timeout ? new CancellationTokenSource(timeout, _clock) : null;
                    using var cancellation = deadline != null ? CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token, deadline.Token) : null;

                    await worker.UnloadDocumentAsync(documentId, cancellation?.Token ?? _shutdown.Token).ConfigureAwait(false);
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
                ReturnIdleSlot(slot);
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