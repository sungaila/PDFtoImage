using PDFtoImage.Exceptions;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Drawing;
using System.IO;
#if NET6_0_OR_GREATER
using System.Numerics;
#endif
using System.Threading;

namespace PDFtoImage.Internals
{
    /// <summary>
    /// Provides functionality to render a PDF document.
    /// </summary>
    internal sealed class PdfDocument : IDisposable
    {
        private bool _disposed;
        private readonly PdfFile _file;

        /// <summary>
        /// Initializes a new instance of the PdfDocument class with the provided stream.
        /// </summary>
        /// <param name="stream">Stream for the PDF document.</param>
        /// <param name="password">Password for the PDF document.</param>
        /// <param name="disposeStream">Decides if <paramref name="stream"/> will closed on dispose as well.</param>
        public static PdfDocument Load(Stream stream, string? password, bool disposeStream) =>
            Load(stream, password, disposeStream, validatePageCount: null);

        internal static PdfDocument Load(Stream stream, string? password, bool disposeStream, Action<int>? validatePageCount) =>
            stream != null
                ? new PdfDocument(stream, password, disposeStream, validatePageCount)
                : throw new ArgumentNullException(nameof(stream));

        /// <summary>
        /// Size of each page in the PDF document. Each page is measured on first access and then cached.
        /// </summary>
        public IReadOnlyList<SizeF> PageSizes { get; private set; }

        internal ReadOnlyCollection<SizeF> GetPageSizesSnapshot(bool cache)
        {
            var sizes = new SizeF[PageSizes.Count];
            for (var i = 0; i < sizes.Length; i++)
                sizes[i] = cache ? PageSizes[i] : _file.GetPDFDocInfo(i);

            return Array.AsReadOnly(sizes);
        }

        private PdfDocument(Stream stream, string? password, bool disposeStream, Action<int>? validatePageCount)
        {
            _file = new PdfFile(stream, password, disposeStream);

            try
            {
                var pageCount = _file.GetPageCount();
                validatePageCount?.Invoke(pageCount);
                PageSizes = new PdfPageSizes(_file, pageCount);
            }
            catch
            {
                _file.Dispose();
                throw;
            }
        }

        private const int MaxTileWidth = 4000;
        private const int MaxTileHeight = 4000;

        internal static NativeMethods.FPDFRenderFlags GetRenderFlags(RenderOptions options)
        {
            NativeMethods.FPDFRenderFlags renderFlags = default;

            if (options.WithAnnotations)
                renderFlags |= NativeMethods.FPDFRenderFlags.ANNOT;

            if (options.Grayscale)
                renderFlags |= NativeMethods.FPDFRenderFlags.GRAYSCALE;

            if (!options.AntiAliasing.HasFlag(PdfAntiAliasing.Text))
                renderFlags |= NativeMethods.FPDFRenderFlags.RENDER_NO_SMOOTHTEXT;
            if (!options.AntiAliasing.HasFlag(PdfAntiAliasing.Images))
                renderFlags |= NativeMethods.FPDFRenderFlags.RENDER_NO_SMOOTHIMAGE;
            if (!options.AntiAliasing.HasFlag(PdfAntiAliasing.Paths))
                renderFlags |= NativeMethods.FPDFRenderFlags.RENDER_NO_SMOOTHPATH;

            return renderFlags;
        }

        public SKBitmap Render(int page, float? requestedWidth, float? requestedHeight, float dpiX, float dpiY, PdfRotation rotate, NativeMethods.FPDFRenderFlags flags, bool renderFormFill, SKColor backgroundColor, RectangleF? bounds, bool useTiling, bool withAspectRatio, bool dpiRelativeToBounds, CancellationToken cancellationToken = default)
        {
            SKBitmap? bitmap = null;
            try
            {
                Render(page, requestedWidth, requestedHeight, dpiX, dpiY, rotate, flags, renderFormFill,
                    backgroundColor, bounds, useTiling, withAspectRatio, dpiRelativeToBounds,
                    (width, height) =>
                    {
                        bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
                        return (bitmap.GetPixels(), bitmap.RowBytes);
                    }, cancellationToken);
                return bitmap!;
            }
            catch
            {
                bitmap?.Dispose();
                throw;
            }
        }

        internal SKBitmap Render(int page, RenderOptions options, CancellationToken cancellationToken)
        {
            if (options == default)
                options = new();

            return Render(page, options.Width, options.Height, options.Dpi, options.Dpi, options.Rotation,
                GetRenderFlags(options), options.WithFormFill, options.BackgroundColor ?? SKColors.White,
                options.Bounds, options.UseTiling, options.WithAspectRatio, options.DpiRelativeToBounds, cancellationToken);
        }

        internal void Render(int page, RenderOptions options, IntPtr pixels, int rowBytes, CancellationToken cancellationToken = default) =>
            Render(page, options, (_, _) => (pixels, rowBytes), cancellationToken);

        // The callback runs after the output size is known so a worker can allocate or map
        // its final destination. PDFium then renders directly into the returned pointer.
        internal void Render(int page, RenderOptions options, Func<int, int, (IntPtr Pixels, int RowBytes)> getPixels, CancellationToken cancellationToken = default)
        {
            if (options == default)
                options = new();

            Render(page, options.Width, options.Height, options.Dpi, options.Dpi, options.Rotation,
                GetRenderFlags(options), options.WithFormFill, options.BackgroundColor ?? SKColors.White,
                options.Bounds, options.UseTiling, options.WithAspectRatio, options.DpiRelativeToBounds,
                getPixels, cancellationToken);
        }

#if NETCOREAPP
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Maintainability", "CA1513")]
#endif
        private void Render(int page, float? requestedWidth, float? requestedHeight, float dpiX, float dpiY, PdfRotation rotate, NativeMethods.FPDFRenderFlags flags, bool renderFormFill, SKColor backgroundColor, RectangleF? bounds, bool useTiling, bool withAspectRatio, bool dpiRelativeToBounds, Func<int, int, (IntPtr Pixels, int RowBytes)> getPixels, CancellationToken cancellationToken)
        {
            if (_disposed)
                throw new ObjectDisposedException(GetType().Name);

            cancellationToken.ThrowIfCancellationRequested();

            ValidatePositiveFinite(dpiX, nameof(dpiX));
            ValidatePositiveFinite(dpiY, nameof(dpiY));

            if (requestedWidth.HasValue)
                ValidatePositiveFinite(requestedWidth.Value, nameof(requestedWidth));

            if (requestedHeight.HasValue)
                ValidatePositiveFinite(requestedHeight.Value, nameof(requestedHeight));

            if (rotate < PdfRotation.Rotate0 || rotate > PdfRotation.Rotate270)
                throw new ArgumentOutOfRangeException(nameof(rotate));

            if (bounds.HasValue)
            {
                ValidatePositiveFinite(bounds.Value.Width, nameof(bounds));
                ValidatePositiveFinite(bounds.Value.Height, nameof(bounds));

                if (!IsFinite(bounds.Value.X) || !IsFinite(bounds.Value.Y))
                    throw new ArgumentOutOfRangeException(nameof(bounds), "Bounds coordinates must be finite.");
            }

            // correct the width and height for the given dpi
            // but only if both width and height are not specified (so the original sizes are corrected)
            var correctFromDpi = requestedWidth == null && requestedHeight == null;

            var pageSize = PageSizes[page];
            var originalWidth = pageSize.Width;
            var originalHeight = pageSize.Height;

            if (!IsFinite(originalWidth) || !IsFinite(originalHeight) || originalWidth <= 0 || originalHeight <= 0)
                throw new PdfInvalidFormatException();

            if (withAspectRatio && !(dpiRelativeToBounds && bounds.HasValue))
            {
                AdjustForAspectRatio(ref requestedWidth, ref requestedHeight, pageSize);
            }

            float width = requestedWidth ?? originalWidth;
            float height = requestedHeight ?? originalHeight;

            if (rotate == PdfRotation.Rotate90 || rotate == PdfRotation.Rotate270)
            {
                (width, height) = (height, width);
                (originalWidth, originalHeight) = (originalHeight, originalWidth);
                (dpiX, dpiY) = (dpiY, dpiX);
            }

            if (correctFromDpi)
            {
                width *= dpiX / 72f;
                height *= dpiY / 72f;

                originalWidth *= dpiX / 72f;
                originalHeight *= dpiY / 72f;

                if (bounds != null)
                {
                    bounds = new RectangleF(
                        bounds.Value.X * (dpiX / 72f),
                        bounds.Value.Y * (dpiY / 72f),
                        bounds.Value.Width * (dpiX / 72f),
                        bounds.Value.Height * (dpiY / 72f)
                    );
                }
            }

            if (dpiRelativeToBounds && bounds.HasValue)
            {
                float? boundsWidth = requestedWidth != null ? requestedWidth : null;
                float? boundsHeight = requestedHeight != null ? requestedHeight : null;

                if (withAspectRatio)
                {
                    AdjustForAspectRatio(ref boundsWidth, ref boundsHeight, new SizeF(bounds.Value.Width, bounds.Value.Height));
                }

                var remainderX = 0f;
                var remainderY = 0f;

                if (requestedWidth == null)
                {
                    var newWidth = boundsWidth ?? bounds.Value.Width;

                    var roundedWidth = (float)Math.Ceiling(newWidth);

                    remainderX = roundedWidth - newWidth;
                    width = roundedWidth;
                }

                if (requestedHeight == null)
                {
                    var newHeight = boundsHeight ?? bounds.Value.Height;

                    var roundedHeight = (float)Math.Ceiling(newHeight);

                    remainderY = roundedHeight - newHeight;
                    height = roundedHeight;
                }

                bounds = new RectangleF(
                    bounds.Value.X * (width / originalWidth),
                    bounds.Value.Y * (height / originalHeight),
                    bounds.Value.Width + remainderX,
                    bounds.Value.Height + remainderY);

                remainderX = bounds.Value.X % 1;
                remainderY = bounds.Value.Y % 1;

                bounds = new RectangleF(
                    bounds.Value.X,
                    bounds.Value.Y,
                    bounds.Value.Width + remainderX,
                    bounds.Value.Height + remainderY);
            }

            if (bounds != null)
            {
                var factorX = width / originalWidth;
                var factorY = height / originalHeight;

                if (rotate == PdfRotation.Rotate90)
                {
                    bounds = new RectangleF(
                        ((originalWidth - bounds.Value.Height) * factorX) - bounds.Value.Y,
                        bounds.Value.X,
                        bounds.Value.Height,
                        bounds.Value.Width
                        );
                }
                else if (rotate == PdfRotation.Rotate270)
                {
                    bounds = new RectangleF(
                        bounds.Value.Y,
                        ((originalHeight - bounds.Value.Width) * factorY) - bounds.Value.X,
                        bounds.Value.Height,
                        bounds.Value.Width
                        );
                }
                else if (rotate == PdfRotation.Rotate180)
                {
                    bounds = new RectangleF(
                        ((originalWidth - bounds.Value.Width) * factorX) - bounds.Value.X,
                        ((originalHeight - bounds.Value.Height) * factorY) - bounds.Value.Y,
                        bounds.Value.Width,
                        bounds.Value.Height
                        );
                }
            }

            // All consumers use signed 32-bit strides and byte counts. Validate before
            // allocating pixels or allowing float-to-int overflow to reach PDFium.
            var (bitmapWidth, bitmapHeight) = ValidateBitmapDimensions(width, height);
            var renderBounds = GetRenderBounds(width, height, bounds, originalWidth, originalHeight);
            cancellationToken.ThrowIfCancellationRequested();
            var (pixels, rowBytes) = getPixels(bitmapWidth, bitmapHeight);
            if (pixels == IntPtr.Zero || bitmapWidth <= 0 || bitmapHeight <= 0 || rowBytes < checked(bitmapWidth * 4))
                throw new ArgumentException("The destination must provide writable BGRA pixels for the rendered page.", nameof(getPixels));

            cancellationToken.ThrowIfCancellationRequested();
            using var loadedPage = _file.OpenPage(page, renderFormFill);

            if (!useTiling || (width <= MaxTileWidth && height <= MaxTileHeight))
            {
                RenderSubset(loadedPage, bitmapWidth, bitmapHeight, rotate, flags, backgroundColor,
                    renderBounds, pixels, rowBytes, cancellationToken);
                return;
            }

            RenderTiles(loadedPage, width, height, bitmapWidth, bitmapHeight, rotate, flags, backgroundColor, bounds,
                originalWidth, originalHeight, pixels, rowBytes, cancellationToken);
        }

        private static void RenderTiles(PdfFile.PageData loadedPage, float width, float height, int bitmapWidth, int bitmapHeight,
            PdfRotation rotate, NativeMethods.FPDFRenderFlags flags, SKColor backgroundColor, RectangleF? bounds,
            float originalWidth, float originalHeight, IntPtr pixels, int rowBytes, CancellationToken cancellationToken)
        {
            var columns = (int)Math.Ceiling(width / MaxTileWidth);
            var rows = (int)Math.Ceiling(height / MaxTileHeight);
            var tileWidth = width / columns;
            var tileHeight = height / rows;
            var boundsWidthFactor = bounds?.Width / originalWidth ?? 1f;
            var boundsHeightFactor = bounds?.Height / originalHeight ?? 1f;

            var tilePixelWidth = (int)tileWidth;
            var tilePixelHeight = (int)tileHeight;
            // Positive dimensions are truncated by the casts above. Any fractional
            // remainder requires the scaling path, even if it is less than one pixel.
            var aligned = rowBytes == bitmapWidth * 4 && tileWidth <= tilePixelWidth && tileHeight <= tilePixelHeight &&
                tilePixelWidth * columns == bitmapWidth && tilePixelHeight * rows == bitmapHeight;

            // Fractional tiles need the original scaling and pixel rounding. For
            // translucent backgrounds use Src to avoid blending the background twice.
            using var target = aligned ? null : new SKBitmap();
            if (target != null && !target.InstallPixels(new SKImageInfo(bitmapWidth, bitmapHeight, SKColorType.Bgra8888, SKAlphaType.Premul), pixels, rowBytes))
                throw new InvalidOperationException("Skia could not use the destination pixel buffer for tiled rendering.");

            using var canvas = target == null ? null : new SKCanvas(target);
            using var paint = aligned || backgroundColor.Alpha == byte.MaxValue
                ? null
                : new SKPaint { BlendMode = SKBlendMode.Src };
            canvas?.Clear(backgroundColor);

            // Direct copies can reuse one mutable scratch bitmap. SKCanvas drawing,
            // however, copies mutable bitmaps when creating a raster image, so
            // fractional tiles use independent immutable bitmaps.
            using var scratch = aligned && columns > 1
                ? new SKBitmap(tilePixelWidth, tilePixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul)
                : null;
            var scratchPixels = scratch?.GetPixels() ?? IntPtr.Zero;
            var scratchStride = scratch?.RowBytes ?? 0;
            if (scratch != null && (scratchPixels == IntPtr.Zero || scratchStride < tilePixelWidth * 4))
                throw new InvalidOperationException("Skia could not allocate the tile pixel buffer.");

            for (int y = 0; y < rows; y++)
            {
                for (int x = 0; x < columns; x++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var tileBounds = new RectangleF(
                        (bounds?.X ?? 0f) * (tileWidth / width) + tileWidth / columns * x * boundsWidthFactor,
                        (bounds?.Y ?? 0f) * (tileHeight / height) + tileHeight / rows * y * boundsHeightFactor,
                        tileWidth * boundsWidthFactor,
                        tileHeight * boundsHeightFactor);

                    var region = GetRenderBounds(tileWidth, tileHeight, tileBounds, width, height);

                    // PDFium can use the full destination stride starting at the
                    // left edge. For other columns that stride would extend beyond
                    // the last row, so reuse one tightly packed scratch bitmap.
                    if (aligned && x == 0)
                    {
                        var firstRow = IntPtr.Add(pixels, checked(y * tilePixelHeight * rowBytes));
                        RenderSubset(loadedPage, tilePixelWidth, tilePixelHeight, rotate, flags, backgroundColor,
                            region, firstRow, rowBytes, cancellationToken);
                        continue;
                    }

                    using var fractionalTile = aligned ? null : new SKBitmap(tilePixelWidth, tilePixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
                    var tile = scratch ?? fractionalTile!;
                    var tilePixels = aligned ? scratchPixels : tile.GetPixels();
                    var tileStride = aligned ? scratchStride : tile.RowBytes;
                    if (tilePixels == IntPtr.Zero || tileStride < tilePixelWidth * 4)
                        throw new InvalidOperationException("Skia could not allocate the tile pixel buffer.");

                    RenderSubset(loadedPage, tilePixelWidth, tilePixelHeight, rotate, flags, backgroundColor,
                        region, tilePixels, tileStride, cancellationToken);

                    if (aligned)
                    {
                        var destination = IntPtr.Add(pixels, checked(y * tilePixelHeight * rowBytes + x * tilePixelWidth * 4));
                        CopyTile(tilePixels, tileStride, destination, rowBytes, tilePixelWidth, tilePixelHeight);
                    }
                    else
                    {
                        tile.SetImmutable();
                        canvas!.DrawBitmap(tile,
                            new SKRect(
                                (float)Math.Floor(x * tileWidth),
                                (float)Math.Floor(y * tileHeight),
                                (float)Math.Floor(x * tileWidth + tileWidth),
                                (float)Math.Floor(y * tileHeight + tileHeight)),
                            SKSamplingOptions.Default, paint);
                    }
                }
            }

            canvas?.Flush();
        }

        private static unsafe void CopyTile(IntPtr source, int stride, IntPtr destination, int rowBytes, int width, int height)
        {
            var bytes = width * 4;
            for (var y = 0; y < height; y++)
                Buffer.MemoryCopy((byte*)source + (long)y * stride, (byte*)destination + (long)y * rowBytes, bytes, bytes);
        }

        private static void AdjustForAspectRatio(ref float? width, ref float? height, SizeF pageSize)
        {
            if (width == null && height != null)
            {
                width = pageSize.Width / pageSize.Height * height.Value;
            }
            else if (width != null && height == null)
            {
                height = pageSize.Height / pageSize.Width * width.Value;
            }
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static void ValidatePositiveFinite(float value, string parameterName)
        {
            if (!IsFinite(value) || value <= 0)
                throw new ArgumentOutOfRangeException(parameterName, "The value must be positive and finite.");
        }

        private static (int Width, int Height) ValidateBitmapDimensions(float width, float height)
        {
            if (!IsFinite(width) || !IsFinite(height) || width < 1 || height < 1 ||
                (double)width > int.MaxValue || (double)height > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(width), "The rendered page dimensions must fit positive 32-bit pixel counts.");

            var bitmapWidth = (int)width;
            var bitmapHeight = (int)height;
            if ((long)bitmapWidth * bitmapHeight > int.MaxValue / 4)
                throw new ArgumentOutOfRangeException(nameof(width), "The rendered BGRA bitmap must fit a signed 32-bit byte count.");
            return (bitmapWidth, bitmapHeight);
        }

        private static (int X, int Y, int Width, int Height) GetRenderBounds(float width, float height, RectangleF? bounds, float originalWidth, float originalHeight)
        {
            if (bounds.HasValue)
            {
                ValidatePositiveFinite(bounds.Value.Width, nameof(bounds));
                ValidatePositiveFinite(bounds.Value.Height, nameof(bounds));
                if (!IsFinite(bounds.Value.X) || !IsFinite(bounds.Value.Y))
                    throw new ArgumentOutOfRangeException(nameof(bounds), "Scaled bounds coordinates must be finite.");
            }

            return (
                ToRenderCoordinate(bounds.HasValue ? -Math.Floor(bounds.Value.X * (originalWidth / bounds.Value.Width)) : 0),
                ToRenderCoordinate(bounds.HasValue ? -Math.Floor(bounds.Value.Y * (originalHeight / bounds.Value.Height)) : 0),
                ToRenderCoordinate(bounds.HasValue ? Math.Ceiling(originalWidth * (width / bounds.Value.Width)) : Math.Ceiling(width)),
                ToRenderCoordinate(bounds.HasValue ? Math.Ceiling(originalHeight * (height / bounds.Value.Height)) : Math.Ceiling(height)));
        }

        private static int ToRenderCoordinate(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < int.MinValue || value > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(value), "The scaled bounds must fit PDFium's signed 32-bit coordinates.");
            return (int)value;
        }

        private static void RenderSubset(PdfFile.PageData page, int width, int height, PdfRotation rotate, NativeMethods.FPDFRenderFlags flags,
            SKColor backgroundColor, (int X, int Y, int Width, int Height) renderBounds, IntPtr pixels, int rowBytes, CancellationToken cancellationToken)
        {
            IntPtr handle = IntPtr.Zero;

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                handle = NativeMethods.Bitmap_CreateEx(width, height, NativeMethods.FPDFBitmap.BGRA, pixels, rowBytes, out var error);

                if (handle == IntPtr.Zero)
                    throw PdfException.CreateException(error) ?? new PdfUnknownException();

                cancellationToken.ThrowIfCancellationRequested();

                if (!NativeMethods.Bitmap_FillRect(handle, 0, 0, width, height, (uint)backgroundColor))
                    throw new InvalidOperationException("PDFium could not initialize the rendering bitmap.");

                cancellationToken.ThrowIfCancellationRequested();

                page.Render(handle, renderBounds, rotate, flags);
            }
            finally
            {
                if (handle != IntPtr.Zero)
                    NativeMethods.Bitmap_Destroy(handle);
            }

            // FPDFBitmap_BGRA uses straight alpha. Skia bitmaps and the worker protocol
            // use premultiplied alpha, including tiles consumed by SKCanvas.
            if (backgroundColor.Alpha != byte.MaxValue)
                PremultiplyPixels(pixels, width, height, rowBytes, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }

        internal static unsafe void PremultiplyPixels(IntPtr pixels, int width, int height, int rowBytes, CancellationToken cancellationToken)
        {
            for (var y = 0; y < height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var row = (byte*)pixels + (long)y * rowBytes;

                var x = 0;
#if NET6_0_OR_GREATER
                if (Vector.IsHardwareAccelerated && BitConverter.IsLittleEndian)
                {
                    var pixels32 = (uint*)row;
                    var mask = new Vector<uint>(0x00ff00ff);
                    for (; x <= width - Vector<uint>.Count; x += Vector<uint>.Count)
                    {
                        var bgra = Vector.Load(pixels32 + x);
                        var alpha = bgra >> 24;
                        var rb = ScaleChannels(bgra & mask, alpha, mask);
                        var g = ScaleChannels((bgra >> 8) & new Vector<uint>(255), alpha, mask);
                        (rb | (g << 8) | (alpha << 24)).Store(pixels32 + x);
                    }
                }
#endif
                for (; x < width; x++)
                {
                    var pixel = row + x * 4;
                    var alpha = pixel[3];

                    if (alpha == byte.MaxValue)
                        continue;

                    if (alpha == 0)
                    {
                        pixel[0] = pixel[1] = pixel[2] = 0;
                        continue;
                    }

                    pixel[0] = (byte)((pixel[0] * alpha + 127) / 255);
                    pixel[1] = (byte)((pixel[1] * alpha + 127) / 255);
                    pixel[2] = (byte)((pixel[2] * alpha + 127) / 255);
                }
            }
        }

#if NET6_0_OR_GREATER
        private static Vector<uint> ScaleChannels(Vector<uint> channels, Vector<uint> alpha, Vector<uint> mask)
        {
            // Two independent 16-bit lanes. For 0 <= p <= 255 * 255, dividing p by
            // 255 with rounding is exactly (t + (t >> 8)) >> 8 where t = p + 128.
            var t = channels * alpha + new Vector<uint>(0x00800080);
            return ((t + ((t >> 8) & mask)) >> 8) & mask;
        }
#endif

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _file.Dispose();
        }
    }
}
