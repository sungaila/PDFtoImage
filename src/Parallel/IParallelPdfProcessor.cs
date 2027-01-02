using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage.Parallel
{
    /// <summary>Renders PDF pages with isolated worker processes.</summary>
    /// <remarks>
    /// Higher integer priorities take the next free slot first. Equal priorities run in queue order.
    /// Running jobs keep their slots. A steady stream of higher priorities can delay lower priorities indefinitely.
    /// </remarks>
    public interface IParallelPdfProcessor : IDisposable, IAsyncDisposable
    {
        /// <summary>Renders a single page.</summary>
        /// <param name="pdfStream">The PDF to render.</param>
        /// <param name="page">The page index, optionally counted from the end.</param>
        /// <param name="leaveOpen">Whether to leave <paramref name="pdfStream"/> open after it has been read.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">Rendering options.</param>
        /// <param name="priority">A suggested priority or a custom integer cast to <see cref="RequestPriority"/>.</param>
        /// <param name="cancellationToken">Cancels reading or rendering the request.</param>
        Task<SKBitmap> ToImageAsync(Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, RenderOptions options = default, RequestPriority priority = RequestPriority.Default, CancellationToken cancellationToken = default);

        // The range overload requires a Range argument.
#pragma warning disable RS0026
        /// <summary>Renders a page range.</summary>
        IAsyncEnumerable<SKBitmap> ToImagesAsync(Stream pdfStream, Range pages, bool leaveOpen = false, string? password = null, RenderOptions options = default, RequestPriority priority = RequestPriority.Default, CancellationToken cancellationToken = default);

        /// <summary>Renders all pages or the selected zero-based indices in the requested order.</summary>
        IAsyncEnumerable<SKBitmap> ToImagesAsync(Stream pdfStream, IEnumerable<int>? pages = null, bool leaveOpen = false, string? password = null, RenderOptions options = default, RequestPriority priority = RequestPriority.Default, CancellationToken cancellationToken = default);

#pragma warning restore RS0026

        /// <summary>Gets the number of pages in the PDF.</summary>
        Task<int> GetPageCountAsync(Stream pdfStream, bool leaveOpen = false, string? password = null, RequestPriority priority = RequestPriority.Default, CancellationToken cancellationToken = default);

        /// <summary>Gets the selected page's width and height in PDF points (72 points per inch).</summary>
        Task<SizeF> GetPageSizeAsync(Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, RequestPriority priority = RequestPriority.Default, CancellationToken cancellationToken = default);

        /// <summary>Gets a read-only list of page dimensions in PDF points, in document order.</summary>
        Task<IReadOnlyList<SizeF>> GetPageSizesAsync(Stream pdfStream, bool leaveOpen = false, string? password = null, RequestPriority priority = RequestPriority.Default, CancellationToken cancellationToken = default);

        /// <summary>Starts workers up to the effective pool capacity without loading a PDF.</summary>
        /// <remarks>Each slot counts once per call. Workers can expire while other workers are starting.</remarks>
        Task WarmupAsync(CancellationToken cancellationToken = default);

        /// <summary>Renders and encodes one page, then writes the image to the destination stream.</summary>
        /// <param name="pdfStream">The PDF to render.</param>
        /// <param name="destination">A separate writable stream. The processor leaves this stream open.</param>
        /// <param name="format">The image format.</param>
        /// <param name="page">The page index, optionally counted from the end.</param>
        /// <param name="leaveOpen">Whether to leave <paramref name="pdfStream"/> open after reading it.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">Rendering options.</param>
        /// <param name="encodingOptions">Format-specific encoding options.</param>
        /// <param name="priority">A suggested priority or a custom integer cast to <see cref="RequestPriority"/>.</param>
        /// <param name="cancellationToken">Cancels rendering, encoding, or copying the encoded image.</param>
        Task EncodeAsync(Stream pdfStream, Stream destination, ImageEncodingFormat format, Index page = default,
            bool leaveOpen = false, string? password = null, RenderOptions options = default,
            ImageEncodingOptions? encodingOptions = null, RequestPriority priority = RequestPriority.Default, CancellationToken cancellationToken = default);
    }

    /// <summary>Extends parallel PDF processing with ordered multi-page encoding.</summary>
    public interface IParallelPdfEncoder : IParallelPdfProcessor
    {
#pragma warning disable RS0026 // The range overload requires a Range argument.
        /// <summary>Renders and encodes the selected pages in workers and writes each image to its own destination.</summary>
        /// <param name="pdfStream">The PDF to render.</param>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="format">The image format.</param>
        /// <param name="pages">The range of zero-based page indices, optionally counted from the end.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership of the PDF stream.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="encodingOptions">Format-specific encoding options.</param>
        /// <param name="priority">A suggested priority or a custom integer cast to <see cref="RequestPriority"/>.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The factory is called in the requested order. The first failure stops the request and previously written data remains in the destinations.</remarks>
        Task EncodePagesAsync(Stream pdfStream, Func<PdfPageOutputContext, Stream> outputStreamFactory, ImageEncodingFormat format,
            Range pages, bool leaveOpen = false, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, ImageEncodingOptions? encodingOptions = null,
            RequestPriority priority = RequestPriority.Default, CancellationToken cancellationToken = default);

        /// <summary>Renders and encodes the selected pages in workers and writes each image to its own destination.</summary>
        /// <param name="pdfStream">The PDF to render.</param>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="format">The image format.</param>
        /// <param name="pages">Zero-based page indices in output order, or <see langword="null"/> for all pages.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership of the PDF stream.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="encodingOptions">Format-specific encoding options.</param>
        /// <param name="priority">A suggested priority or a custom integer cast to <see cref="RequestPriority"/>.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The factory is called in the requested order. The first failure stops the request and previously written data remains in the destinations.</remarks>
        Task EncodePagesAsync(Stream pdfStream, Func<PdfPageOutputContext, Stream> outputStreamFactory, ImageEncodingFormat format,
            IEnumerable<int>? pages = null, bool leaveOpen = false, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, ImageEncodingOptions? encodingOptions = null,
            RequestPriority priority = RequestPriority.Default, CancellationToken cancellationToken = default);
#pragma warning restore RS0026
    }
}
