using PDFtoImage.Internals;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.Versioning;

namespace PDFtoImage.Parallel.Internals
{
    [SupportedOSPlatform("windows10.0")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    internal sealed class WorkerDocument : IDisposable
    {
        private readonly PdfDocument _document;

        internal WorkerDocument(Stream stream, string? password, ConversionLimits limits = default)
        {
            Limits = limits;
            _document = PdfDocument.Load(stream, password, disposeStream: true, limits.CheckPageCount);
        }

        internal int PageCount => _document.PageSizes.Count;

        internal IReadOnlyList<SizeF> PageSizes => _document.PageSizes;

        internal ConversionLimits Limits { get; }

        internal void Render(int page, RenderOptions options, Func<int, int, (IntPtr Pixels, int RowBytes)> getPixels)
        {
            if (page < 0 || page >= PageCount)
                throw new ArgumentOutOfRangeException(nameof(page));

            _document.Render(page, options, getPixels);
        }

        public void Dispose()
        {
            _document.Dispose();
        }
    }
}