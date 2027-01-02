using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

#pragma warning disable RS0026 // Required input and destination types distinguish these overloads.

namespace PDFtoImage
{
#pragma warning disable IDE0079
#pragma warning disable CA1510
#pragma warning restore IDE0079
    public static partial class Conversion
    {
        /// <summary>
        /// Returns the page count of a given PDF.
        /// </summary>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <returns>The page count of the given PDF.</returns>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static int GetPageCount(string pdfAsBase64String, string? password = null)
        {
            if (pdfAsBase64String == null)
                throw new ArgumentNullException(nameof(pdfAsBase64String));

            return GetPageCount(Convert.FromBase64String(pdfAsBase64String), password);
        }

        /// <summary>
        /// Returns the sizes of all PDF pages.
        /// </summary>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <returns>The page sizes containing width and height.</returns>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static IList<SizeF> GetPageSizes(string pdfAsBase64String, string? password = null)
        {
            if (pdfAsBase64String == null)
                throw new ArgumentNullException(nameof(pdfAsBase64String));

            return GetPageSizes(Convert.FromBase64String(pdfAsBase64String), password);
        }

        /// <summary>
        /// Renders all pages of a given PDF into images.
        /// </summary>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <returns>The rendered PDF pages as images.</returns>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static IEnumerable<SKBitmap> ToImages(string pdfAsBase64String, string? password = null, RenderOptions options = default)
        {
            if (pdfAsBase64String == null)
                throw new ArgumentNullException(nameof(pdfAsBase64String));

            foreach (var image in ToImages(Convert.FromBase64String(pdfAsBase64String), password, options))
            {
                yield return image;
            }
        }

        /// <summary>
        /// Renders all pages of a given PDF into images.
        /// </summary>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="pages">The specific pages to be converted.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <returns>The rendered PDF pages as images.</returns>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static IEnumerable<SKBitmap> ToImages(string pdfAsBase64String, IEnumerable<int> pages, string? password = null, RenderOptions options = default)
        {
            if (pdfAsBase64String == null)
                throw new ArgumentNullException(nameof(pdfAsBase64String));

            foreach (var image in ToImages(Convert.FromBase64String(pdfAsBase64String), pages, password, options))
            {
                yield return image;
            }
        }

        /// <summary>
        /// Returns the PDF page size for a given page number.
        /// </summary>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="page">The specific page to query the size for.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <returns>The page size containing width and height.</returns>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static SizeF GetPageSize(string pdfAsBase64String, Index page = default, string? password = null)
        {
            if (pdfAsBase64String == null)
                throw new ArgumentNullException(nameof(pdfAsBase64String));

            return GetPageSize(Convert.FromBase64String(pdfAsBase64String), page, password);
        }

        /// <summary>
        /// Renders a single page of a given PDF and saves it as a JPEG.
        /// </summary>
        /// <param name="imageFilename">The output image file path.</param>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="page">The specific page to be converted.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static void SaveJpeg(string imageFilename, string pdfAsBase64String, Index page = default, string? password = null, RenderOptions options = default, int quality = 100)
        {
            SaveImpl(imageFilename, SKEncodedImageFormat.Jpeg, pdfAsBase64String, page, password, options, quality);
        }

        /// <summary>
        /// Renders a single page of a given PDF and saves it as a JPEG.
        /// </summary>
        /// <param name="imageStream">The output image stream.</param>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="page">The specific page to be converted.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static void SaveJpeg(Stream imageStream, string pdfAsBase64String, Index page = default, string? password = null, RenderOptions options = default, int quality = 100)
        {
            SaveImpl(imageStream, SKEncodedImageFormat.Jpeg, pdfAsBase64String, page, password, options, quality);
        }

        /// <summary>
        /// Renders a single page of a given PDF and saves it as a PNG.
        /// </summary>
        /// <param name="imageFilename">The output image file path.</param>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="page">The specific page to be converted.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static void SavePng(string imageFilename, string pdfAsBase64String, Index page = default, string? password = null, RenderOptions options = default)
        {
            SaveImpl(imageFilename, SKEncodedImageFormat.Png, pdfAsBase64String, page, password, options);
        }

        /// <summary>
        /// Renders a single page of a given PDF and saves it as a PNG.
        /// </summary>
        /// <param name="imageStream">The output image stream.</param>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="page">The specific page to be converted.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static void SavePng(Stream imageStream, string pdfAsBase64String, Index page = default, string? password = null, RenderOptions options = default)
        {
            SaveImpl(imageStream, SKEncodedImageFormat.Png, pdfAsBase64String, page, password, options);
        }

        /// <summary>
        /// Renders a single page of a given PDF and saves it as WebP.
        /// </summary>
        /// <param name="imageFilename">The output image file path.</param>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="page">The specific page to be converted.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static void SaveWebp(string imageFilename, string pdfAsBase64String, Index page = default, string? password = null, RenderOptions options = default, int quality = 100)
        {
            SaveImpl(imageFilename, SKEncodedImageFormat.Webp, pdfAsBase64String, page, password, options, quality);
        }

        /// <summary>
        /// Renders a single page of a given PDF and saves it as WebP.
        /// </summary>
        /// <param name="imageStream">The output image stream.</param>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="page">The specific page to be converted.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static void SaveWebp(Stream imageStream, string pdfAsBase64String, Index page = default, string? password = null, RenderOptions options = default, int quality = 100)
        {
            SaveImpl(imageStream, SKEncodedImageFormat.Webp, pdfAsBase64String, page, password, options, quality);
        }

        /// <summary>
        /// Renders a single page of a given PDF into an image.
        /// </summary>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="page">The specific page to be converted.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <returns>The converted PDF page as an image.</returns>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static SKBitmap ToImage(string pdfAsBase64String, Index page = default, string? password = null, RenderOptions options = default)
        {
            if (pdfAsBase64String == null)
                throw new ArgumentNullException(nameof(pdfAsBase64String));

            return ToImage(Convert.FromBase64String(pdfAsBase64String), page, password, options);
        }

        /// <summary>
        /// Renders a range of pages of a given PDF into images.
        /// </summary>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="pages">The specific pages to be converted.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <returns>The rendered PDF pages as images.</returns>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static IEnumerable<SKBitmap> ToImages(string pdfAsBase64String, Range pages, string? password = null, RenderOptions options = default)
        {
            if (pdfAsBase64String == null)
                throw new ArgumentNullException(nameof(pdfAsBase64String));

            foreach (var image in ToImages(Convert.FromBase64String(pdfAsBase64String), pages, password, options))
            {
                yield return image;
            }
        }

        /// <summary>
        /// Renders a range of pages of a given PDF into images.
        /// </summary>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="pages">The specific pages to be converted.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <param name="cancellationToken">The cancellation token to cancel the conversion. Please note that an ongoing rendering cannot be cancelled (the next page will not be rendered though).</param>
        /// <returns>The rendered PDF pages as images.</returns>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static async IAsyncEnumerable<SKBitmap> ToImagesAsync(string pdfAsBase64String, Range pages, string? password = null, RenderOptions options = default, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (pdfAsBase64String == null)
                throw new ArgumentNullException(nameof(pdfAsBase64String));

            cancellationToken.ThrowIfCancellationRequested();

            await foreach (var image in ToImagesAsync(Convert.FromBase64String(pdfAsBase64String), pages, password, options, cancellationToken).ConfigureAwait(false))
            {
                yield return image;
            }
        }

        /// <summary>
        /// Renders a range of pages of a given PDF into images.
        /// </summary>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="pages">The specific pages to be converted.</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <param name="cancellationToken">The cancellation token to cancel the conversion. Please note that an ongoing rendering cannot be cancelled (the next page will not be rendered though).</param>
        /// <returns>The rendered PDF pages as images.</returns>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static async IAsyncEnumerable<SKBitmap> ToImagesAsync(string pdfAsBase64String, IEnumerable<int> pages, string? password = null, RenderOptions options = default, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (pdfAsBase64String == null)
                throw new ArgumentNullException(nameof(pdfAsBase64String));

            cancellationToken.ThrowIfCancellationRequested();

            await foreach (var image in ToImagesAsync(Convert.FromBase64String(pdfAsBase64String), pages, password, options, cancellationToken).ConfigureAwait(false))
            {
                yield return image;
            }
        }

        /// <summary>
        /// Renders all pages of a given PDF into images.
        /// </summary>
        /// <param name="pdfAsBase64String">The PDF encoded as Base64.</param>
        /// <param name="cancellationToken">The cancellation token to cancel the conversion. Please note that an ongoing rendering cannot be cancelled (the next page will not be rendered though).</param>
        /// <param name="password">The password for opening the PDF. Use <see langword="null"/> if no password is needed.</param>
        /// <param name="options">Additional options for PDF rendering.</param>
        /// <returns>The rendered PDF pages as images.</returns>
        [Obsolete("Decode the PDF with Convert.FromBase64String and use the byte[] overload.")]
        public static async IAsyncEnumerable<SKBitmap> ToImagesAsync(string pdfAsBase64String, string? password = null, RenderOptions options = default, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (pdfAsBase64String == null)
                throw new ArgumentNullException(nameof(pdfAsBase64String));

            cancellationToken.ThrowIfCancellationRequested();

            await foreach (var image in ToImagesAsync(Convert.FromBase64String(pdfAsBase64String), password, options, cancellationToken).ConfigureAwait(false))
            {
                yield return image;
            }
        }

        internal static void SaveImpl(string imageFilename, SKEncodedImageFormat format, string pdfAsBase64String, Index page = default, string? password = null, RenderOptions options = default, int quality = 100)
        {
            if (imageFilename == null)
                throw new ArgumentNullException(nameof(imageFilename));

            PdfDocument.ValidateQuality(quality);
            using var fileStream = new FileStream(imageFilename, FileMode.Create, FileAccess.Write);
            SaveImpl(fileStream, format, pdfAsBase64String, page, password, options, quality);
        }

        internal static void SaveImpl(Stream imageStream, SKEncodedImageFormat format, string pdfAsBase64String, Index page = default, string? password = null, RenderOptions options = default, int quality = 100)
        {
            if (imageStream == null)
                throw new ArgumentNullException(nameof(imageStream));

            PdfDocument.ValidateQuality(quality);
            if (pdfAsBase64String == null)
                throw new ArgumentNullException(nameof(pdfAsBase64String));

            using var bitmap = ToImage(Convert.FromBase64String(pdfAsBase64String), page, password, options);
            PdfDocument.EncodeImage(bitmap, imageStream, format, quality);
        }
    }
}
