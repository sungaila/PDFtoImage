using Microsoft.Win32.SafeHandles;
using SkiaSharp;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage.Parallel.Internals
{
    internal class WorkerConnection : IDisposable
    {
        protected Stream _stream;
        protected SafeProcessHandle? _process;
        protected int _disposed;

        private readonly Lock _disposeGate = new();
        private SafeFileHandle? _lifetime;
        private Task? _exitTask;
        private bool _synchronized = true;

        private int _pageCount;
        private int _documentLoadCount;

        protected WorkerConnection(Stream stream)
        {
            _stream = stream;
        }

        internal int ProcessId => _process?.ProcessId ?? 0;

        internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        internal bool HasExited
        {
            get
            {
                if (_exitTask?.IsCompletedSuccessfully == true)
                    return true;

                try
                {
                    // The process may already be gone before its asynchronous exit notification arrives.
                    return _process?.TryWaitForExit(TimeSpan.Zero, out _) == true;
                }
                catch (ObjectDisposedException)
                {
                    return false;
                }
            }
        }

        internal bool IsReusable => _synchronized && !IsDisposed;

        internal PdfRequest.DocumentState? LoadedDocument { get; private set; }

        internal Guid? DocumentId => LoadedDocument?.Id;

        internal int DocumentLoadCount => _documentLoadCount;

        internal delegate SafeProcessHandle StartProcess(string pipeName, out SafeFileHandle? lifetime);

        internal static Task<WorkerConnection> StartAsync(CancellationToken cancellationToken) =>
            StartAsync(ProcessorOptions.DefaultWorkerStartupTimeout, TimeProvider.System, WorkerProcessLauncher.Start, cancellationToken);

        internal static async Task<WorkerConnection> StartAsync(TimeSpan? timeout, TimeProvider timeProvider,
            StartProcess startProcess, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            WorkerConnection? worker = null;
            using var deadline = timeout is TimeSpan duration ? new CancellationTokenSource(duration, timeProvider) : null;
            using var cancellation = deadline != null
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token)
                : null;
            var token = cancellation?.Token ?? cancellationToken;

            try
            {
                token.ThrowIfCancellationRequested();

                var pipeName = Guid.NewGuid().ToString("N");
                var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                worker = new WorkerConnection(pipe);

                token.ThrowIfCancellationRequested();

                var process = startProcess(pipeName, out worker._lifetime);

                worker._process = process;

                var exitTask = process.WaitForExitAsync(CancellationToken.None);

                worker._exitTask = exitTask;

                var connection = pipe.WaitForConnectionAsync(token);

                if (await Task.WhenAny(connection, exitTask).ConfigureAwait(false) == exitTask)
                {
                    token.ThrowIfCancellationRequested();
                    await exitTask.ConfigureAwait(false);

                    throw new EndOfStreamException("The PDF conversion worker exited before connecting.");
                }

                await connection.ConfigureAwait(false);
                await ReadHelloAsync(pipe, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();

                return worker;
            }
            catch (Exception exception)
            {
                Exception error = exception;

                if (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested && deadline?.IsCancellationRequested == true)
                    error = ParallelConversionException.FromTimeout(ParallelTimeoutPhase.WorkerStartup, exception);
                else if (exception is not OperationCanceledException)
                    error = ParallelConversionException.FromError(ParallelConversionError.WorkerStartupFailed,
                        "The PDF conversion worker did not complete startup.", exception);

                List<Exception>? cleanup = null;

                TryDispose(worker, ref cleanup);
                ThrowIfFailed(error, cleanup);
                throw;
            }
        }

        internal virtual async Task<T> ExecuteAsync<T>(PdfRequest request,
            Func<int, CancellationToken, Task<T>> execute, CancellationToken cancellationToken)
        {
            var pageCount = await LoadDocumentAsync(request, cancellationToken).ConfigureAwait(false);

            return await execute(pageCount, cancellationToken).ConfigureAwait(false);
        }

        internal async Task UnloadDocumentAsync(Guid requestId, CancellationToken cancellationToken)
        {
            if (DocumentId != requestId)
                return;

            var request = WorkerProtocol.CreateMessage(writer =>
            {
                writer.Write((byte)WorkerCommand.UnloadDocument);
                writer.Write(requestId.ToByteArray());
            });

            await ExchangeAsync(request, async token =>
            {
                using var reader = WorkerProtocol.CreateReader(await ReadResponseAsync(WorkerProtocol.MaximumControlMessageLength, token).ConfigureAwait(false));

                WorkerProtocol.ThrowIfError(reader);
                CheckEnd(reader);

                return true;
            }, cancellationToken).ConfigureAwait(false);

            LoadedDocument = null;
            _pageCount = 0;
        }

        private async Task<int> LoadDocumentAsync(PdfRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (LoadedDocument == request.Document)
                return _pageCount;

            var bytes = request.Bytes;
            var header = request.FilePath is string path
                ? WorkerProtocol.CreateMessage(writer =>
                {
                    writer.Write((byte)WorkerCommand.LoadDocumentFile);
                    WorkerProtocol.WriteNullableString(writer, request.Password);
                    writer.Write(request.Id.ToByteArray());
                    request.Limits.Write(writer);
                    writer.Write(path);
                })
                : WorkerProtocol.CreateLoadDocumentHeader(request.Password, bytes.Length, request.Id, request.Limits);

            _pageCount = await ExchangeAsync(header, async token =>
            {
                // Only a sent load command replaces the previous document.
                LoadedDocument = null;

                using var reader = WorkerProtocol.CreateReader(await ReadResponseAsync(WorkerProtocol.MaximumControlMessageLength, token).ConfigureAwait(false));

                WorkerProtocol.ThrowIfError(reader);

                var count = reader.ReadInt32();

                CheckEnd(reader);

                if (count < 0)
                    throw new InvalidDataException("The worker returned an invalid page count.");

                request.Limits.CheckPageCount(count);

                return count;
            }, cancellationToken, bytes).ConfigureAwait(false);

            LoadedDocument = request.Document;
            _documentLoadCount++;
            request.MarkLoaded();

            return _pageCount;
        }

        internal Task<SizeF> GetPageSizeAsync(int page, CancellationToken cancellationToken) =>
            ExchangeAsync(WorkerProtocol.CreateMessage(writer =>
            {
                writer.Write((byte)WorkerCommand.GetPageSize);
                writer.Write(page);
            }), async token =>
            {
                using var reader = WorkerProtocol.CreateReader(await ReadResponseAsync(WorkerProtocol.MaximumControlMessageLength, token).ConfigureAwait(false));

                WorkerProtocol.ThrowIfError(reader);

                var size = new SizeF(reader.ReadSingle(), reader.ReadSingle());

                CheckEnd(reader);

                return size;
            }, cancellationToken);

        internal Task<IReadOnlyList<SizeF>> GetPageSizesAsync(int pageCount, CancellationToken cancellationToken) =>
            ExchangeAsync([(byte)WorkerCommand.GetPageSizes], async token =>
            {
                var responseLength = 1L + sizeof(int) + (long)pageCount * 2 * sizeof(float);
                var maxLength = (int)Math.Clamp(responseLength, WorkerProtocol.MaximumControlMessageLength, WorkerProtocol.MaximumMessageLength);
                using var reader = WorkerProtocol.CreateReader(await ReadResponseAsync(maxLength, token).ConfigureAwait(false));

                WorkerProtocol.ThrowIfError(reader);

                var count = reader.ReadInt32();

                if (count != pageCount || reader.BaseStream.Length - reader.BaseStream.Position != (long)count * 2 * sizeof(float))
                    throw new InvalidDataException("The worker returned an invalid list of page sizes.");

                var result = new SizeF[count];

                for (var index = 0; index < count; index++)
                    result[index] = new SizeF(reader.ReadSingle(), reader.ReadSingle());

                return (IReadOnlyList<SizeF>)Array.AsReadOnly(result);
            }, cancellationToken);

        internal async Task<SKBitmap> RenderPageAsync(int page, RenderOptions options, ProcessorTransferMode transferMode,
            string tempDirectory, CancellationToken cancellationToken, ConversionLimits limits = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            TemporaryImageFile? file = null;
            SKBitmap? bitmap = null;
            Exception? error = null;
            List<Exception>? cleanup = null;

            try
            {
                if (transferMode == ProcessorTransferMode.MemoryMappedFile)
                    file = TemporaryImageFile.Create(tempDirectory, ".bitmap.raw");

                var request = ImageRequest(WorkerCommand.RenderPage, page, options, file?.Path);

                if (file == null)
                {
                    bitmap = await ExchangeAsync(request, token => WorkerProtocol.ReadIpcBitmapAsync(_stream, limits, token),
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    var (response, offset) = await ExchangeAsync(request, async token =>
                    {
                        var payload = await ReadResponseAsync(WorkerProtocol.MaximumControlMessageLength, token).ConfigureAwait(false);
                        using var reader = WorkerProtocol.CreateReader(payload);

                        WorkerProtocol.ThrowIfError(reader);

                        return (payload, (int)reader.BaseStream.Position);
                    }, cancellationToken).ConfigureAwait(false);

                    try
                    {
                        bitmap = WorkerProtocol.ReadMappedBitmap(response, offset, file.Stream, limits);
                    }
                    catch (InvalidDataException exception)
                    {
                        _synchronized = false;
                        throw CommunicationFailure(exception);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        throw ParallelConversionException.FromError(ParallelConversionError.TemporaryStorageFailed, "Could not read the mapped bitmap file.", exception);
                    }
                }
            }
            catch (Exception exception)
            {
                error = exception;
                if (file != null && !IsReusable)
                    TryDispose(this, ref cleanup);
            }

            TryDispose(file, ref cleanup);
            if (error != null || cleanup != null)
                TryDispose(bitmap, ref cleanup);
            ThrowIfFailed(error, cleanup);

            return bitmap!;
        }

        internal async Task<EncodedPage> EncodePageAsync(int page, RenderOptions options, ImageEncodingFormat format, int quality,
            ProcessorTransferMode transferMode, string tempDirectory, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            TemporaryImageFile? file = null;
            byte[]? rentedBuffer = null;

            try
            {
                if (transferMode == ProcessorTransferMode.MemoryMappedFile)
                    file = TemporaryImageFile.Create(tempDirectory, ".image");

                var request = ImageRequest(WorkerCommand.EncodePage, page, options, file?.Path, format, quality);

                var (bytes, length, pixels, buffer) = await ExchangeAsync(request,
                    token => WorkerProtocol.ReadEncodedImageAsync(_stream, file == null, token), cancellationToken).ConfigureAwait(false);
                rentedBuffer = buffer;

                if (file != null)
                {
                    long fileLength;

                    try
                    {
                        fileLength = file.Stream.Length;
                    }
                    catch (IOException exception)
                    {
                        throw ParallelConversionException.FromError(ParallelConversionError.TemporaryStorageFailed, "Could not read the encoded image file.", exception);
                    }

                    if (fileLength != length)
                    {
                        _synchronized = false;
                        throw CommunicationFailure(new InvalidDataException("The temporary image file does not match the worker response."));
                    }
                }

                var result = new EncodedPage(bytes, file, length, pixels, rentedBuffer);
                rentedBuffer = null;

                file = null; // The caller owns the verified result and its file.
                return result;
            }
            catch (Exception error)
            {
                List<Exception>? cleanup = null;

                if (file != null)
                {
                    if (!IsReusable)
                        TryDispose(this, ref cleanup);
                    TryDispose(file, ref cleanup);
                }
                ThrowIfFailed(error, cleanup);
                throw;
            }
            finally
            {
                if (rentedBuffer != null)
                    ArrayPool<byte>.Shared.Return(rentedBuffer, clearArray: true);
            }
        }

        private static byte[] ImageRequest(WorkerCommand command, int page, RenderOptions options, string? path,
            ImageEncodingFormat format = default, int quality = 0) => WorkerProtocol.CreateMessage(writer =>
        {
            writer.Write((byte)command);
            writer.Write(page);
            WorkerProtocol.WriteNullableString(writer, path);

            if (command == WorkerCommand.EncodePage)
            {
                writer.Write((int)format);
                writer.Write(quality);
            }

            WorkerProtocol.WriteRenderOptions(writer, options);
        });

        private async Task<T> ExchangeAsync<T>(byte[] request, Func<CancellationToken, Task<T>> read,
            CancellationToken cancellationToken, ReadOnlyMemory<byte> suffix = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _synchronized = false;

            try
            {
                await WorkerProtocol.WriteMessageAsync(_stream, request, suffix, cancellationToken).ConfigureAwait(false);

                var result = await read(cancellationToken).ConfigureAwait(false);

                _synchronized = true;

                return result;
            }
            catch (ParallelConversionException error) when (error.IsRemoteError)
            {
                _synchronized = true;
                throw;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or FormatException or ObjectDisposedException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw CommunicationFailure(error);
            }
        }

        private ParallelConversionException CommunicationFailure(Exception cause)
        {
            var error = HasExited
                ? ParallelConversionError.WorkerCrashed : ParallelConversionError.CommunicationFailed;

            return new ParallelConversionException("WorkerProcessTerminated",
                "The PDF conversion worker connection failed.", null, cause, error);
        }

        private async Task<byte[]> ReadResponseAsync(int maximumLength, CancellationToken token) =>
            await WorkerProtocol.ReadMessageAsync(_stream, maximumLength, token).ConfigureAwait(false)
                ?? throw new EndOfStreamException("The PDF conversion worker closed its IPC connection unexpectedly.");

        private static void CheckEnd(BinaryReader reader)
        {
            if (reader.BaseStream.Position != reader.BaseStream.Length)
                throw new InvalidDataException("The worker response contains unexpected trailing data.");
        }

        private static void TryDispose(IDisposable? resource, ref List<Exception>? errors)
        {
            try
            {
                resource?.Dispose();
            }
            catch (Exception exception)
            {
                (errors ??= []).Add(exception);
            }
        }

        private static void ThrowIfFailed(Exception? error, List<Exception>? cleanup)
        {
            if (cleanup != null)
            {
                if (error != null)
                    cleanup.Insert(0, error);

                if (cleanup.Count == 1)
                    ExceptionDispatchInfo.Throw(cleanup[0]);

                throw new AggregateException("PDF worker cleanup failed.", cleanup);
            }

            if (error != null)
                ExceptionDispatchInfo.Throw(error);
        }

        public virtual void Dispose()
        {
            lock (_disposeGate)
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                    return;

                // Concurrent request cancellation and pool shutdown both wait for handle release.
                try
                {
                    _stream.Dispose();
                }
                finally
                {
                    try
                    {
                        Interlocked.Exchange(ref _lifetime, null)?.Dispose();
                    }
                    finally
                    {
                        var process = Interlocked.Exchange(ref _process, null);

                        if (process != null)
                        {
                            try
                            {
                                process.Kill();
                                process.WaitForExit();
                            }
                            finally
                            {
                                process.Dispose();
                            }
                        }
                    }
                }
            }
        }

        internal virtual async Task RetireAsync(CancellationToken shutdownToken)
        {
            lock (_disposeGate)
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                    return;
            }

            var process = _process;
            List<Exception>? cleanup = null;

            try
            {
                // EOF lets the worker unload its PDF and exit. On macOS, keep the
                // lifetime pipe open during the grace period so its watchdog does not kill it.
                TryDispose(_stream, ref cleanup);

                if (process != null)
                {
                    var exit = _exitTask ??= process.WaitForExitAsync(CancellationToken.None);

                    try
                    {
                        await exit.WaitAsync(TimeSpan.FromSeconds(5), shutdownToken).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (exception is TimeoutException ||
                        (exception is OperationCanceledException && shutdownToken.IsCancellationRequested))
                    {
                        TryDispose(Interlocked.Exchange(ref _lifetime, null), ref cleanup);

                        try
                        {
                            process.Kill();
                        }
                        catch (Exception failure)
                        {
                            (cleanup ??= []).Add(failure);
                        }

                        // Keep ownership even when Kill fails. Shutdown cancellation only skips the grace period.
                        await exit.ConfigureAwait(false);
                    }
                }
            }
            catch (Exception failure)
            {
                (cleanup ??= []).Add(failure);
            }
            finally
            {
                TryDispose(Interlocked.Exchange(ref _lifetime, null), ref cleanup);
                TryDispose(Interlocked.Exchange(ref _process, null), ref cleanup);
            }

            ThrowIfFailed(null, cleanup);
        }

        internal static async Task ReadHelloAsync(Stream stream, CancellationToken cancellationToken)
        {
            var helloMessage = await WorkerProtocol.ReadMessageAsync(stream, 1 + sizeof(int), cancellationToken).ConfigureAwait(false)
                ?? throw new EndOfStreamException("The PDF conversion worker exited during startup.");
            using var helloReader = WorkerProtocol.CreateReader(helloMessage);

            if ((WorkerResponse)helloReader.ReadByte() != WorkerResponse.Hello || helloReader.ReadInt32() != WorkerProtocol.Version)
                throw new InvalidDataException("The PDF conversion worker uses an incompatible protocol version.");
            CheckEnd(helloReader);
        }
    }
}
