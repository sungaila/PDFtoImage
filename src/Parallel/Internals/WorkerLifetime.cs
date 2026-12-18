using Microsoft.Win32.SafeHandles;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage.Parallel.Internals
{
    internal static class WorkerLifetime
    {
        internal static void StartWatchdog(SafeFileHandle lifetime)
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var watchdog = new Thread(() =>
            {
                try
                {
                    using var stream = new FileStream(lifetime, FileAccess.Read, bufferSize: 1, isAsync: false);

                    ready.TrySetResult();

                    // The pipe carries no data. EOF, an error, or unexpected data all
                    // mean that the parent no longer owns this worker.
                    _ = stream.ReadByte();
                }
                catch (Exception exception) when (exception is IOException or ObjectDisposedException)
                {
                    // A broken or closed lifetime pipe also signals that the host is gone.
                }
                finally
                {
                    ready.TrySetResult();
                }

                try
                {
                    using var process = SafeProcessHandle.Open(Environment.ProcessId);

                    process.Kill();
                }
                catch
                {
                    Environment.FailFast("PDFtoImage worker lost its parent process.");
                }
            })
            {
                IsBackground = true,
                Name = "PDFtoImage parent watchdog"
            };

            watchdog.Start();
            ready.Task.GetAwaiter().GetResult();
        }
    }
}