using PDFtoImage.Internals;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

#pragma warning disable RS0026 // Required source and destination types and ranges distinguish these overloads.

namespace PDFtoImage
{
    public static partial class Conversion
    {
        /// <summary>Renders and saves one page as JPEG.</summary>
        /// <param name="imageFilename">The path to the output file.</param>
        /// <param name="pdfStream">The readable, seekable stream containing the PDF.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership of the PDF stream.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        public static Task SaveJpegAsync(string imageFilename, Stream pdfStream, Index page = default,
            bool leaveOpen = false, string? password = null, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithStreamDocumentAsync(pdfStream, leaveOpen, password, quality,
                document => document.SavePageAsync(imageFilename, SKEncodedImageFormat.Jpeg, page, options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves one page as JPEG.</summary>
        /// <param name="imageStream">A separate writable destination stream. The stream stays open.</param>
        /// <param name="pdfStream">The readable, seekable stream containing the PDF.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership of the PDF stream.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        public static Task SaveJpegAsync(Stream imageStream, Stream pdfStream, Index page = default,
            bool leaveOpen = false, string? password = null, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithStreamDocumentAsync(pdfStream, leaveOpen, password, quality,
                document => document.SavePageAsync(imageStream, SKEncodedImageFormat.Jpeg, page, options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves one page as JPEG.</summary>
        /// <param name="imageFilename">The path to the output file.</param>
        /// <param name="pdfBytes">The PDF bytes. Keep them valid and unchanged until the task completes.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        public static Task SaveJpegAsync(string imageFilename, ReadOnlyMemory<byte> pdfBytes, Index page = default,
            string? password = null, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithMemoryDocumentAsync(pdfBytes, password, quality,
                document => document.SavePageAsync(imageFilename, SKEncodedImageFormat.Jpeg, page, options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves one page as JPEG.</summary>
        /// <param name="imageStream">A separate writable destination stream. The stream stays open.</param>
        /// <param name="pdfBytes">The PDF bytes. Keep them valid and unchanged until the task completes.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        public static Task SaveJpegAsync(Stream imageStream, ReadOnlyMemory<byte> pdfBytes, Index page = default,
            string? password = null, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithMemoryDocumentAsync(pdfBytes, password, quality,
                document => document.SavePageAsync(imageStream, SKEncodedImageFormat.Jpeg, page, options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves the selected pages as JPEG in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pdfStream">The readable, seekable stream containing the PDF.</param>
        /// <param name="pages">The range of zero-based page indices, optionally counted from the end.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership of the PDF stream.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public static Task SaveJpegsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, Stream pdfStream,
            Range pages, bool leaveOpen = false, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithStreamDocumentAsync(pdfStream, leaveOpen, password, quality,
                document => document.SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Jpeg, pages, null, leaveOutputOpen,
                    options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves the selected pages as JPEG in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pdfStream">The readable, seekable stream containing the PDF.</param>
        /// <param name="pages">Zero-based page indices, or <see langword="null"/> for all pages.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership of the PDF stream.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public static Task SaveJpegsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, Stream pdfStream,
            IEnumerable<int>? pages = null, bool leaveOpen = false, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithStreamDocumentAsync(pdfStream, leaveOpen, password, quality,
                document => document.SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Jpeg, null, pages, leaveOutputOpen,
                    options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves the selected pages as JPEG in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pdfBytes">The PDF bytes. Keep them valid and unchanged until the task completes.</param>
        /// <param name="pages">The range of zero-based page indices, optionally counted from the end.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public static Task SaveJpegsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, ReadOnlyMemory<byte> pdfBytes,
            Range pages, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithMemoryDocumentAsync(pdfBytes, password, quality,
                document => document.SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Jpeg, pages, null, leaveOutputOpen,
                    options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves the selected pages as JPEG in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pdfBytes">The PDF bytes. Keep them valid and unchanged until the task completes.</param>
        /// <param name="pages">Zero-based page indices, or <see langword="null"/> for all pages.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public static Task SaveJpegsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, ReadOnlyMemory<byte> pdfBytes,
            IEnumerable<int>? pages = null, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithMemoryDocumentAsync(pdfBytes, password, quality,
                document => document.SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Jpeg, null, pages, leaveOutputOpen,
                    options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves one page as WEBP.</summary>
        /// <param name="imageFilename">The path to the output file.</param>
        /// <param name="pdfStream">The readable, seekable stream containing the PDF.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership of the PDF stream.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        public static Task SaveWebpAsync(string imageFilename, Stream pdfStream, Index page = default,
            bool leaveOpen = false, string? password = null, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithStreamDocumentAsync(pdfStream, leaveOpen, password, quality,
                document => document.SavePageAsync(imageFilename, SKEncodedImageFormat.Webp, page, options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves one page as WEBP.</summary>
        /// <param name="imageStream">A separate writable destination stream. The stream stays open.</param>
        /// <param name="pdfStream">The readable, seekable stream containing the PDF.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership of the PDF stream.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        public static Task SaveWebpAsync(Stream imageStream, Stream pdfStream, Index page = default,
            bool leaveOpen = false, string? password = null, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithStreamDocumentAsync(pdfStream, leaveOpen, password, quality,
                document => document.SavePageAsync(imageStream, SKEncodedImageFormat.Webp, page, options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves one page as WEBP.</summary>
        /// <param name="imageFilename">The path to the output file.</param>
        /// <param name="pdfBytes">The PDF bytes. Keep them valid and unchanged until the task completes.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        public static Task SaveWebpAsync(string imageFilename, ReadOnlyMemory<byte> pdfBytes, Index page = default,
            string? password = null, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithMemoryDocumentAsync(pdfBytes, password, quality,
                document => document.SavePageAsync(imageFilename, SKEncodedImageFormat.Webp, page, options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves one page as WEBP.</summary>
        /// <param name="imageStream">A separate writable destination stream. The stream stays open.</param>
        /// <param name="pdfBytes">The PDF bytes. Keep them valid and unchanged until the task completes.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        public static Task SaveWebpAsync(Stream imageStream, ReadOnlyMemory<byte> pdfBytes, Index page = default,
            string? password = null, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithMemoryDocumentAsync(pdfBytes, password, quality,
                document => document.SavePageAsync(imageStream, SKEncodedImageFormat.Webp, page, options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves the selected pages as WEBP in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pdfStream">The readable, seekable stream containing the PDF.</param>
        /// <param name="pages">The range of zero-based page indices, optionally counted from the end.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership of the PDF stream.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public static Task SaveWebpsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, Stream pdfStream,
            Range pages, bool leaveOpen = false, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithStreamDocumentAsync(pdfStream, leaveOpen, password, quality,
                document => document.SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Webp, pages, null, leaveOutputOpen,
                    options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves the selected pages as WEBP in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pdfStream">The readable, seekable stream containing the PDF.</param>
        /// <param name="pages">Zero-based page indices, or <see langword="null"/> for all pages.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership of the PDF stream.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public static Task SaveWebpsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, Stream pdfStream,
            IEnumerable<int>? pages = null, bool leaveOpen = false, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithStreamDocumentAsync(pdfStream, leaveOpen, password, quality,
                document => document.SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Webp, null, pages, leaveOutputOpen,
                    options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves the selected pages as WEBP in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pdfBytes">The PDF bytes. Keep them valid and unchanged until the task completes.</param>
        /// <param name="pages">The range of zero-based page indices, optionally counted from the end.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public static Task SaveWebpsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, ReadOnlyMemory<byte> pdfBytes,
            Range pages, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithMemoryDocumentAsync(pdfBytes, password, quality,
                document => document.SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Webp, pages, null, leaveOutputOpen,
                    options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves the selected pages as WEBP in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pdfBytes">The PDF bytes. Keep them valid and unchanged until the task completes.</param>
        /// <param name="pages">Zero-based page indices, or <see langword="null"/> for all pages.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public static Task SaveWebpsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, ReadOnlyMemory<byte> pdfBytes,
            IEnumerable<int>? pages = null, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            WithMemoryDocumentAsync(pdfBytes, password, quality,
                document => document.SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Webp, null, pages, leaveOutputOpen,
                    options, quality, cancellationToken), cancellationToken);

        /// <summary>Renders and saves one page as PNG.</summary>
        /// <param name="imageFilename">The path to the output file.</param>
        /// <param name="pdfStream">The readable, seekable stream containing the PDF.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership of the PDF stream.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        public static Task SavePngAsync(string imageFilename, Stream pdfStream, Index page = default,
            bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            WithStreamDocumentAsync(pdfStream, leaveOpen, password, 100,
                document => document.SavePageAsync(imageFilename, SKEncodedImageFormat.Png, page, options, 100, cancellationToken), cancellationToken);

        /// <summary>Renders and saves one page as PNG.</summary>
        /// <param name="imageStream">A separate writable destination stream. The stream stays open.</param>
        /// <param name="pdfStream">The readable, seekable stream containing the PDF.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership of the PDF stream.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        public static Task SavePngAsync(Stream imageStream, Stream pdfStream, Index page = default,
            bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            WithStreamDocumentAsync(pdfStream, leaveOpen, password, 100,
                document => document.SavePageAsync(imageStream, SKEncodedImageFormat.Png, page, options, 100, cancellationToken), cancellationToken);

        /// <summary>Renders and saves one page as PNG.</summary>
        /// <param name="imageFilename">The path to the output file.</param>
        /// <param name="pdfBytes">The PDF bytes. Keep them valid and unchanged until the task completes.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        public static Task SavePngAsync(string imageFilename, ReadOnlyMemory<byte> pdfBytes, Index page = default,
            string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            WithMemoryDocumentAsync(pdfBytes, password, 100,
                document => document.SavePageAsync(imageFilename, SKEncodedImageFormat.Png, page, options, 100, cancellationToken), cancellationToken);

        /// <summary>Renders and saves one page as PNG.</summary>
        /// <param name="imageStream">A separate writable destination stream. The stream stays open.</param>
        /// <param name="pdfBytes">The PDF bytes. Keep them valid and unchanged until the task completes.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        public static Task SavePngAsync(Stream imageStream, ReadOnlyMemory<byte> pdfBytes, Index page = default,
            string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            WithMemoryDocumentAsync(pdfBytes, password, 100,
                document => document.SavePageAsync(imageStream, SKEncodedImageFormat.Png, page, options, 100, cancellationToken), cancellationToken);

        /// <summary>Renders and saves the selected pages as PNG in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pdfStream">The readable, seekable stream containing the PDF.</param>
        /// <param name="pages">The range of zero-based page indices, optionally counted from the end.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership of the PDF stream.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public static Task SavePngsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, Stream pdfStream,
            Range pages, bool leaveOpen = false, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, CancellationToken cancellationToken = default) =>
            WithStreamDocumentAsync(pdfStream, leaveOpen, password, 100,
                document => document.SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Png, pages, null, leaveOutputOpen,
                    options, 100, cancellationToken), cancellationToken);

        /// <summary>Renders and saves the selected pages as PNG in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pdfStream">The readable, seekable stream containing the PDF.</param>
        /// <param name="pages">Zero-based page indices, or <see langword="null"/> for all pages.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership of the PDF stream.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public static Task SavePngsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, Stream pdfStream,
            IEnumerable<int>? pages = null, bool leaveOpen = false, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, CancellationToken cancellationToken = default) =>
            WithStreamDocumentAsync(pdfStream, leaveOpen, password, 100,
                document => document.SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Png, null, pages, leaveOutputOpen,
                    options, 100, cancellationToken), cancellationToken);

        /// <summary>Renders and saves the selected pages as PNG in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pdfBytes">The PDF bytes. Keep them valid and unchanged until the task completes.</param>
        /// <param name="pages">The range of zero-based page indices, optionally counted from the end.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public static Task SavePngsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, ReadOnlyMemory<byte> pdfBytes,
            Range pages, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, CancellationToken cancellationToken = default) =>
            WithMemoryDocumentAsync(pdfBytes, password, 100,
                document => document.SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Png, pages, null, leaveOutputOpen,
                    options, 100, cancellationToken), cancellationToken);

        /// <summary>Renders and saves the selected pages as PNG in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pdfBytes">The PDF bytes. Keep them valid and unchanged until the task completes.</param>
        /// <param name="pages">Zero-based page indices, or <see langword="null"/> for all pages.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public static Task SavePngsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, ReadOnlyMemory<byte> pdfBytes,
            IEnumerable<int>? pages = null, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, CancellationToken cancellationToken = default) =>
            WithMemoryDocumentAsync(pdfBytes, password, 100,
                document => document.SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Png, null, pages, leaveOutputOpen,
                    options, 100, cancellationToken), cancellationToken);

        private static async Task WithStreamDocumentAsync(Stream pdfStream, bool leaveOpen, string? password, int quality,
            Func<PdfDocument, Task> save, CancellationToken cancellationToken)
        {
            if (pdfStream == null)
                throw new ArgumentNullException(nameof(pdfStream));

            Exception? failure = null;
            try
            {
                PdfDocument.ValidateQuality(quality);
                var document = await PdfDocument.OpenAsync(pdfStream, leaveOpen: true, password, cancellationToken).ConfigureAwait(false);
                await using var lifetime = document.ConfigureAwait(false);
                await save(document).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                failure = exception;
                throw;
            }
            finally
            {
                if (!leaveOpen)
                    await StreamLifetime.DisposeAfterOperationAsync(pdfStream, failure).ConfigureAwait(false);
            }
        }

        private static async Task WithMemoryDocumentAsync(ReadOnlyMemory<byte> pdfBytes, string? password, int quality,
            Func<PdfDocument, Task> save, CancellationToken cancellationToken)
        {
            PdfDocument.ValidateQuality(quality);
            var document = await PdfDocument.OpenAsync(pdfBytes, password, cancellationToken).ConfigureAwait(false);
            await using var lifetime = document.ConfigureAwait(false);
            await save(document).ConfigureAwait(false);
        }
    }
}
