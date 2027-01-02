#if NET11_0_OR_GREATER
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;
using PDFtoImage.Parallel;
using PDFtoImage.Parallel.Internals;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage.Tests
{
    [TestClass, DoNotParallelize]
    public sealed class ParallelWorkerSchedulingTests : TestBase
    {
        private CancellationToken Token => TestContext!.CancellationToken;
        private static PdfRequest Request(byte id = 0) => new([id], null);

        private sealed class TestPool(ProcessorOptions options, TimeProvider clock, Func<int, CancellationToken, Task<WorkerConnection>> start, ParallelTelemetry? telemetry = null)
            : WorkerPool(options.WorkerCount ?? 1, options.SlotCount, options: options, timeProvider: clock, telemetry: telemetry)
        {
            internal int Starts;
            internal int? ReturnedSlots { get; private set; }

            protected override void DisposeResources() => ReturnedSlots = _available.Count;

            protected override Task<WorkerConnection> StartWorkerAsync(CancellationToken cancellationToken) =>
                start(Interlocked.Increment(ref Starts), cancellationToken);
        }

        private sealed class FakeWorker(Func<PdfRequest, CancellationToken, Task>? run = null, Stream? stream = null,
            Func<CancellationToken, Task>? retire = null)
            : WorkerConnection(stream ?? Stream.Null)
        {
            internal override async Task<T> ExecuteAsync<T>(PdfRequest request,
                Func<int, CancellationToken, Task<T>> execute, CancellationToken cancellationToken)
            {
                if (run != null)
                    await run(request, cancellationToken);
                return await execute(3, cancellationToken);
            }

            internal override async Task RetireAsync(CancellationToken shutdownToken)
            {
                if (retire != null)
                    await retire(shutdownToken);

                await base.RetireAsync(shutdownToken);
            }
        }

        private sealed class SlowReadWorker(Stream stream) : WorkerConnection(stream);

        private sealed class PausedLoadWorker(Stream stream) : WorkerConnection(stream)
        {
            internal TaskCompletionSource Reserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            internal override async Task<T> ExecuteAsync<T>(PdfRequest request,
                Func<int, CancellationToken, Task<T>> execute, CancellationToken cancellationToken)
            {
                if (DocumentId != null && DocumentId != request.Id)
                {
                    Reserved.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }

                return await base.ExecuteAsync(request, execute, cancellationToken);
            }
        }

        private sealed class BlockedResponse(byte[]? initialResponse = null) : MemoryStream
        {
            private ReadOnlyMemory<byte> _input = initialResponse;
            internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (!_input.IsEmpty)
                {
                    var count = Math.Min(buffer.Length, _input.Length);

                    _input[..count].CopyTo(buffer);
                    _input = _input[count..];

                    return count;
                }

                Started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return 0;
            }
        }

        private sealed class Clock : TimeProvider
        {
            private readonly Lock _gate = new();
            private readonly System.Collections.Generic.List<Alarm> _alarms = [];
            private long _timestamp;

            public override long TimestampFrequency => TimeSpan.TicksPerSecond;

            public override long GetTimestamp() => Volatile.Read(ref _timestamp);

            public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                Assert.AreEqual(Timeout.InfiniteTimeSpan, period);
                lock (_gate)
                {
                    var alarm = new Alarm(this, () => callback(state));
                    _alarms.Add(alarm);
                    alarm.Change(dueTime, period);
                    return alarm;
                }
            }

            internal void Advance(TimeSpan elapsed)
            {
                Action[] due;
                lock (_gate)
                {
                    _timestamp += elapsed.Ticks;
                    var alarms = _alarms.Where(a => a.Due <= _timestamp).ToArray();
                    foreach (var alarm in alarms)
                        alarm.Due = long.MaxValue;
                    due = [.. alarms.Select(a => a.Fire)];
                }
                foreach (var fire in due)
                    fire();
            }

            private sealed class Alarm(Clock owner, Action fire) : ITimer
            {
                internal Action Fire => fire;
                internal long Due = long.MaxValue;

                public bool Change(TimeSpan dueTime, TimeSpan period)
                {
                    lock (owner._gate)
                    {
                        Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : owner._timestamp + dueTime.Ticks;
                        return true;
                    }
                }

                public void Dispose()
                {
                    lock (owner._gate)
                        owner._alarms.Remove(this);
                }

                public ValueTask DisposeAsync()
                {
                    Dispose();
                    return ValueTask.CompletedTask;
                }
            }
        }

        private sealed class ExpiringStartupClock : TimeProvider
        {
            internal TimeSpan? StartupDelay { get; private set; }

            public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                StartupDelay = dueTime;
                callback(state);
                return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task StartupDeadlineCoversTheHandshakeAndTerminatesTheWorker(bool cancelByCaller)
        {
            var clock = new Clock();
            var pipeName = Guid.NewGuid().ToString("N");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            NamedPipeClientStream? client = null;
            SafeProcessHandle? process = null;

            // Hold back the real worker's Hello. The host sees only the start of a frame.
            SafeProcessHandle Start(string hostPipe, out SafeFileHandle? lifetime)
            {
                client = new NamedPipeClientStream(".", hostPipe, PipeDirection.InOut, PipeOptions.Asynchronous);
                process = WorkerProcessLauncher.Start(pipeName, out lifetime);

                return process;
            }

            timeout.CancelAfter(TimeSpan.FromSeconds(20));

            var startup = WorkerConnection.StartAsync(TimeSpan.FromSeconds(30), clock, Start, caller.Token);
            using var connection = client;

            Assert.IsNotNull(connection);
            Assert.IsNotNull(process);
            await connection.ConnectAsync(timeout.Token);
            await server.WaitForConnectionAsync(timeout.Token);
            await WorkerConnection.ReadHelloAsync(server, timeout.Token);

            using var child = Process.GetProcessById(process.ProcessId);

            await connection.WriteAsync(new byte[] { 5 }, timeout.Token);
            Assert.IsFalse(startup.IsCompleted);

            if (cancelByCaller)
            {
                caller.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(() => startup.WaitAsync(TimeSpan.FromSeconds(5), Token));
            }
            else
            {
                clock.Advance(TimeSpan.FromSeconds(30));

                var error = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() => startup.WaitAsync(TimeSpan.FromSeconds(5), Token));

                Assert.AreEqual(ParallelConversionError.Timeout, error.Error);
                Assert.AreEqual(ParallelTimeoutPhase.WorkerStartup, error.TimeoutPhase);
            }

            Assert.IsTrue(process.IsClosed);
            Assert.IsTrue(child.HasExited);
        }

        [TestMethod]
        public async Task WorkerStartupDeadlineIsTypedAndCanBeDisabled()
        {
            var clock = new ExpiringStartupClock();
            await using var bounded = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 }, null, clock);
            var timeout = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() => bounded.WarmupAsync(Token));
            Assert.AreEqual(TimeSpan.FromSeconds(30), clock.StartupDelay);
            Assert.AreEqual(ParallelConversionError.Timeout, timeout.Error);
            Assert.AreEqual(ParallelTimeoutPhase.WorkerStartup, timeout.TimeoutPhase);
            Assert.IsEmpty(bounded.WorkerProcessIds);

            var noDeadline = new ExpiringStartupClock();
            await using var unbounded = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1, WorkerStartupTimeout = null }, null, noDeadline);
            await unbounded.WarmupAsync(Token);
            Assert.IsNull(noDeadline.StartupDelay);
            Assert.HasCount(1, unbounded.WorkerProcessIds);
        }

        [TestMethod]
        [DataRow(1, 1)]
        [DataRow(2, 2)]
        [DataRow(null, 3)]
        public async Task PerDocumentLimitControlsHowManyPagesAreScheduled(int? limit, int expected)
        {
            var options = new ProcessorOptions { WorkerCount = 3, MaxParallelismPerDocument = limit };
            await using var processor = new ParallelPdfProcessor(options);
            var pool = new TestPool(options, new Clock(), (_, _) =>
                Task.FromResult<WorkerConnection>(new FakeWorker(stream: new BlockedResponse())));
            var poolField = typeof(ParallelPdfProcessor).GetField("_pool", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await ((WorkerPool)poolField.GetValue(processor)!).DisposeAsync();
            poolField.SetValue(processor, pool);

            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
            await using var pages = processor.ToImagesAsync(new MemoryStream([0]), cancellationToken: TestContext!.CancellationToken).GetAsyncEnumerator(cancel.Token);
            var first = pages.MoveNextAsync().AsTask();
            try
            {
                Assert.AreEqual(expected, pool.Starts);
                if (limit.HasValue)
                {
                    Assert.AreEqual(3, await processor.GetPageCountAsync(new MemoryStream([1]), cancellationToken: Token)
                        .WaitAsync(TimeSpan.FromSeconds(5), Token));
                }
            }
            finally
            {
                await cancel.CancelAsync();
                await Assert.ThrowsAsync<OperationCanceledException>(() => first);
            }
        }

        [TestMethod]
        public async Task QueueUsesFullIntegerPriorityAndPreservesEqualPriorityOrder()
        {
            var order = new ConcurrentQueue<byte>();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = new FakeWorker(async (input, token) =>
            {
                var id = input.Bytes.Span[0];
                order.Enqueue(id);
                if (id == 0)
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(token);
                }
            });

            await using var pool = new TestPool(new ProcessorOptions(), new Clock(), (_, _) => Task.FromResult<WorkerConnection>(worker));
            var first = pool.GetPageCountAsync(Request(), Token);
            await entered.Task.WaitAsync(Token);
            var lowest = pool.GetPageCountAsync(Request(1), Token, int.MinValue);
            var high = pool.GetPageCountAsync(Request(2), Token, 42);
            var same = pool.GetPageCountAsync(Request(3), Token, 42);
            var highest = pool.GetPageCountAsync(Request(4), Token, int.MaxValue);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
            var dropped = pool.GetPageCountAsync(Request(5), cancel.Token, int.MaxValue);
            cancel.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => dropped);
            Assert.AreSequenceEqual(new byte[] { 0 }, [.. order]);
            release.TrySetResult();
            await Task.WhenAll(first, lowest, high, same, highest).WaitAsync(Token);
            Assert.AreSequenceEqual(new byte[] { 0, 4, 2, 3, 1 }, [.. order]);
            Assert.AreEqual(1, pool.Starts);
        }

        [TestMethod]
        public async Task QueueAndRenderTimeoutHaveIndependentPhases()
        {
            var clock = new Clock();
            using var delayedResponse = new BlockedResponse();
            var blocked = new SlowReadWorker(delayedResponse);
            await using var pool = new TestPool(new ProcessorOptions
            {
                QueueTimeout = TimeSpan.FromSeconds(2),
                RenderTimeout = TimeSpan.FromSeconds(5),
                WorkerStartupTimeout = null
            }, clock, (start, _) => Task.FromResult<WorkerConnection>(start == 1 ? blocked : new FakeWorker()));
            var first = pool.GetPageCountAsync(Request(1), Token);
            await delayedResponse.Started.Task.WaitAsync(Token);
            var queued = pool.GetPageCountAsync(Request(2), Token);
            clock.Advance(TimeSpan.FromSeconds(2));
            var error = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() => queued.WaitAsync(Token));
            Assert.AreEqual(ParallelConversionError.Timeout, error.Error);
            Assert.AreEqual(ParallelTimeoutPhase.Queue, error.TimeoutPhase);
            Assert.IsFalse(blocked.IsDisposed);

            clock.Advance(TimeSpan.FromSeconds(3));
            error = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() => first.WaitAsync(Token));
            Assert.AreEqual(ParallelConversionError.Timeout, error.Error);
            Assert.AreEqual(ParallelTimeoutPhase.Render, error.TimeoutPhase);
            Assert.IsTrue(blocked.IsDisposed);
            Assert.AreEqual(3, await pool.GetPageCountAsync(Request(3), Token));
            Assert.AreEqual(2, pool.Starts);
        }

        private static byte[] LoadResponse() => WorkerProtocol.CreateMessage(writer =>
        {
            writer.Write(1 + sizeof(int));
            writer.Write((byte)WorkerResponse.Success);
            writer.Write(3);
        });

        [TestMethod]
        public async Task AlternatingOpenDocumentsPreferTheirLoadedWorker()
        {
            // Each connection can service exactly one load and one unload.
            static WorkerConnection CreateWorker() => new SlowReadWorker(new BlockedResponse(
                [.. LoadResponse(), .. BitConverter.GetBytes(1), (byte)WorkerResponse.Success]));

            await using var pool = new TestPool(new ProcessorOptions { WorkerCount = 2 }, new Clock(),
                (_, _) => Task.FromResult(CreateWorker()));
            using var first = Request(1);
            using var second = Request(2);
            await pool.WarmupAsync(Token);

            foreach (var request in new[] { first, second, first, second })
                Assert.AreEqual(3, await pool.GetPageCountAsync(request, Token).WaitAsync(TimeSpan.FromSeconds(5), Token));

            Assert.AreSequenceEqual([1, 1], pool.WorkerDocumentLoadCounts);
            await pool.ReleaseDocumentAsync(first);
            await pool.ReleaseDocumentAsync(second);
            Assert.IsTrue(pool.WorkerDocumentIds.All(id => id == null));
        }

        [TestMethod]
        public async Task BlockedUnloadDoesNotDelayAnotherDocumentOnADifferentWorker()
        {
            var clock = new Clock();
            using var slow = new BlockedResponse(LoadResponse());
            using var fast = new BlockedResponse([.. LoadResponse(), .. BitConverter.GetBytes(1), (byte)WorkerResponse.Success]);
            var options = new ProcessorOptions { WorkerCount = 2, RenderTimeout = TimeSpan.FromSeconds(30) };
            await using var pool = new TestPool(options, clock, (attempt, _) =>
                Task.FromResult<WorkerConnection>(new SlowReadWorker(attempt == 1 ? slow : fast)));
            using var first = Request(1);
            using var second = Request(2);

            Assert.AreEqual(3, await pool.GetPageCountAsync(first, Token));

            var cleanup = pool.ReleaseDocumentAsync(first);

            await slow.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            try
            {
                Assert.AreEqual(3, await pool.GetPageCountAsync(second, Token));
                await pool.ReleaseDocumentAsync(second).WaitAsync(TimeSpan.FromSeconds(2), Token);
                Assert.IsFalse(cleanup.IsCompleted);
                Assert.Contains(first.Id, pool.WorkerDocumentIds);
                Assert.DoesNotContain(second.Id, pool.WorkerDocumentIds);
            }
            finally
            {
                clock.Advance(TimeSpan.FromSeconds(30));
                await cleanup.WaitAsync(TimeSpan.FromSeconds(5), Token);
            }

            Assert.HasCount(1, pool.WorkerDocumentIds);
            Assert.IsNull(pool.WorkerDocumentIds.Single());
        }

        [TestMethod]
        public async Task CancellationBeforeLoadingTheNextDocumentReleasesThePreviousOne()
        {
            using var stream = new BlockedResponse([.. LoadResponse(), .. BitConverter.GetBytes(1), (byte)WorkerResponse.Success]);
            var worker = new PausedLoadWorker(stream);
            await using var pool = new TestPool(new ProcessorOptions(), new Clock(), (_, _) => Task.FromResult<WorkerConnection>(worker));
            using var first = Request(1);
            using var second = Request(2);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

            Assert.AreEqual(3, await pool.GetPageCountAsync(first, Token));

            var next = pool.GetPageCountAsync(second, cancel.Token);

            await worker.Reserved.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            await pool.ReleaseDocumentAsync(first).WaitAsync(TimeSpan.FromSeconds(2), Token);
            cancel.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => next.WaitAsync(TimeSpan.FromSeconds(5), Token));
            Assert.IsNull(worker.DocumentId);
            Assert.IsTrue(worker.IsReusable);
            Assert.AreEqual(1, pool.Starts);
        }

        [TestMethod]
        public async Task ReleaseDocumentDoesNotWaitForBusySlot()
        {
            using var stream = new BlockedResponse(LoadResponse());
            await using var pool = new TestPool(new ProcessorOptions(), new Clock(), (_, _) =>
                Task.FromResult<WorkerConnection>(new SlowReadWorker(stream)));
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
            using var request = Request();
            var active = pool.GetPageSizeAsync(request, 0, 0, cancel.Token);

            await stream.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            try
            {
                await pool.ReleaseDocumentAsync(request).WaitAsync(TimeSpan.FromSeconds(2), Token);
                Assert.Contains(request.Id, pool.WorkerDocumentIds);
                Assert.IsFalse(active.IsCompleted);
            }
            finally
            {
                cancel.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(() => active);
            }
        }

        [TestMethod]
        public async Task SeparateUnloadDeadlineDiscardsOnlyTheUnresponsiveWorker()
        {
            var clock = new Clock();
            using var stream = new BlockedResponse(LoadResponse());
            var worker = new SlowReadWorker(stream);
            var options = new ProcessorOptions { RenderTimeout = TimeSpan.FromSeconds(1) };
            await using var pool = new TestPool(options, clock, (attempt, _) =>
                Task.FromResult<WorkerConnection>(attempt == 1 ? worker : new FakeWorker()));
            using var input = Request();

            Assert.AreEqual(3, await pool.GetPageCountAsync(input, Token));
            clock.Advance(TimeSpan.FromMinutes(1));
            Assert.IsFalse(worker.IsDisposed);

            var cleanup = pool.ReleaseDocumentAsync(input);

            await stream.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.IsFalse(cleanup.IsCompleted);
            clock.Advance(TimeSpan.FromSeconds(1));
            await cleanup.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.IsTrue(worker.IsDisposed);
            Assert.AreEqual(3, await pool.GetPageCountAsync(Request(2), Token));
            Assert.AreEqual(2, pool.Starts);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task QueueGrantRacingCancellationAndShutdownReturnsTheSlot(bool shutdown)
        {
            var clock = new Clock();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = new FakeWorker((_, token) => release.Task.WaitAsync(token));
            await using var pool = new TestPool(new ProcessorOptions { QueueTimeout = TimeSpan.FromSeconds(1) }, clock,
                (_, _) => Task.FromResult<WorkerConnection>(worker));
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
            var active = pool.GetPageCountAsync(Request(), Token);
            var queued = pool.GetPageCountAsync(Request(1), cancel.Token);

            Assert.IsFalse(queued.IsCompleted);

            var race = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            async Task Compete(Action action)
            {
                await race.Task;
                action();
            }

            var actions = Task.WhenAll(Compete(() => release.SetResult()), Compete(cancel.Cancel),
                Compete(() => clock.Advance(TimeSpan.FromSeconds(1))), Compete(() =>
                {
                    if (shutdown)
                        pool.Dispose();
                }));

            race.SetResult();
            await actions.WaitAsync(TimeSpan.FromSeconds(5), Token);

            foreach (var job in new[] { active, queued })
            {
                try
                {
                    Assert.AreEqual(3, await job.WaitAsync(TimeSpan.FromSeconds(5), Token));
                }
                catch (OperationCanceledException) when (job.IsCanceled && (shutdown || job == queued))
                {
                    // Shutdown can cancel either job. Caller cancellation only targets the queued job.
                }
                catch (ParallelConversionException error) when (job == queued &&
                    error.Error == ParallelConversionError.Timeout && error.TimeoutPhase == ParallelTimeoutPhase.Queue)
                {
                    // The queue deadline may have expired before the slot was granted.
                }
                catch (ObjectDisposedException error) when (shutdown && job == queued &&
                    error.ObjectName == typeof(ParallelPdfProcessor).FullName)
                {
                    // Shutdown can mark the pool disposed after the grant and before its cancellation reaches the job.
                }
            }

            if (!shutdown)
                Assert.AreEqual(3, await pool.GetPageCountAsync(Request(2), Token).WaitAsync(TimeSpan.FromSeconds(5), Token));

            await pool.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.AreEqual(1, pool.ReturnedSlots);
            Assert.AreEqual(1, pool.Starts);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task WorkerRetiresAtTheFirstLifetimeLimit(bool ageFirst)
        {
            var clock = new Clock();
            var first = new FakeWorker();
            var second = new FakeWorker();
            var lifetime = TimeSpan.FromMinutes(1);
            var options = new ProcessorOptions { WorkerCount = 1, MaxWorkerLifetime = lifetime, MaxJobsPerWorker = 2 };
            await using var pool = new TestPool(options, clock, (attempt, _) =>
                Task.FromResult<WorkerConnection>(attempt == 1 ? first : second));

            await pool.WarmupAsync(Token);
            Assert.AreEqual(3, await pool.GetPageCountAsync(Request(), Token));
            Assert.IsFalse(first.IsDisposed);

            if (ageFirst)
                clock.Advance(lifetime);
            else
                Assert.AreEqual(3, await pool.GetPageCountAsync(Request(), Token));

            Assert.IsTrue(first.IsDisposed);
            Assert.AreEqual(1, pool.Starts);
            Assert.AreEqual(3, await pool.GetPageCountAsync(Request(), Token));
            Assert.AreEqual(2, pool.Starts);
            Assert.IsFalse(second.IsDisposed);
        }

        [TestMethod]
        [DataRow(false, true)]
        [DataRow(true, true)]
        [DataRow(true, false)]
        public async Task RetirementReturnsTheJobResultButReservesTheSlotUntilExit(bool ageLimit, bool retireAfterJob)
        {
            var clock = new Clock();
            var lifetime = TimeSpan.FromMinutes(1);
            var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishJob = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var retiring = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = new FakeWorker(async (_, token) =>
            {
                running.TrySetResult();
                await finishJob.Task.WaitAsync(token);
            }, retire: _ =>
            {
                retiring.TrySetResult();

                return exit.Task;
            });
            var options = new ProcessorOptions
            {
                WorkerCount = 1,
                MaxWorkerLifetime = ageLimit ? lifetime : null,
                MaxJobsPerWorker = ageLimit ? null : 1
            };
            await using var pool = new TestPool(options, clock, (attempt, _) =>
                Task.FromResult<WorkerConnection>(attempt == 1 ? first : new FakeWorker()));
            var timeout = TimeSpan.FromSeconds(5);

            try
            {
                var job = pool.GetPageCountAsync(Request(), Token);

                await running.Task.WaitAsync(timeout, Token);
                if (ageLimit && retireAfterJob)
                {
                    clock.Advance(lifetime);
                    Assert.IsFalse(retiring.Task.IsCompleted);
                }

                finishJob.SetResult();
                Assert.AreEqual(3, await job.WaitAsync(timeout, Token));

                if (ageLimit && !retireAfterJob)
                    clock.Advance(lifetime);

                await retiring.Task.WaitAsync(timeout, Token);

                var queued = pool.GetPageCountAsync(Request(2), Token);

                Assert.IsFalse(queued.IsCompleted);
                Assert.AreEqual(1, pool.Starts);
                exit.SetResult();
                Assert.AreEqual(3, await queued.WaitAsync(timeout, Token));
                Assert.AreEqual(2, pool.Starts);
            }
            finally
            {
                finishJob.TrySetResult();
                exit.TrySetResult();
            }
        }

        [TestMethod]
        public async Task DisposeAsyncWaitsForRetirementAfterCancellingItsGracePeriod()
        {
            var retiring = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = new FakeWorker(retire: async shutdownToken =>
            {
                using var registration = shutdownToken.Register(() => cancelled.TrySetResult());

                retiring.SetResult();
                await exit.Task;
            });
            await using var pool = new TestPool(new ProcessorOptions { MaxJobsPerWorker = 1 }, new Clock(),
                (_, _) => Task.FromResult<WorkerConnection>(worker));
            var timeout = TimeSpan.FromSeconds(5);

            try
            {
                Assert.AreEqual(3, await pool.GetPageCountAsync(Request(), Token).WaitAsync(timeout, Token));
                await retiring.Task.WaitAsync(timeout, Token);

                var disposal = pool.DisposeAsync().AsTask();

                await cancelled.Task.WaitAsync(timeout, Token);
                Assert.IsFalse(disposal.IsCompleted);
                exit.SetResult();
                await disposal.WaitAsync(timeout, Token);
                Assert.IsTrue(worker.IsDisposed);
            }
            finally
            {
                exit.TrySetResult();
            }
        }

        [TestMethod]
        public async Task WorkerLifetimeCanSpanMultipleTimerIntervals()
        {
            var clock = new Clock();
            var worker = new FakeWorker();
            var lifetime = TimeSpan.FromDays(60);
            var options = new ProcessorOptions { WorkerCount = 1, MaxWorkerLifetime = lifetime };
            await using var pool = new TestPool(options, clock, (_, _) => Task.FromResult<WorkerConnection>(worker));

            await pool.WarmupAsync(Token);
            clock.Advance(ProcessorOptions.MaximumTimerDuration);
            Assert.IsFalse(worker.IsDisposed);
            clock.Advance(lifetime - ProcessorOptions.MaximumTimerDuration);
            Assert.IsTrue(worker.IsDisposed);
            Assert.AreEqual(1, pool.Starts);
        }

        [TestMethod]
        public async Task WarmupCompletesWhenTheFirstWorkerExpiresDuringTheNextStart()
        {
            var clock = new Clock();
            var first = new FakeWorker();
            var second = new FakeWorker();
            var options = new ProcessorOptions { WorkerCount = 2, MaxWorkerLifetime = TimeSpan.FromSeconds(1) };
            await using var pool = new TestPool(options, clock, (attempt, _) =>
            {
                Assert.IsLessThanOrEqualTo(2, attempt, "Warmup tried to refill a slot that already completed its handshake.");
                clock.Advance(TimeSpan.FromSeconds(2));

                return Task.FromResult<WorkerConnection>(attempt == 1 ? first : second);
            });

            await pool.WarmupAsync(Token).WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.AreEqual(2, pool.Starts);
            Assert.IsTrue(first.IsDisposed);
            Assert.IsFalse(second.IsDisposed);
            Assert.AreEqual(3, await pool.GetPageCountAsync(Request(), Token));
            Assert.AreEqual(2, pool.Starts);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ConcurrentWarmupsShareAStartAndRecoverFromFailure(bool failFirst)
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var pool = new TestPool(new ProcessorOptions(), new Clock(), async (attempt, token) =>
            {
                await release.Task.WaitAsync(token);
                if (attempt == 1 && failFirst)
                    throw ParallelConversionException.FromError(ParallelConversionError.WorkerStartupFailed, "Startup failed.");

                return new FakeWorker();
            });
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
            var initial = pool.WarmupAsync(Token);
            var waiting = pool.WarmupAsync(Token);
            var cancelled = pool.WarmupAsync(cancel.Token);

            cancel.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled.WaitAsync(TimeSpan.FromSeconds(5), Token));
            Assert.IsFalse(waiting.IsCompleted);
            Assert.AreEqual(1, pool.Starts);
            release.SetResult();

            if (failFirst)
            {
                var error = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() => initial);

                Assert.AreEqual(ParallelConversionError.WorkerStartupFailed, error.Error);
            }
            else
            {
                await initial.WaitAsync(TimeSpan.FromSeconds(5), Token);
            }

            await waiting.WaitAsync(TimeSpan.FromSeconds(5), Token);
            await pool.WarmupAsync(Token);
            Assert.AreEqual(3, await pool.GetPageCountAsync(Request(), Token));
            Assert.AreEqual(failFirst ? 2 : 1, pool.Starts);
        }

        [TestMethod]
        public async Task WarmupRespectsEffectiveCapacityAndRecyclingWaitsForBusyWorker()
        {
            var clock = new Clock();
            var workers = new ConcurrentQueue<FakeWorker>();
            var entered = new TaskCompletionSource<FakeWorker>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var pool = new TestPool(new ProcessorOptions
            {
                WorkerCount = 4,
                SlotCount = 2,
                MaxWorkerLifetime = TimeSpan.FromMinutes(1)
            }, clock, (_, _) =>
            {
                FakeWorker? worker = null;
                worker = new FakeWorker(async (request, token) =>
                {
                    if (request.Bytes.Span[0] == 1)
                    {
                        entered.TrySetResult(worker!);
                        await release.Task.WaitAsync(token);
                    }
                });
                workers.Enqueue(worker);
                return Task.FromResult<WorkerConnection>(worker);
            });

            Assert.AreEqual(0, pool.Starts);
            await Task.WhenAll(pool.WarmupAsync(Token), pool.WarmupAsync(Token)).WaitAsync(Token);
            Assert.AreEqual(2, pool.Starts);
            var active = pool.GetPageCountAsync(Request(1), Token);
            var busy = await entered.Task.WaitAsync(Token);
            await pool.WarmupAsync(Token).WaitAsync(Token);
            Assert.AreEqual(2, pool.Starts);
            clock.Advance(TimeSpan.FromMinutes(1));
            Assert.HasCount(1, workers.Where(worker => worker.IsDisposed));
            Assert.IsFalse(busy.IsDisposed);
            release.TrySetResult();
            await active.WaitAsync(Token);
            clock.Advance(TimeSpan.Zero);
            Assert.IsTrue(busy.IsDisposed);
            Assert.AreEqual(2, pool.Starts);
            Assert.AreEqual(3, await pool.GetPageCountAsync(Request(), Token));
            Assert.AreEqual(3, pool.Starts);
        }

        [TestMethod]
        public async Task CancellingWarmupOnlyCancelsItsOwnStart()
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var pool = new TestPool(new ProcessorOptions { WorkerCount = 2 }, new Clock(), async (start, token) =>
            {
                if (start == 1)
                {
                    entered.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                return new FakeWorker();
            });

            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
            var warming = pool.WarmupAsync(cancellation.Token);
            await entered.Task.WaitAsync(Token);
            Assert.AreEqual(3, await pool.GetPageCountAsync(Request(), Token));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => warming);
            await pool.WarmupAsync(Token);
            Assert.AreEqual(3, pool.Starts);
            Assert.HasCount(2, pool.WorkerProcessIds);
        }

        private sealed class MeterFactory : IMeterFactory
        {
            private Meter? _meter;
            public Meter Create(MeterOptions options) => _meter ??= new Meter(options);
            public void Dispose() => _meter?.Dispose();
        }

        [TestMethod]
        [DataRow(ProcessorTransferMode.Ipc, "ipc")]
        [DataRow(ProcessorTransferMode.MemoryMappedFile, "memory_mapped_file")]
        public async Task MetricsReportRawAndEncodedOutputSizesWithOperationAndTransferMode(ProcessorTransferMode mode, string modeTag)
        {
            var outputs = new ConcurrentQueue<(string Name, long Value, string? Operation, string? Mode)>();
            using var factory = new MeterFactory();
            using var listener = new MeterListener();
            var meter = factory.Create(new MeterOptions("PDFtoImage.Parallel"));

            listener.InstrumentPublished = (instrument, current) =>
            {
                if (instrument.Meter == meter && instrument.Name.StartsWith("pdftoimage.parallel.output.", StringComparison.Ordinal))
                    current.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            {
                string? operation = null;
                string? transferMode = null;

                foreach (var tag in tags)
                {
                    if (tag.Key == "pdftoimage.operation")
                        operation = tag.Value as string;
                    if (tag.Key == "pdftoimage.transfer_mode")
                        transferMode = tag.Value as string;
                }
                outputs.Enqueue((instrument.Name, value, operation, transferMode));
            });
            listener.Start();

            var path = Path.Combine(AppContext.BaseDirectory, "..", "Assets", "SocialPreview.pdf");
            var options = new RenderOptions(Width: 128, Height: 64);
            await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1, TransferMode = mode }, factory);
            using var bitmap = await processor.ToImageAsync(File.OpenRead(path), options: options, cancellationToken: Token);
            using var output = new MemoryStream();

            await processor.EncodeAsync(File.OpenRead(path), output, ImageEncodingFormat.Png, options: options, cancellationToken: Token);
            Assert.HasCount(4, outputs);
            Assert.Contains(value => value == ("pdftoimage.parallel.output.pixels", 128L * 64, "render", modeTag), outputs);
            Assert.Contains(value => value == ("pdftoimage.parallel.output.bytes", (long)bitmap.ByteCount, "render", modeTag), outputs);
            Assert.Contains(value => value == ("pdftoimage.parallel.output.pixels", 128L * 64, "encode", modeTag), outputs);
            Assert.Contains(value => value == ("pdftoimage.parallel.output.bytes", output.Length, "encode", modeTag), outputs);
        }

        [TestMethod]
        public async Task FailingMetricListenerCannotInterruptJobsOrWorkerCleanup()
        {
            using var factory = new MeterFactory();
            using var listener = new MeterListener();
            var meter = factory.Create(new MeterOptions("PDFtoImage.Parallel"));
            var events = new ConcurrentQueue<string>();

            listener.InstrumentPublished = (instrument, current) =>
            {
                if (instrument.Meter == meter)
                    current.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, _, _, _) =>
            {
                events.Enqueue(instrument.Name);
                throw new InvalidOperationException("The listener failed.");
            });
            listener.Start();

            var worker = new FakeWorker();
            await using var pool = new TestPool(new ProcessorOptions(), new Clock(),
                (_, _) => Task.FromResult<WorkerConnection>(worker), ParallelTelemetry.For(factory));

            Assert.AreEqual(3, await pool.GetPageCountAsync(Request(), Token));
            Assert.AreEqual(3, await pool.GetPageCountAsync(Request(2), Token));
            await pool.DisposeAsync();

            Assert.IsTrue(worker.IsDisposed);
            Assert.AreEqual(1, pool.Starts);
            Assert.Contains("pdftoimage.parallel.workers.starts", events);
            Assert.Contains("pdftoimage.parallel.jobs.completed", events);
            Assert.Contains("pdftoimage.parallel.workers.stops", events);
        }

        [TestMethod]
        public async Task MetricsAndTracesReportWorkAndTimeoutWithoutInputData()
        {
            var clock = new Clock();
            using var meterFactory = new MeterFactory();
            var recorded = new ConcurrentQueue<(string Name, long Value, string? Outcome)>();
            var durations = new ConcurrentQueue<(string Name, double Seconds, string? Outcome)>();
            using var meterListener = new MeterListener();
            meterListener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == "PDFtoImage.Parallel")
                    listener.EnableMeasurementEvents(instrument);
            };
            meterListener.SetMeasurementEventCallback<int>((instrument, value, _, _) => recorded.Enqueue((instrument.Name, value, null)));
            meterListener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
            {
                foreach (var tag in tags)
                    if (tag.Key == "pdftoimage.outcome")
                        durations.Enqueue((instrument.Name, value, tag.Value as string));
            });
            meterListener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            {
                string? outcome = null;
                foreach (var tag in tags)
                    if (tag.Key is "pdftoimage.outcome" or "pdftoimage.reason")
                        outcome = tag.Value as string;
                recorded.Enqueue((instrument.Name, value, outcome));
            });
            meterListener.Start();

            var traces = new ConcurrentQueue<Activity>();
            using var activityListener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "PDFtoImage.Parallel",
                Sample = (ref _) => ActivitySamplingResult.AllData,
                ActivityStopped = traces.Enqueue
            };
            ActivitySource.AddActivityListener(activityListener);

            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = new FakeWorker(async (_, token) =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(token);
            });
            var terminated = new SlowReadWorker(Stream.Null);
            typeof(WorkerConnection).GetField("_exitTask", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(terminated, Task.CompletedTask);
            await using var pool = new TestPool(new ProcessorOptions { QueueTimeout = TimeSpan.FromSeconds(1) }, clock,
                (start, _) => start switch
                {
                    1 => Task.FromException<WorkerConnection>(ParallelConversionException.FromError(
                        ParallelConversionError.WorkerStartupFailed, "Startup failed.")),
                    2 => Task.FromResult<WorkerConnection>(terminated),
                    _ => Task.FromResult<WorkerConnection>(worker)
                }, ParallelTelemetry.For(meterFactory));

            var startFailure = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() => pool.GetPageCountAsync(Request(), Token));
            Assert.AreEqual(ParallelConversionError.WorkerStartupFailed, startFailure.Error);
            var crash = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() => pool.GetPageCountAsync(Request(), Token));
            Assert.AreEqual(ParallelConversionError.WorkerCrashed, crash.Error);
            Assert.IsTrue(terminated.IsDisposed);

            var active = pool.GetPageCountAsync(new PdfRequest([7], "private-password"), Token);
            await started.Task.WaitAsync(Token);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
            var cancelled = pool.GetPageCountAsync(Request(1), cancel.Token);
            await cancel.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);

            var queued = pool.GetPageCountAsync(Request(2), Token);
            meterListener.RecordObservableInstruments();
            Assert.Contains(("pdftoimage.parallel.workers.busy", 1L, null), recorded);
            Assert.Contains(("pdftoimage.parallel.jobs.queued", 1L, null), recorded);

            clock.Advance(TimeSpan.FromSeconds(1));
            await Assert.ThrowsExactlyAsync<ParallelConversionException>(() => queued.WaitAsync(Token));
            release.TrySetResult();
            await active.WaitAsync(Token);
            await pool.DisposeAsync();
            meterListener.RecordObservableInstruments();

            Assert.Contains(("pdftoimage.parallel.workers.idle", 0L, null), recorded);
            Assert.Contains(value => value == ("pdftoimage.parallel.queue.duration", 1d, "timeout"), durations);
            Assert.Contains(value => value == ("pdftoimage.parallel.startup.duration", 0d, "failed"), durations);
            Assert.Contains(value => value == ("pdftoimage.parallel.operation.duration", 1d, "success"), durations);
            Assert.Contains(measurement => measurement == ("pdftoimage.parallel.jobs.completed", 1L, "success"), recorded);
            Assert.Contains(measurement => measurement == ("pdftoimage.parallel.jobs.completed", 1L, "timeout"), recorded);
            Assert.Contains(measurement => measurement == ("pdftoimage.parallel.jobs.completed", 1L, "cancelled"), recorded);
            Assert.Contains(measurement => measurement == ("pdftoimage.parallel.workers.starts", 1L, "failed"), recorded);
            Assert.Contains(measurement => measurement == ("pdftoimage.parallel.workers.stops", 1L, "crashed"), recorded);
            Assert.Contains(measurement => measurement == ("pdftoimage.parallel.workers.stops", 1L, "shutdown"), recorded);
            Assert.Contains(activity => activity.Status == ActivityStatusCode.Error &&
                Equals(activity.GetTagItem("pdftoimage.error"), nameof(ParallelConversionError.WorkerCrashed)), traces);
            Assert.Contains(activity => activity.Status == ActivityStatusCode.Error &&
                Equals(activity.GetTagItem("pdftoimage.error"), nameof(ParallelConversionError.WorkerStartupFailed)), traces);
            Assert.Contains(activity => activity.Status == ActivityStatusCode.Error &&
                Equals(activity.GetTagItem("pdftoimage.error"), nameof(ParallelConversionError.Timeout)), traces);
            Assert.Contains(activity => Equals(activity.GetTagItem("pdftoimage.outcome"), "cancelled"), traces);
            Assert.DoesNotContain(tag => Equals(tag.Value, "private-password"), traces.SelectMany(activity => activity.TagObjects));
        }
    }
}
#endif