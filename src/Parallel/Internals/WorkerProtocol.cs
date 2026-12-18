using SkiaSharp;
using System;
using System.Buffers;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage.Parallel.Internals
{
    internal enum WorkerCommand : byte
    {
        LoadDocument = 1,

        RenderPage = 2,

        UnloadDocument = 3,

        LoadDocumentFile = 4,

        GetPageSize = 5,

        GetPageSizes = 6,

        EncodePage = 7
    }

    internal enum WorkerResponse : byte
    {
        Success = 1,

        Error = 2,

        Hello = 3
    }

    internal static class WorkerProtocol
    {
        internal const int Version = 3;

        internal const int MaximumMessageLength = 1024 * 1024 * 1024;
        private const int BitmapMetadataSize = 6 * sizeof(int);
        private const int MaximumErrorLength = 1024 * 1024;

        internal static byte[] CreateLoadDocumentHeader(string? password, int pdfLength, Guid requestId, ConversionLimits limits = default) =>
            CreateMessage(writer =>
            {
                writer.Write((byte)WorkerCommand.LoadDocument);
                WriteNullableString(writer, password);
                writer.Write(pdfLength);
                writer.Write(requestId.ToByteArray());
                limits.Write(writer);
            });

        internal static int GetMaximumPdfLength(string? password)
        {
            var headerLength = CreateLoadDocumentHeader(password, 0, Guid.Empty).Length;

            if (headerLength >= MaximumMessageLength)
                throw new InvalidDataException("The PDF password and protocol metadata exceed the IPC message limit.");

            return MaximumMessageLength - headerLength;
        }

        internal static byte[] CreateMessage(Action<BinaryWriter> write)
        {
            using var stream = new MemoryStream();

            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                write(writer);
            }

            return stream.ToArray();
        }

        internal static void WriteMessage(Stream stream, byte[] message) =>
            WriteMessage(stream, message, []);

        internal static void WriteMessage(Stream stream, byte[] message, ReadOnlySpan<byte> suffix)
        {
            if ((long)message.Length + suffix.Length > MaximumMessageLength)
                throw new InvalidDataException("The IPC message is too large.");

            var header = BitConverter.GetBytes(message.Length + suffix.Length);

            stream.Write(header);
            stream.Write(message);

            if (!suffix.IsEmpty)
                stream.Write(suffix);

            stream.Flush();
        }

        internal static Task WriteMessageAsync(Stream stream, byte[] message, CancellationToken cancellationToken) =>
            WriteMessageAsync(stream, message, ReadOnlyMemory<byte>.Empty, cancellationToken);

        internal static async Task WriteMessageAsync(Stream stream, byte[] message, ReadOnlyMemory<byte> suffix, CancellationToken cancellationToken)
        {
            if ((long)message.Length + suffix.Length > MaximumMessageLength)
                throw new InvalidDataException("The IPC message is too large.");

            var header = BitConverter.GetBytes(message.Length + suffix.Length);

            await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(message, cancellationToken).ConfigureAwait(false);

            if (!suffix.IsEmpty)
                await stream.WriteAsync(suffix, cancellationToken).ConfigureAwait(false);

            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        internal static byte[]? ReadMessage(Stream stream)
        {
            var header = new byte[sizeof(int)];
            var firstRead = stream.Read(header, 0, header.Length);

            if (firstRead == 0)
                return null;

            ReadExactly(stream, header, firstRead, header.Length - firstRead);

            var messageLength = BitConverter.ToInt32(header, 0);

            if (messageLength <= 0 || messageLength > MaximumMessageLength)
                throw new InvalidDataException("The IPC message has an invalid length.");

            var message = new byte[messageLength];

            ReadExactly(stream, message, 0, message.Length);

            return message;
        }

        internal static async Task<byte[]?> ReadMessageAsync(Stream stream, CancellationToken cancellationToken, int maximumLength = MaximumMessageLength)
        {
            var length = await ReadMessageLengthAsync(stream, cancellationToken).ConfigureAwait(false);

            if (length == 0)
                return null;
            if (length > maximumLength)
                throw new InvalidDataException("The IPC message is too large for this response.");

            var message = new byte[length];

            await ReadExactlyAsync(stream, message, 0, length, cancellationToken).ConfigureAwait(false);

            return message;
        }

        private static async Task<int> ReadMessageLengthAsync(Stream stream, CancellationToken cancellationToken)
        {
            var header = new byte[sizeof(int)];
            var read = await stream.ReadAsync(header, cancellationToken).ConfigureAwait(false);

            if (read == 0)
                return 0;

            await ReadExactlyAsync(stream, header, read, header.Length - read, cancellationToken).ConfigureAwait(false);

            var length = BitConverter.ToInt32(header, 0);

            if (length <= 0 || length > MaximumMessageLength)
                throw new InvalidDataException("The IPC message has an invalid length.");

            return length;
        }

        internal static async Task<SKBitmap> ReadIpcBitmapAsync(Stream stream, ConversionLimits limits, CancellationToken cancellationToken)
        {
            var length = await ReadMessageLengthAsync(stream, cancellationToken).ConfigureAwait(false);

            if (length == 0)
                throw new EndOfStreamException("The worker closed its IPC pipe unexpectedly.");

            var status = new byte[1];

            await ReadExactlyAsync(stream, status, 0, 1, cancellationToken).ConfigureAwait(false);
            if (status[0] == (byte)WorkerResponse.Error)
            {
                if (length > MaximumErrorLength)
                    throw new InvalidDataException("The worker error response is too large.");

                var error = new byte[length];

                error[0] = status[0];
                await ReadExactlyAsync(stream, error, 1, length - 1, cancellationToken).ConfigureAwait(false);

                using var reader = CreateReader(error);

                ThrowIfError(reader);
            }

            if (status[0] != (byte)WorkerResponse.Success || length <= 1 + BitmapMetadataSize)
                throw new InvalidDataException("The worker returned an invalid bitmap response.");

            var metadata = new byte[BitmapMetadataSize];

            await ReadExactlyAsync(stream, metadata, 0, metadata.Length, cancellationToken).ConfigureAwait(false);

            using var metadataReader = CreateReader(metadata);

            var (width, height, rowBytes, byteCount) = ReadBitmapMetadata(metadataReader, length - 1 - BitmapMetadataSize, limits);

            var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            byte[]? buffer = null;

            try
            {
                ValidateBitmapAllocation(bitmap, rowBytes, byteCount);

                var pixels = bitmap.GetPixels();

                buffer = ArrayPool<byte>.Shared.Rent(Math.Min(byteCount, 64 * 1024));
                for (var offset = 0; offset < byteCount;)
                {
                    var count = Math.Min(buffer.Length, byteCount - offset);

                    await ReadExactlyAsync(stream, buffer, 0, count, cancellationToken).ConfigureAwait(false);
                    Marshal.Copy(buffer, 0, IntPtr.Add(pixels, offset), count);
                    offset += count;
                }

                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
            finally
            {
                if (buffer != null)
                    ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }

        internal static BinaryReader CreateReader(byte[] message)
        {
            return new BinaryReader(new MemoryStream(message, false), Encoding.UTF8, false);
        }

        internal static void WriteNullableString(BinaryWriter writer, string? value)
        {
            writer.Write(value != null);

            if (value != null)
                writer.Write(value);
        }

        internal static string? ReadNullableString(BinaryReader reader)
        {
            return reader.ReadBoolean() ? reader.ReadString() : null;
        }

        internal static void WriteRenderOptions(BinaryWriter writer, RenderOptions options) =>
            JsonSerializer.Serialize(writer.BaseStream, options, WorkerJsonSerializerContext.Default.RenderOptions);

        internal static RenderOptions ReadRenderOptions(BinaryReader reader)
        {
            try
            {
                return JsonSerializer.Deserialize(reader.BaseStream, WorkerJsonSerializerContext.Default.RenderOptions);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("The render options payload is invalid.", exception);
            }
        }

        internal static byte[] CreateEncodedImageHeader(long pixels, long length, bool ipc)
        {
            if (length <= 0)
                throw ParallelConversionException.FromError(ParallelConversionError.EncodingFailed, "The image encoder returned no data.");

            var header = CreateMessage(writer =>
            {
                writer.Write((byte)WorkerResponse.Success);
                writer.Write(pixels);
                writer.Write(length);
            });

            if (ipc && length > MaximumMessageLength - header.Length)
                throw ConversionLimits.Exceeded("encoded bytes in an IPC response", MaximumMessageLength - header.Length);

            return header;
        }

        internal static void ValidateIpcBitmapLength(int byteCount)
        {
            if (byteCount <= 0 || 1L + BitmapMetadataSize + byteCount > MaximumMessageLength)
                throw ConversionLimits.Exceeded("bitmap bytes in an IPC response", MaximumMessageLength - 1 - BitmapMetadataSize);
        }

        internal static void WriteBitmapResponse(Stream stream, IntPtr pixels, int width, int height, int rowBytes)
        {
            var byteCount = checked(rowBytes * height);

            ValidateIpcBitmapLength(byteCount);

            var metadata = CreateBitmapMetadata(width, height, rowBytes, byteCount);

            stream.Write(BitConverter.GetBytes(metadata.Length + byteCount));
            stream.Write(metadata);

            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);

            try
            {
                for (var offset = 0; offset < byteCount;)
                {
                    var count = Math.Min(buffer.Length, byteCount - offset);

                    Marshal.Copy(IntPtr.Add(pixels, offset), buffer, 0, count);
                    stream.Write(buffer, 0, count);
                    offset += count;
                }

                stream.Flush();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }

        internal static void WriteMappedBitmapMetadataResponse(Stream stream, int width, int height, int rowBytes, int byteCount) =>
            WriteMessage(stream, CreateBitmapMetadata(width, height, rowBytes, byteCount));

        internal static unsafe SKBitmap ReadMappedBitmap(byte[] payload, int offset, FileStream file, ConversionLimits limits = default)
        {
            if (offset < 0 || payload.Length - offset != BitmapMetadataSize)
                throw new InvalidDataException("A worker returned incomplete mapped bitmap metadata.");

            using var reader = CreateReader(payload);

            reader.BaseStream.Position = offset;
            var (width, height, rowBytes, byteCount) = ReadBitmapMetadata(reader, file.Length, limits);

            var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);

            try
            {
                ValidateBitmapAllocation(bitmap, rowBytes, byteCount);

                using var mapping = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
                using var view = mapping.CreateViewAccessor(0, byteCount, MemoryMappedFileAccess.Read);
                byte* pointer = null;

                try
                {
                    view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
                    Buffer.MemoryCopy(pointer + view.PointerOffset, bitmap.GetPixels().ToPointer(), byteCount, byteCount);
                }
                finally
                {
                    if (pointer != null)
                        view.SafeMemoryMappedViewHandle.ReleasePointer();
                }

                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        private static byte[] CreateBitmapMetadata(int width, int height, int rowBytes, int byteCount) => CreateMessage(writer =>
        {
            writer.Write((byte)WorkerResponse.Success);
            writer.Write(width);
            writer.Write(height);
            writer.Write((int)SKColorType.Bgra8888);
            writer.Write((int)SKAlphaType.Premul);
            writer.Write(rowBytes);
            writer.Write(byteCount);
        });

        private static (int Width, int Height, int RowBytes, int ByteCount) ReadBitmapMetadata(
            BinaryReader reader, long length, ConversionLimits limits)
        {
            var width = reader.ReadInt32();
            var height = reader.ReadInt32();
            var colorType = (SKColorType)reader.ReadInt32();
            var alphaType = (SKAlphaType)reader.ReadInt32();
            var rowBytes = reader.ReadInt32();
            var byteCount = reader.ReadInt32();

            if (width <= 0 || height <= 0 || colorType != SKColorType.Bgra8888 || alphaType != SKAlphaType.Premul ||
                (long)width * 4 != rowBytes || (long)rowBytes * height != byteCount || byteCount <= 0 || byteCount != length)
                throw new InvalidDataException("The worker returned invalid bitmap metadata.");

            limits.CheckBitmap(width, height, rowBytes);

            return (width, height, rowBytes, byteCount);
        }

        private static void ValidateBitmapAllocation(SKBitmap bitmap, int rowBytes, int byteCount)
        {
            if (bitmap.GetPixels() == IntPtr.Zero || bitmap.RowBytes != rowBytes || bitmap.ByteCount != byteCount)
                throw new InvalidDataException("Could not allocate a bitmap matching the worker metadata.");
        }

        internal static byte[] CreateErrorResponse(Exception exception, ParallelConversionError error = ParallelConversionError.Unknown)
        {
            var fault = exception as ParallelConversionException;

            return CreateMessage(writer =>
            {
                writer.Write((byte)WorkerResponse.Error);
                writer.Write((int)(fault?.Error ?? error));
                writer.Write(fault?.RemoteExceptionType ?? exception.GetType().FullName ?? exception.GetType().Name);
                writer.Write(TruncateDiagnostic(exception.Message));
                WriteNullableString(writer, exception.StackTrace is { } trace ? TruncateDiagnostic(trace) : null);
            });
        }

        private static string TruncateDiagnostic(string value) => value.Length > 32768 ? value[..32768] : value;

        internal static void ThrowIfError(BinaryReader reader)
        {
            var response = (WorkerResponse)reader.ReadByte();

            if (response == WorkerResponse.Success)
                return;

            if (response != WorkerResponse.Error)
                throw new InvalidDataException("The worker returned an invalid response.");

            var error = (ParallelConversionError)reader.ReadInt32();
            var type = reader.ReadString();
            var message = reader.ReadString();
            var trace = ReadNullableString(reader);

            if (reader.BaseStream.Position != reader.BaseStream.Length)
                throw new InvalidDataException("The worker error response contains unexpected trailing data.");

            if (!Enum.IsDefined(error))
                error = ParallelConversionError.Unknown;
            throw new ParallelConversionException(type, message, trace, error: error, isRemoteError: true);
        }

        private static void ReadExactly(Stream stream, byte[] buffer, int offset, int count)
        {
            while (count > 0)
            {
                var read = stream.Read(buffer, offset, count);

                if (read == 0)
                    throw new EndOfStreamException("The worker closed its IPC pipe unexpectedly.");

                offset += read;
                count -= read;
            }
        }

        private static async Task ReadExactlyAsync(Stream stream, byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            while (count > 0)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);

                if (read == 0)
                    throw new EndOfStreamException("The worker closed its IPC pipe unexpectedly.");

                offset += read;
                count -= read;
            }
        }
    }
}