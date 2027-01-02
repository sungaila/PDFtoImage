using PDFtoImage.Internals;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

#pragma warning disable RS0026 // Required input and destination types distinguish these overloads.

namespace PDFtoImage
{
#if NET8_0_OR_GREATER
#pragma warning disable IDE0079
#pragma warning disable CA1510 // Use ArgumentNullException throw helper
#pragma warning restore IDE0079
#endif
    public static partial class Conversion
    {
        /// <summary>
        /// Returns the page count of a given PDF.
        /// </summary>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <returns>The page count of the given PDF.</returns>
        public static int GetPageCount(Stream pdfStream, bool leaveOpen = false, string? password = null)
        {
            using var document = PdfDocument.Open(pdfStream, leaveOpen, password);
            return document.PageCount;
        }

        /// <summary>
        /// Returns the sizes of all PDF pages.
        /// </summary>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <returns>The page sizes containing width and height.</returns>
        public static IList<SizeF> GetPageSizes(Stream pdfStream, bool leaveOpen = false, string? password = null)
        {
            using var document = PdfDocument.Open(pdfStream, leaveOpen, password);
            return document.GetPageSizesSnapshot(cache: false);
        }

        /// <summary>
        /// Renders all pages of a given PDF into images.
        /// </summary>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <returns>The rendered PDF pages as images.</returns>
        public static IEnumerable<SKBitmap> ToImages(Stream pdfStream, bool leaveOpen = false, string? password = null, RenderOptions options = default)
        {
            using var document = PdfDocument.Open(pdfStream, leaveOpen, password);
            foreach (var bitmap in document.ToImages(options: options))
                yield return bitmap;
        }

        /// <summary>
        /// Renders a selection of pages of a given PDF into images.
        /// </summary>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="pages">The specific pages to be converted.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <returns>The rendered PDF pages as images.</returns>
        public static IEnumerable<SKBitmap> ToImages(Stream pdfStream, IEnumerable<int> pages, bool leaveOpen = false, string? password = null, RenderOptions options = default)
        {
            if (pdfStream == null)
                throw new ArgumentNullException(nameof(pdfStream));

            if (pages == null)
                throw new ArgumentNullException(nameof(pages));

            using var ownedStream = leaveOpen ? null : pdfStream;
            var selection = pages.ToArray();
            using var document = PdfDocument.Open(pdfStream, leaveOpen: true, password);
            foreach (var bitmap in document.ToImages(selection, options))
                yield return bitmap;
        }

        /// <summary>
        /// Renders a single page of a given PDF and saves it as a JPEG.
        /// </summary>
        /// <param name="imageFilename">The output image file path.</param>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="page">The specific page to be converted.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        public static void SaveJpeg(string imageFilename, Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, RenderOptions options = default, int quality = 100)
        {
            SaveImpl(imageFilename, SKEncodedImageFormat.Jpeg, pdfStream, page, leaveOpen, password, options, quality);
        }

        /// <summary>
        /// Renders a single page of a given PDF and saves it as a JPEG.
        /// </summary>
        /// <param name="imageStream">The output image stream.</param>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="page">The specific page to be converted.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        public static void SaveJpeg(Stream imageStream, Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, RenderOptions options = default, int quality = 100)
        {
            SaveImpl(imageStream, SKEncodedImageFormat.Jpeg, pdfStream, page, leaveOpen, password, options, quality);
        }

        /// <summary>
        /// Renders a single page of a given PDF and saves it as a PNG.
        /// </summary>
        /// <param name="imageFilename">The output image file path.</param>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="page">The specific page to be converted.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        public static void SavePng(string imageFilename, Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, RenderOptions options = default)
        {
            SaveImpl(imageFilename, SKEncodedImageFormat.Png, pdfStream, page, leaveOpen, password, options);
        }

        /// <summary>
        /// Renders a single page of a given PDF and saves it as a PNG.
        /// </summary>
        /// <param name="imageStream">The output image stream.</param>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="page">The specific page to be converted.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        public static void SavePng(Stream imageStream, Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, RenderOptions options = default)
        {
            SaveImpl(imageStream, SKEncodedImageFormat.Png, pdfStream, page, leaveOpen, password, options);
        }

        /// <summary>
        /// Renders a single page of a given PDF and saves it as WebP.
        /// </summary>
        /// <param name="imageFilename">The output image file path.</param>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="page">The specific page to be converted.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        public static void SaveWebp(string imageFilename, Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, RenderOptions options = default, int quality = 100)
        {
            SaveImpl(imageFilename, SKEncodedImageFormat.Webp, pdfStream, page, leaveOpen, password, options, quality);
        }

        /// <summary>
        /// Renders a single page of a given PDF and saves it as WebP.
        /// </summary>
        /// <param name="imageStream">The output image stream.</param>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="page">The specific page to be converted.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        public static void SaveWebp(Stream imageStream, Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, RenderOptions options = default, int quality = 100)
        {
            SaveImpl(imageStream, SKEncodedImageFormat.Webp, pdfStream, page, leaveOpen, password, options, quality);
        }

        /// <summary>
        /// Returns the PDF page size for a given page number.
        /// </summary>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="page">The specific page to query the size for.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <returns>The page size containing width and height.</returns>
        public static SizeF GetPageSize(Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null)
        {
            using var document = PdfDocument.Open(pdfStream, leaveOpen, password);
            return document.GetPageSize(page);
        }

        /// <summary>
        /// Renders a single page of a given PDF into an image.
        /// </summary>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="page">The specific page to be converted.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <returns>The rendered PDF page as an image.</returns>
        public static SKBitmap ToImage(Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, RenderOptions options = default)
        {
            SKBitmap? bitmap = null;
            try
            {
                using var document = PdfDocument.Open(pdfStream, leaveOpen, password);
                bitmap = document.ToImage(page, options);
                return bitmap;
            }
            catch
            {
                // Ownership reaches the caller only if document cleanup succeeds.
                bitmap?.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Renders a range of pages of a given PDF into images.
        /// </summary>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="pages">The specific pages to be converted.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <returns>The rendered PDF pages as images.</returns>
        public static IEnumerable<SKBitmap> ToImages(Stream pdfStream, Range pages, bool leaveOpen = false, string? password = null, RenderOptions options = default)
        {
            using var document = PdfDocument.Open(pdfStream, leaveOpen, password);
            foreach (var bitmap in document.ToImages(pages, options))
                yield return bitmap;
        }

        /// <summary>
        /// Renders a range of pages of a given PDF into images.
        /// </summary>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="pages">The specific pages to be converted.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <param name="cancellationToken">The cancellation token to cancel the conversion. Please note that an ongoing rendering cannot be cancelled (the next page will not be rendered though).</param>
        /// <returns>The rendered PDF pages as images.</returns>
        public static async IAsyncEnumerable<SKBitmap> ToImagesAsync(Stream pdfStream, Range pages, bool leaveOpen = false, string? password = null, RenderOptions options = default, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (pdfStream == null)
                throw new ArgumentNullException(nameof(pdfStream));

            try
            {
                var document = await PdfDocument.OpenAsync(pdfStream, leaveOpen: true, password, cancellationToken).ConfigureAwait(false);
                await using var lifetime = document.ConfigureAwait(false);
                await foreach (var bitmap in document.ToImagesAsync(pages, options, cancellationToken).ConfigureAwait(false))
                    yield return bitmap;
            }
            finally
            {
                if (!leaveOpen)
                    await StreamLifetime.DisposeAsync(pdfStream).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Renders a selection of pages of a given PDF into images.
        /// </summary>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="pages">The specific pages to be converted.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <param name="cancellationToken">The cancellation token to cancel the conversion. Please note that an ongoing rendering cannot be cancelled (the next page will not be rendered though).</param>
        /// <returns>The rendered PDF pages as images.</returns>
        public static async IAsyncEnumerable<SKBitmap> ToImagesAsync(Stream pdfStream, IEnumerable<int> pages, bool leaveOpen = false, string? password = null, RenderOptions options = default, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (pdfStream == null)
                throw new ArgumentNullException(nameof(pdfStream));

            if (pages == null)
                throw new ArgumentNullException(nameof(pages));

            try
            {
                var selection = SnapshotPages(pages, cancellationToken);
                var document = await PdfDocument.OpenAsync(pdfStream, leaveOpen: true, password, cancellationToken).ConfigureAwait(false);
                await using var lifetime = document.ConfigureAwait(false);
                await foreach (var bitmap in document.ToImagesAsync(selection, options, cancellationToken).ConfigureAwait(false))
                    yield return bitmap;
            }
            finally
            {
                if (!leaveOpen)
                    await StreamLifetime.DisposeAsync(pdfStream).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Renders all pages of a given PDF into images.
        /// </summary>
        /// <param name="pdfStream">The PDF as a stream.</param>
        /// <param name="leaveOpen"><see langword="true"/> to leave the <paramref name="pdfStream"/> open after the PDF document is loaded; otherwise, <see langword="false"/>.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <param name="cancellationToken">The cancellation token to cancel the conversion. Please note that an ongoing rendering cannot be cancelled (the next page will not be rendered though).</param>
        /// <returns>The rendered PDF pages as images.</returns>
        public static async IAsyncEnumerable<SKBitmap> ToImagesAsync(Stream pdfStream, bool leaveOpen = false, string? password = null, RenderOptions options = default, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (pdfStream == null)
                throw new ArgumentNullException(nameof(pdfStream));

            try
            {
                var document = await PdfDocument.OpenAsync(pdfStream, leaveOpen: true, password, cancellationToken).ConfigureAwait(false);
                await using var lifetime = document.ConfigureAwait(false);
                await foreach (var bitmap in document.ToImagesAsync(options: options, cancellationToken: cancellationToken).ConfigureAwait(false))
                    yield return bitmap;
            }
            finally
            {
                if (!leaveOpen)
                    await StreamLifetime.DisposeAsync(pdfStream).ConfigureAwait(false);
            }
        }

        internal static void SaveImpl(string filename, SKEncodedImageFormat format, Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, RenderOptions options = default, int quality = 100)
        {
            if (pdfStream == null)
                throw new ArgumentNullException(nameof(pdfStream));

            using var ownedStream = leaveOpen ? null : pdfStream;
            PdfDocument.ValidateQuality(quality);
            using var fileStream = new FileStream(filename, FileMode.Create, FileAccess.Write);
            SaveImpl(fileStream, format, pdfStream, page, leaveOpen: true, password, options, quality);
        }

        internal static void SaveImpl(Stream stream, SKEncodedImageFormat format, Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, RenderOptions options = default, int quality = 100)
        {
            if (stream == null)
            {
                using var ownedStream = leaveOpen ? null : pdfStream;
                throw new ArgumentNullException(nameof(stream));
            }

            // Preserve input ownership on invalid quality, and close it before writing as before.
            if (quality is < 0 or > 100)
            {
                using var ownedStream = leaveOpen ? null : pdfStream;
                PdfDocument.ValidateQuality(quality);
            }

            using var bitmap = ToImage(pdfStream, page, leaveOpen, password, options);
            PdfDocument.EncodeImage(bitmap, stream, format, quality);
        }

    }
}
