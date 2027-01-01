using SkiaSharp;
using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;

namespace PDFtoImage.Parallel.Internals
{
    [SupportedOSPlatform("windows10.0")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    internal static class WorkerBitmapRenderer
    {
        internal static void Render(Stream pipe, WorkerDocument document, int page, RenderOptions options, string? bitmapPath, Action beginResponse)
        {
            if (bitmapPath != null)
            {
                RenderToFile(pipe, document, page, options, bitmapPath, beginResponse);

                return;
            }

            var (pixels, width, height, stride) = RenderToBuffer(document, page, options, ipcBitmap: true);
            var completed = false;

            try
            {
                beginResponse();
                WorkerProtocol.WriteBitmapResponse(pipe, pixels, width, height, stride);
                completed = true;
            }
            finally
            {
                document.ReleasePixels(pixels, completed);
            }
        }

        internal static void Encode(Stream pipe, WorkerDocument document, int page, RenderOptions options, string? path,
            ImageEncodingFormat format, int quality, Action beginResponse)
        {
            var skiaFormat = format switch
            {
                ImageEncodingFormat.Png => SKEncodedImageFormat.Png,
                ImageEncodingFormat.Jpeg => SKEncodedImageFormat.Jpeg,
                ImageEncodingFormat.Webp => SKEncodedImageFormat.Webp,
                _ => throw new InvalidDataException("The worker received an unknown image format.")
            };

            var (pixels, width, height, stride) = RenderToBuffer(document, page, options, ipcBitmap: false);
            var completed = false;

            try
            {
                using var pixmap = new SKPixmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), pixels, stride);
                using var data = pixmap.Encode(skiaFormat, quality)
                    ?? throw ParallelConversionException.FromError(ParallelConversionError.EncodingFailed, "The image encoder could not encode the PDF page.");
                var header = WorkerProtocol.CreateEncodedImageHeader((long)width * height, data.Size, path == null);

                if (path == null)
                {
                    beginResponse();
                    WorkerProtocol.WriteMessage(pipe, header, data.AsSpan());
                    completed = true;

                    return;
                }

                // Keep file I/O on the managed side, outside Skia's stream callbacks.
                try
                {
                    using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read | FileShare.Delete);

                    data.SaveTo(file);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    throw ParallelConversionException.FromError(ParallelConversionError.TemporaryStorageFailed, "The worker could not write the encoded image file.", exception);
                }

                beginResponse();
                WorkerProtocol.WriteMessage(pipe, header);
                completed = true;
            }
            finally
            {
                document.ReleasePixels(pixels, completed);
            }
        }

        private static (IntPtr Pixels, int Width, int Height, int Stride) RenderToBuffer(
            WorkerDocument document, int page, RenderOptions options, bool ipcBitmap)
        {
            IntPtr pixels = IntPtr.Zero;
            var width = 0;
            var height = 0;
            var stride = 0;

            try
            {
                document.Render(page, options, (renderWidth, renderHeight) =>
                {
                    width = renderWidth;
                    height = renderHeight;
                    stride = checked(width * 4);
                    document.Limits.CheckBitmap(width, height, stride);

                    var length = checked(stride * height);

                    if (ipcBitmap)
                        WorkerProtocol.ValidateIpcBitmapLength(length);

                    pixels = document.RentPixels(length);

                    return (pixels, stride);
                });

                return (pixels, width, height, stride);
            }
            catch
            {
                document.ReleasePixels(pixels, completed: false);
                throw;
            }
        }

        private static unsafe void RenderToFile(Stream pipe, WorkerDocument document, int page, RenderOptions options,
            string bitmapPath, Action beginResponse)
        {
            var width = 0;
            var height = 0;
            var stride = 0;
            var byteCount = 0;

            try
            {
                using var file = new FileStream(bitmapPath, FileMode.Open, FileAccess.ReadWrite,
                    FileShare.Read | FileShare.Delete, 4096, FileOptions.SequentialScan);
                MemoryMappedFile? mapping = null;
                MemoryMappedViewAccessor? view = null;
                byte* pointer = null;

                try
                {
                    document.Render(page, options, (renderWidth, renderHeight) =>
                    {
                        width = renderWidth;
                        height = renderHeight;
                        stride = checked(width * 4);
                        document.Limits.CheckBitmap(width, height, stride);
                        byteCount = checked(stride * height);
                        file.SetLength(byteCount);
                        mapping = MemoryMappedFile.CreateFromFile(file, null, byteCount,
                            MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: true);
                        view = mapping.CreateViewAccessor(0, byteCount, MemoryMappedFileAccess.Write);

                        // PDFium writes directly to this address until document.Render returns.
                        view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);

                        return ((IntPtr)(pointer + view.PointerOffset), stride);
                    });
                }
                finally
                {
                    try
                    {
                        if (pointer != null)
                            view!.SafeMemoryMappedViewHandle.ReleasePointer();
                    }
                    finally
                    {
                        try
                        {
                            view?.Dispose();
                        }
                        finally
                        {
                            mapping?.Dispose();
                        }
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw ParallelConversionException.FromError(ParallelConversionError.TemporaryStorageFailed, "The worker could not map the bitmap file.", exception);
            }

            beginResponse();
            WorkerProtocol.WriteMappedBitmapMetadataResponse(pipe, width, height, stride, byteCount);
        }
    }
}
