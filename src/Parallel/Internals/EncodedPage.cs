using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage.Parallel.Internals
{
    internal sealed class EncodedPage(ReadOnlyMemory<byte> bytes, TemporaryImageFile? file, long length, long pixels, byte[]? rentedBuffer = null) : IDisposable
    {
        private byte[]? _rentedBuffer = rentedBuffer;
        private ReadOnlyMemory<byte> _bytes = bytes;
        private bool _disposed;
        internal long Length { get; } = length;

        internal long Pixels { get; } = pixels;

        internal async Task CopyToAsync(Stream destination, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();

            if (file == null)
            {
                await destination.WriteAsync(_bytes, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();

                return;
            }

            var buffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(Length, 64 * 1024));

            try
            {
                for (var remaining = Length; remaining > 0;)
                {
                    var chunk = buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length));

                    // Copy exactly the verified length. Keep destination exceptions intact.
                    try
                    {
                        await file.Stream.ReadExactlyAsync(chunk, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        throw ParallelConversionException.FromError(ParallelConversionError.TemporaryStorageFailed,
                            "Could not read the temporary image file.", exception);
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    await destination.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    remaining -= chunk.Length;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _bytes = default;
            var buffer = Interlocked.Exchange(ref _rentedBuffer, null);
            if (buffer != null)
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            file?.Dispose();
        }
    }

    internal sealed class TemporaryImageFile(string path, FileStream stream) : IDisposable
    {
        internal string Path { get; } = path;

        internal FileStream Stream { get; } = stream;

        internal static TemporaryImageFile Create(string directory, string suffix)
        {
            var path = System.IO.Path.Combine(directory, "PDFtoImage.Parallel." + Guid.NewGuid().ToString("N") + suffix);
            var created = false;

            try
            {
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };

                if (!OperatingSystem.IsWindows())
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (new FileStream(path, options))
                    created = true;

                var lifetime = FileOptions.Asynchronous | FileOptions.SequentialScan;

                if (OperatingSystem.IsWindows())
                {
                    File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Temporary);
                    lifetime |= FileOptions.DeleteOnClose;
                }

                return new TemporaryImageFile(path, new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 4096, lifetime));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                var error = ParallelConversionException.FromError(ParallelConversionError.TemporaryStorageFailed, "Could not open a temporary image file.", exception);

                if (created)
                {
                    try
                    {
                        File.Delete(path);
                    }
                    catch (Exception cleanup)
                    {
                        throw new AggregateException(error, cleanup);
                    }
                }
                throw error;
            }
        }

        public void Dispose()
        {
            try
            {
                Stream.Dispose();
            }
            finally
            {
                if (!OperatingSystem.IsWindows())
                    File.Delete(Path);
            }
        }
    }
}
