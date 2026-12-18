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
        /// <param name="cancellationToken">Cancels reading or rendering the request.</param>
        Task<SKBitmap> ToImageAsync(Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default);

        // The required leading integer separates these overloads from the existing stream-first API.
#pragma warning disable RS0026
        /// <summary>Renders one page with the specified <see cref="RequestPriority"/> value.</summary>
        Task<SKBitmap> ToImageAsync(int priority, Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            priority == 0 ? ToImageAsync(pdfStream, page, leaveOpen, password, options, cancellationToken) : throw new NotSupportedException("This processor implementation does not support request priorities.");

        /// <summary>Renders every page.</summary>
        IAsyncEnumerable<SKBitmap> ToImagesAsync(Stream pdfStream, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default);

        /// <summary>Renders a page range.</summary>
        IAsyncEnumerable<SKBitmap> ToImagesAsync(Stream pdfStream, Range pages, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default);

        /// <summary>Renders selected pages in the requested order.</summary>
        IAsyncEnumerable<SKBitmap> ToImagesAsync(Stream pdfStream, IEnumerable<int> pages, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default);

        /// <summary>Renders every page with the specified <see cref="RequestPriority"/> value.</summary>
        IAsyncEnumerable<SKBitmap> ToImagesAsync(int priority, Stream pdfStream, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            priority == 0 ? ToImagesAsync(pdfStream, leaveOpen, password, options, cancellationToken) : throw new NotSupportedException("This processor implementation does not support request priorities.");

        /// <summary>Renders a page range with the specified <see cref="RequestPriority"/> value.</summary>
        IAsyncEnumerable<SKBitmap> ToImagesAsync(int priority, Stream pdfStream, Range pages, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            priority == 0 ? ToImagesAsync(pdfStream, pages, leaveOpen, password, options, cancellationToken) : throw new NotSupportedException("This processor implementation does not support request priorities.");

        /// <summary>Renders selected pages in order with the specified <see cref="RequestPriority"/> value.</summary>
        IAsyncEnumerable<SKBitmap> ToImagesAsync(int priority, Stream pdfStream, IEnumerable<int> pages, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            priority == 0 ? ToImagesAsync(pdfStream, pages, leaveOpen, password, options, cancellationToken) : throw new NotSupportedException("This processor implementation does not support request priorities.");

#pragma warning restore RS0026

        /// <summary>Gets the number of pages in the PDF.</summary>
        Task<int> GetPageCountAsync(Stream pdfStream, bool leaveOpen = false, string? password = null, int priority = 0, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("This processor implementation does not support page metadata.");

        /// <summary>Gets the selected page's width and height in PDF points (72 points per inch).</summary>
        Task<SizeF> GetPageSizeAsync(Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, int priority = 0, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("This processor implementation does not support page metadata.");

        /// <summary>Gets a read-only list of page dimensions in PDF points, in document order.</summary>
        Task<IReadOnlyList<SizeF>> GetPageSizesAsync(Stream pdfStream, bool leaveOpen = false, string? password = null, int priority = 0, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("This processor implementation does not support page metadata.");

        /// <summary>Starts workers up to the effective pool capacity without loading a PDF.</summary>
        /// <remarks>Each slot counts once per call. Workers can expire while other workers are starting.</remarks>
        Task WarmupAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("This processor implementation does not support warmup.");

        /// <summary>Renders and encodes one page, then writes the image to the destination stream.</summary>
        /// <param name="destination">A separate writable stream. The processor leaves this stream open.</param>
        /// <param name="pdfStream">The PDF to render.</param>
        /// <param name="format">The image format.</param>
        /// <param name="page">The page index, optionally counted from the end.</param>
        /// <param name="leaveOpen">Whether to leave <paramref name="pdfStream"/> open after reading it.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="renderOptions">Rendering options.</param>
        /// <param name="encodingOptions">Format-specific encoding options.</param>
        /// <param name="priority">The integral <see cref="RequestPriority"/> value.</param>
        /// <param name="cancellationToken">Cancels rendering, encoding, or copying the encoded image.</param>
        Task EncodeAsync(Stream destination, Stream pdfStream, ImageEncodingFormat format, Index page = default,
            bool leaveOpen = false, string? password = null, RenderOptions renderOptions = default,
            ImageEncodingOptions? encodingOptions = null, int priority = 0, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("This processor implementation does not support image encoding.");
    }
}