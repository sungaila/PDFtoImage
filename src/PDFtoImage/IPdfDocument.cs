using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

#pragma warning disable RS0026 // The range overload requires a Range argument.

namespace PDFtoImage
{
    /// <summary>Provides asynchronous access to an open PDF document.</summary>
    /// <remarks>The caller owns each returned bitmap and must dispose it.</remarks>
    public interface IPdfDocument : IDisposable, IAsyncDisposable
    {
        /// <inheritdoc cref="PdfDocument.OpenAsync(Stream, bool, string, CancellationToken)"/>
#if NET6_0_OR_GREATER
        [SupportedOSPlatform("Windows")]
        [SupportedOSPlatform("Linux")]
        [SupportedOSPlatform("macOS")]
        [SupportedOSPlatform("iOS17.4")]
        [SupportedOSPlatform("MacCatalyst17.4")]
        [SupportedOSPlatform("Android31.0")]
        [SupportedOSPlatform("browser")]
#endif
        public static async Task<IPdfDocument> OpenAsync(Stream pdfStream, bool leaveOpen = false, string? password = null, CancellationToken cancellationToken = default) =>
            await PdfDocument.OpenAsync(pdfStream, leaveOpen, password, cancellationToken).ConfigureAwait(false);

        /// <inheritdoc cref="PdfDocument.OpenAsync(ReadOnlyMemory{byte}, string, CancellationToken)"/>
#if NET6_0_OR_GREATER
        [SupportedOSPlatform("Windows")]
        [SupportedOSPlatform("Linux")]
        [SupportedOSPlatform("macOS")]
        [SupportedOSPlatform("iOS17.4")]
        [SupportedOSPlatform("MacCatalyst17.4")]
        [SupportedOSPlatform("Android31.0")]
        [SupportedOSPlatform("browser")]
#endif
        public static async Task<IPdfDocument> OpenAsync(ReadOnlyMemory<byte> pdfBytes, string? password = null, CancellationToken cancellationToken = default) =>
            await PdfDocument.OpenAsync(pdfBytes, password, cancellationToken).ConfigureAwait(false);

        /// <summary>Gets the number of pages in the document.</summary>
        int PageCount { get; }

        /// <summary>Gets the size of the selected page in PDF points.</summary>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        Task<SizeF> GetPageSizeAsync(Index page = default, CancellationToken cancellationToken = default);

        /// <summary>Renders the selected page.</summary>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="cancellationToken">Cancels rendering at the next available cancellation point.</param>
        Task<SKBitmap> ToImageAsync(Index page = default, RenderOptions options = default, CancellationToken cancellationToken = default);

        /// <summary>Renders the selected range of pages in order.</summary>
        /// <param name="pages">The range of zero-based page indices, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="cancellationToken">Cancels enumeration and pending rendering.</param>
        IAsyncEnumerable<SKBitmap> ToImagesAsync(Range pages, RenderOptions options = default, CancellationToken cancellationToken = default);

        /// <summary>Renders all pages or the specified indices in the order requested, including duplicates.</summary>
        /// <param name="pages">Zero-based page indices, or <see langword="null"/> for all pages.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="cancellationToken">Cancels enumeration and pending rendering.</param>
        IAsyncEnumerable<SKBitmap> ToImagesAsync(IEnumerable<int>? pages = null, RenderOptions options = default, CancellationToken cancellationToken = default);
    }
}
