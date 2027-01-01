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

        // Do not retain exceptionally large documents in the shared pool.
        private const int MaximumPooledLength = 16 * 1024 * 1024;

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

        internal static async Task<PdfRequest> ReadAsync(Stream stream, int maximumLength, CancellationToken cancellationToken,
            string? password = null, ConversionLimits limits = default)
        {
            ArgumentNullException.ThrowIfNull(stream);
            ArgumentOutOfRangeException.ThrowIfNegative(maximumLength);
            cancellationToken.ThrowIfCancellationRequested();

            var limit = (int)Math.Min(maximumLength, limits.MaxPdfBytes ?? long.MaxValue);

            // PDFium reads FileStreams by absolute offsets, independently of their current position.
            if (stream is FileStream && stream.CanSeek)
                stream.Position = 0;

            var remaining = stream.CanSeek && stream.CanRead ? stream.Length - stream.Position : -1;
            if (remaining > limit)
                throw CreateTooLargeException(limit, limits.MaxPdfBytes);

            var knownLength = remaining >= 0;
            if (knownLength)
                limit = (int)remaining;

            // Keep one private snapshot through the last worker write. Unknown-length
            // inputs can grow without a final MemoryStream.ToArray copy.
            var buffer = Rent(knownLength ? limit : Math.Min(BufferSize, limit));
            var length = 0;
            try
            {
                while (length < limit)
                {
                    if (length == buffer.Length)
                    {
                        var larger = Rent((int)Math.Min(2L * length, limit));
                        buffer.AsSpan().CopyTo(larger);
                        Return(buffer);
                        buffer = larger;
                    }

                    var count = Math.Min(buffer.Length, limit) - length;
                    if (!knownLength)
                        count = Math.Min(count, BufferSize);

                    var read = await ReadChunkAsync(stream, buffer.AsMemory(length, count), cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        if (knownLength)
                            throw new EndOfStreamException();

                        break;
                    }

                    length += read;
                }

                // At the limit one additional byte distinguishes EOF from truncation.
                if (!knownLength && length == limit && await ReadChunkAsync(stream, new byte[1], cancellationToken).ConfigureAwait(false) != 0)
                    throw CreateTooLargeException(limit, limits.MaxPdfBytes);

                return new PdfRequest(buffer, length, password, limits);
            }
            catch
            {
                Return(buffer);
                throw;
            }
        }

        private static byte[] Rent(int length) => length <= MaximumPooledLength
            ? ArrayPool<byte>.Shared.Rent(length)
            : GC.AllocateUninitializedArray<byte>(length);

        internal static void Return(byte[] buffer)
        {
            if (buffer.Length <= MaximumPooledLength)
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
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