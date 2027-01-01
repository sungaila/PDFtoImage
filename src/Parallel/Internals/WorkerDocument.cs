using NativePdfDocument = PDFtoImage.Internals.PdfDocument;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PDFtoImage.Parallel.Internals
{
    [SupportedOSPlatform("windows10.0")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    internal sealed class WorkerDocument : IDisposable
    {
        private readonly NativePdfDocument _document;
        // The worker handles one command at a time. Retain at most one buffer
        // per loaded document, and never cache exceptionally large images.
        internal const int MaximumRetainedPixelBytes = 64 * 1024 * 1024;
        private IntPtr _pixels;
        internal int RetainedPixelBytes { get; private set; }

        internal WorkerDocument(Stream stream, string? password, ConversionLimits limits = default)
        {
            Limits = limits;
            _document = NativePdfDocument.Load(stream, password, disposeStream: true, limits.CheckPageCount);
        }

        internal int PageCount => _document.PageSizes.Count;

        internal IReadOnlyList<SizeF> PageSizes => _document.PageSizes;

        internal ConversionLimits Limits { get; }

        internal IntPtr RentPixels(int length)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
            if (length <= RetainedPixelBytes)
                return _pixels;

            DiscardPixelBuffer();
            var pixels = Marshal.AllocHGlobal(length);
            if (length <= MaximumRetainedPixelBytes)
            {
                _pixels = pixels;
                RetainedPixelBytes = length;
            }

            return pixels;
        }

        internal void ReleasePixels(IntPtr pixels, bool completed)
        {
            if (pixels != _pixels)
                Marshal.FreeHGlobal(pixels);

            if (!completed)
                DiscardPixelBuffer();
        }

        internal void DiscardPixelBuffer()
        {
            Marshal.FreeHGlobal(_pixels);
            _pixels = IntPtr.Zero;
            RetainedPixelBytes = 0;
        }

        internal void Render(int page, RenderOptions options, Func<int, int, (IntPtr Pixels, int RowBytes)> getPixels)
        {
            if (page < 0 || page >= PageCount)
                throw new ArgumentOutOfRangeException(nameof(page));

            _document.Render(page, options, getPixels);
        }

        public void Dispose()
        {
            try
            {
                _document.Dispose();
            }
            finally
            {
                DiscardPixelBuffer();
            }
        }
    }
}
