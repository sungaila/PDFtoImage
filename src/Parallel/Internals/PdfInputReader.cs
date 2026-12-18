using System;
using System.Buffers;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage.Parallel.Internals
{
    internal static class PdfInputReader
    {
        private const int BufferSize = 81920;

        internal static FileStream? TryOpenSourceFile(FileStream source)
        {
            if (!source.CanRead || !source.CanSeek)
                return null;

            FileStream? readable = null;

            try
            {
                readable = new FileStream(source.Name, FileMode.Open, FileAccess.Read,
                    FileShare.Read, BufferSize, FileOptions.RandomAccess);

                if (readable.Length == source.Length)
                    return readable;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ObjectDisposedException)
            {
                // Reopening is optional. Fall back to copying from the caller's stream.
            }

            readable?.Dispose();

            return null;
        }

        private static async ValueTask<int> ReadChunkAsync(Stream input, Memory<byte> buffer, CancellationToken cancellationToken)
        {
            // A custom stream can complete a short read even after cancellation.
            cancellationToken.ThrowIfCancellationRequested();

            var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            return read;
        }

        internal static async Task<byte[]> ReadAsync(Stream stream, int maximumLength, CancellationToken cancellationToken, long? configuredLimit = null)
        {
            ArgumentNullException.ThrowIfNull(stream);
            ArgumentOutOfRangeException.ThrowIfNegative(maximumLength);
            cancellationToken.ThrowIfCancellationRequested();

            var effectiveLimit = (int)Math.Min(maximumLength, configuredLimit ?? long.MaxValue);

            // PDFium reads FileStreams by absolute offsets, independently of their current position.
            if (stream is FileStream && stream.CanSeek)
                stream.Position = 0;

            if (stream.CanSeek && stream.CanRead)
            {
                var remaining = stream.Length - stream.Position;

                if (remaining >= 0)
                {
                    if (remaining > effectiveLimit)
                        throw CreateTooLargeException(effectiveLimit, configuredLimit);

                    var bytes = new byte[(int)remaining];

                    for (var offset = 0; offset < bytes.Length;)
                    {
                        var read = await ReadChunkAsync(stream, bytes.AsMemory(offset), cancellationToken).ConfigureAwait(false);

                        if (read == 0)
                            throw new EndOfStreamException();

                        offset += read;
                    }

                    return bytes;
                }
            }

            using var output = new MemoryStream();
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);

            try
            {
                while (output.Length < effectiveLimit)
                {
                    var count = (int)Math.Min(buffer.Length, effectiveLimit - output.Length);
                    var read = await ReadChunkAsync(stream, buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);

                    if (read == 0)
                        return output.ToArray();

                    output.Write(buffer, 0, read);
                }

                // The payload may be exactly at the limit. Probe one more byte so an
                // oversized unknown-length stream is rejected instead of silently truncated.
                if (await ReadChunkAsync(stream, buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) != 0)
                    throw CreateTooLargeException(effectiveLimit, configuredLimit);

                return output.ToArray();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }

        internal static async Task<(string Path, FileStream Lifetime)> WriteTempFileAsync(Stream stream, string tempDirectory,
            CancellationToken cancellationToken, long? maximumLength = null)
        {
            ArgumentNullException.ThrowIfNull(stream);
            cancellationToken.ThrowIfCancellationRequested();

            if (stream is FileStream && stream.CanSeek)
                stream.Position = 0;

            if (maximumLength is long maximum && stream.CanSeek && stream.CanRead && stream.Length - stream.Position > maximum)
                throw ConversionLimits.Exceeded("PDF bytes", maximum);

            var path = Path.Combine(tempDirectory, "PDFtoImage.Parallel." + Guid.NewGuid().ToString("N") + ".pdf");
            var created = false;

            try
            {
                var createOptions = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = BufferSize,
                    Options = FileOptions.Asynchronous | FileOptions.SequentialScan
                };

                if (!OperatingSystem.IsWindows())
                    createOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

                var output = OpenTemporaryPdf(path, createOptions);

                created = true;
                await WriteTemporaryPdfAsync(stream, output, path, maximumLength, cancellationToken).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();

                var lifetime = OpenTemporaryPdf(path, new FileStreamOptions
                {
                    Access = FileAccess.Read,
                    Share = FileShare.Read | FileShare.Delete,
                    Mode = FileMode.Open,
                    BufferSize = BufferSize,
                    Options = OperatingSystem.IsWindows() ? FileOptions.DeleteOnClose : FileOptions.None
                });

                return (path, lifetime);
            }
            catch (Exception error) when (created)
            {
                // Preserve the copy/open failure if deleting the partial file also fails.
                try
                {
                    File.Delete(path);
                }
                catch (Exception cleanupError)
                {
                    throw new AggregateException("Temporary PDF cleanup failed.", error, cleanupError);
                }
                throw;
            }
        }

        private static FileStream OpenTemporaryPdf(string path, FileStreamOptions options)
        {
            try
            {
                return new FileStream(path, options);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw TemporaryStorageFailure(exception);
            }
        }

        private static async Task WriteTemporaryPdfAsync(Stream input, FileStream output, string path, long? limit,
            CancellationToken cancellationToken)
        {
            Exception? failure = null;

            try
            {
                if (OperatingSystem.IsWindows())
                {
                    try
                    {
                        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Temporary);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        throw TemporaryStorageFailure(exception);
                    }
                }

                await CopyPdfAsync(input, output, limit, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            try
            {
                await output.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                var cleanup = TemporaryStorageFailure(exception);

                if (failure != null)
                    throw new AggregateException("Temporary PDF write and cleanup failed.", failure, cleanup);

                throw cleanup;
            }

            if (failure != null)
                ExceptionDispatchInfo.Throw(failure);
        }

        private static async Task CopyPdfAsync(Stream input, FileStream output, long? limit, CancellationToken cancellationToken)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);

            try
            {
                var remaining = limit ?? long.MaxValue;

                while (remaining > 0)
                {
                    var count = (int)Math.Min(buffer.Length, remaining);
                    var read = await ReadChunkAsync(input, buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);

                    if (read == 0)
                        return;

                    try
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        throw TemporaryStorageFailure(exception);
                    }
                    remaining -= read;
                }

                if (await ReadChunkAsync(input, buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) != 0)
                    throw ConversionLimits.Exceeded("PDF bytes", limit ?? long.MaxValue);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }

        private static ParallelConversionException TemporaryStorageFailure(Exception exception) =>
            ParallelConversionException.FromError(ParallelConversionError.TemporaryStorageFailed, "Could not stage the temporary PDF.", exception);

        private static Exception CreateTooLargeException(int maximumLength, long? configuredLimit) =>
            maximumLength == configuredLimit
                ? ConversionLimits.Exceeded("PDF bytes", maximumLength)
                : new InvalidDataException($"The PDF exceeds the maximum transferable size of {maximumLength} bytes.");
    }
}