using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using System.Threading;

namespace PDFtoImage.Parallel.Internals
{
    internal sealed class ParallelTelemetry
    {
        private const string Name = "PDFtoImage.Parallel";
        private const string Prefix = "pdftoimage.parallel.";
        private static readonly ActivitySource Activities = new(Name);
        private static readonly ParallelTelemetry Shared = new(new Meter(Name));
        private static readonly ConditionalWeakTable<Meter, Lazy<ParallelTelemetry>> FactoryMeters = new();

        private readonly Counter<long> _starts;
        private readonly Counter<long> _stops;
        private readonly Counter<long> _results;
        private readonly Counter<long> _outputPixels;
        private readonly Counter<long> _outputBytes;
        private readonly Histogram<double> _queueDuration;
        private readonly Histogram<double> _startupDuration;
        private readonly Histogram<double> _operationDuration;
        private int _idle;
        private int _busy;
        private int _queued;

        private ParallelTelemetry(Meter meter)
        {
            meter.CreateObservableGauge(Prefix + "workers.idle", () => Volatile.Read(ref _idle), "{worker}");
            meter.CreateObservableGauge(Prefix + "workers.busy", () => Volatile.Read(ref _busy), "{worker}");
            meter.CreateObservableGauge(Prefix + "jobs.queued", () => Volatile.Read(ref _queued), "{job}");
            _starts = meter.CreateCounter<long>(Prefix + "workers.starts", "{worker}");
            _stops = meter.CreateCounter<long>(Prefix + "workers.stops", "{worker}");
            _results = meter.CreateCounter<long>(Prefix + "jobs.completed", "{job}");
            _outputPixels = meter.CreateCounter<long>(Prefix + "output.pixels", "{pixel}");
            _outputBytes = meter.CreateCounter<long>(Prefix + "output.bytes", "By");
            _queueDuration = meter.CreateHistogram<double>(Prefix + "queue.duration", "s");
            _startupDuration = meter.CreateHistogram<double>(Prefix + "startup.duration", "s");
            _operationDuration = meter.CreateHistogram<double>(Prefix + "operation.duration", "s");
        }

        internal static ParallelTelemetry For(IMeterFactory? factory) => factory == null
            ? Shared : FactoryMeters.GetValue(factory.Create(new MeterOptions(Name)), static meter => new Lazy<ParallelTelemetry>(() => new ParallelTelemetry(meter))).Value;

        internal void ChangeCounts(int idle, int busy, int queued)
        {
            Interlocked.Add(ref _idle, idle);
            Interlocked.Add(ref _busy, busy);
            Interlocked.Add(ref _queued, queued);
        }

        internal static Activity? StartActivity(string operation, ProcessorTransferMode mode)
        {
            // Diagnostic listeners run application code. A failing listener must not affect a worker lease.
            try
            {
                var activity = Activities.StartActivity("pdftoimage.parallel." + operation);

                activity?.SetTag("pdftoimage.transfer_mode", Mode(mode));

                return activity;
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static void FinishActivity(Activity? activity, string outcome, ParallelConversionError? error)
        {
            if (activity == null)
                return;
            try
            {
                activity.SetTag("pdftoimage.outcome", outcome);
                if (error is { } category)
                    activity.SetTag("pdftoimage.error", category.ToString());
                if (outcome is "failed" or "timeout")
                    activity.SetStatus(ActivityStatusCode.Error);
                activity.Stop();
            }
            catch (Exception)
            {
                /* A diagnostic listener failed. */
            }
        }

        internal void WorkerStarted(TimeSpan elapsed, string outcome)
        {
            var tag = new KeyValuePair<string, object?>("pdftoimage.outcome", outcome);

            try
            {
                _starts.Add(1, tag);
                _startupDuration.Record(elapsed.TotalSeconds, tag);
            }
            catch (Exception)
            {
                /* A diagnostic listener failed. */
            }
        }

        internal void WorkerStopped(string reason)
        {
            try
            {
                _stops.Add(1, new KeyValuePair<string, object?>("pdftoimage.reason", reason));
            }
            catch (Exception)
            {
                /* A diagnostic listener failed. */
            }
        }

        internal void QueueFinished(TimeSpan elapsed, string outcome)
        {
            try
            {
                _queueDuration.Record(elapsed.TotalSeconds, new KeyValuePair<string, object?>("pdftoimage.outcome", outcome));
            }
            catch (Exception)
            {
                /* A diagnostic listener failed. */
            }
        }

        internal void JobFinished(string operation, ProcessorTransferMode mode, string outcome, ParallelConversionError? error,
            TimeSpan? elapsed, long pixels, long bytes)
        {
            var tags = new TagList
            {
                { "pdftoimage.operation", operation },
                { "pdftoimage.transfer_mode", Mode(mode) },
                { "pdftoimage.outcome", outcome }
            };

            if (error is { } category)
                tags.Add("pdftoimage.error", category.ToString());
            try
            {
                _results.Add(1, tags);
                if (elapsed is { } duration)
                    _operationDuration.Record(duration.TotalSeconds, tags);
                if (pixels > 0)
                    _outputPixels.Add(pixels, tags);
                if (bytes > 0)
                    _outputBytes.Add(bytes, tags);
            }
            catch (Exception)
            {
                /* A diagnostic listener failed. */
            }
        }

        private static string Mode(ProcessorTransferMode mode) => mode == ProcessorTransferMode.Ipc ? "ipc" : "memory_mapped_file";
    }
}