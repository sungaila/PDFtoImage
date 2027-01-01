using PDFtoImage.Internals;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

#pragma warning disable RS0026 // Required destination types and ranges distinguish these overloads.

namespace PDFtoImage
{
    public sealed partial class PdfDocument
    {
        /// <summary>Renders and saves one page as JPEG.</summary>
        /// <param name="imageFilename">The path to the output file.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        public void SaveJpeg(string imageFilename, Index page = default, RenderOptions options = default, int quality = 100) =>
            SavePage(imageFilename, SKEncodedImageFormat.Jpeg, page, options, quality);

        /// <summary>Renders and saves one page as JPEG.</summary>
        /// <param name="imageFilename">The path to the output file.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        /// <param name="cancellationToken">Cancels rendering, encoding or writing at the next available cancellation point.</param>
        public Task SaveJpegAsync(string imageFilename, Index page = default, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            SavePageAsync(imageFilename, SKEncodedImageFormat.Jpeg, page, options, quality, cancellationToken);

        /// <summary>Renders and saves one page as JPEG.</summary>
        /// <param name="imageStream">A separate writable destination stream. The stream stays open.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        public void SaveJpeg(Stream imageStream, Index page = default, RenderOptions options = default, int quality = 100) =>
            SavePage(imageStream, SKEncodedImageFormat.Jpeg, page, options, quality);

        /// <summary>Renders and saves one page as JPEG.</summary>
        /// <param name="imageStream">A separate writable destination stream. The stream stays open.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        /// <param name="cancellationToken">Cancels rendering, encoding or writing at the next available cancellation point.</param>
        public Task SaveJpegAsync(Stream imageStream, Index page = default, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            SavePageAsync(imageStream, SKEncodedImageFormat.Jpeg, page, options, quality, cancellationToken);

        /// <summary>Renders and saves the selected pages as JPEG in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pages">The range of zero-based page indices, optionally counted from the end.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public Task SaveJpegsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, Range pages,
            bool leaveOutputOpen = false, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Jpeg, pages, null, leaveOutputOpen, options, quality, cancellationToken);

        /// <summary>Renders and saves the selected pages as JPEG in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pages">Zero-based page indices, or <see langword="null"/> for all pages.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">JPEG quality from 0 to 100.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public Task SaveJpegsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, IEnumerable<int>? pages = null,
            bool leaveOutputOpen = false, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Jpeg, null, pages, leaveOutputOpen, options, quality, cancellationToken);

        /// <summary>Renders and saves one page as WEBP.</summary>
        /// <param name="imageFilename">The path to the output file.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        public void SaveWebp(string imageFilename, Index page = default, RenderOptions options = default, int quality = 100) =>
            SavePage(imageFilename, SKEncodedImageFormat.Webp, page, options, quality);

        /// <summary>Renders and saves one page as WEBP.</summary>
        /// <param name="imageFilename">The path to the output file.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        /// <param name="cancellationToken">Cancels rendering, encoding or writing at the next available cancellation point.</param>
        public Task SaveWebpAsync(string imageFilename, Index page = default, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            SavePageAsync(imageFilename, SKEncodedImageFormat.Webp, page, options, quality, cancellationToken);

        /// <summary>Renders and saves one page as WEBP.</summary>
        /// <param name="imageStream">A separate writable destination stream. The stream stays open.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        public void SaveWebp(Stream imageStream, Index page = default, RenderOptions options = default, int quality = 100) =>
            SavePage(imageStream, SKEncodedImageFormat.Webp, page, options, quality);

        /// <summary>Renders and saves one page as WEBP.</summary>
        /// <param name="imageStream">A separate writable destination stream. The stream stays open.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        /// <param name="cancellationToken">Cancels rendering, encoding or writing at the next available cancellation point.</param>
        public Task SaveWebpAsync(Stream imageStream, Index page = default, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            SavePageAsync(imageStream, SKEncodedImageFormat.Webp, page, options, quality, cancellationToken);

        /// <summary>Renders and saves the selected pages as WEBP in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pages">The range of zero-based page indices, optionally counted from the end.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public Task SaveWebpsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, Range pages,
            bool leaveOutputOpen = false, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Webp, pages, null, leaveOutputOpen, options, quality, cancellationToken);

        /// <summary>Renders and saves the selected pages as WEBP in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pages">Zero-based page indices, or <see langword="null"/> for all pages.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="quality">WebP quality from 0 to 100. At 100 encoding is lossless.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public Task SaveWebpsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, IEnumerable<int>? pages = null,
            bool leaveOutputOpen = false, RenderOptions options = default, int quality = 100, CancellationToken cancellationToken = default) =>
            SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Webp, null, pages, leaveOutputOpen, options, quality, cancellationToken);

        /// <summary>Renders and saves one page as PNG.</summary>
        /// <param name="imageFilename">The path to the output file.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        public void SavePng(string imageFilename, Index page = default, RenderOptions options = default) =>
            SavePage(imageFilename, SKEncodedImageFormat.Png, page, options, 100);

        /// <summary>Renders and saves one page as PNG.</summary>
        /// <param name="imageFilename">The path to the output file.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="cancellationToken">Cancels rendering, encoding or writing at the next available cancellation point.</param>
        public Task SavePngAsync(string imageFilename, Index page = default, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            SavePageAsync(imageFilename, SKEncodedImageFormat.Png, page, options, 100, cancellationToken);

        /// <summary>Renders and saves one page as PNG.</summary>
        /// <param name="imageStream">A separate writable destination stream. The stream stays open.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        public void SavePng(Stream imageStream, Index page = default, RenderOptions options = default) =>
            SavePage(imageStream, SKEncodedImageFormat.Png, page, options, 100);

        /// <summary>Renders and saves one page as PNG.</summary>
        /// <param name="imageStream">A separate writable destination stream. The stream stays open.</param>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="cancellationToken">Cancels rendering, encoding or writing at the next available cancellation point.</param>
        public Task SavePngAsync(Stream imageStream, Index page = default, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            SavePageAsync(imageStream, SKEncodedImageFormat.Png, page, options, 100, cancellationToken);

        /// <summary>Renders and saves the selected pages as PNG in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pages">The range of zero-based page indices, optionally counted from the end.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public Task SavePngsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, Range pages,
            bool leaveOutputOpen = false, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Png, pages, null, leaveOutputOpen, options, 100, cancellationToken);

        /// <summary>Renders and saves the selected pages as PNG in the requested order.</summary>
        /// <param name="outputStreamFactory">Creates a separate writable stream for the specified output page.</param>
        /// <param name="pages">Zero-based page indices, or <see langword="null"/> for all pages.</param>
        /// <param name="leaveOutputOpen">Whether the caller retains ownership of streams returned by the factory.</param>
        /// <param name="options">The rendering options.</param>
        /// <param name="cancellationToken">Cancels pending rendering and output.</param>
        /// <remarks>The first failure stops the request. Previously written data remains in the destination streams.</remarks>
        public Task SavePngsAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, IEnumerable<int>? pages = null,
            bool leaveOutputOpen = false, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            SavePagesAsync(outputStreamFactory, SKEncodedImageFormat.Png, null, pages, leaveOutputOpen, options, 100, cancellationToken);

        private void SavePage(string imageFilename, SKEncodedImageFormat format, Index page, RenderOptions options, int quality)
        {
            ValidateQuality(quality);
            ThrowIfClosing();
            using var output = new FileStream(imageFilename, FileMode.Create, FileAccess.Write);
            SavePage(output, format, page, options, quality);
        }

        private void SavePage(Stream imageStream, SKEncodedImageFormat format, Index page, RenderOptions options, int quality)
        {
            ValidateQuality(quality);
            ValidateDestination(imageStream, Volatile.Read(ref _input));
            using var bitmap = ToImage(page, options);
            EncodeImage(bitmap, imageStream, format, quality);
        }

        internal async Task SavePageAsync(string imageFilename, SKEncodedImageFormat format, Index page, RenderOptions options, int quality, CancellationToken cancellationToken)
        {
            if (imageFilename == null)
                throw new ArgumentNullException(nameof(imageFilename));

            ValidateQuality(quality);
            using var data = await EncodePageAsync(format, page, options, quality, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var output = new FileStream(imageFilename, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);
            await WriteOutputAsync(data, output, leaveOutputOpen: false, cancellationToken).ConfigureAwait(false);
        }

        internal async Task SavePageAsync(Stream imageStream, SKEncodedImageFormat format, Index page, RenderOptions options, int quality, CancellationToken cancellationToken)
        {
            ValidateQuality(quality);
            ValidateDestination(imageStream, Volatile.Read(ref _input));
            using var data = await EncodePageAsync(format, page, options, quality, cancellationToken).ConfigureAwait(false);
            await WriteOutputAsync(data, imageStream, leaveOutputOpen: true, cancellationToken).ConfigureAwait(false);
        }

        internal async Task SavePagesAsync(Func<PdfPageOutputContext, Stream> outputStreamFactory, SKEncodedImageFormat format,
            Range? range, IEnumerable<int>? pages, bool leaveOutputOpen, RenderOptions options, int quality, CancellationToken cancellationToken)
        {
            if (outputStreamFactory == null)
                throw new ArgumentNullException(nameof(outputStreamFactory));

            ValidateQuality(quality);
            cancellationToken.ThrowIfCancellationRequested();
            var input = Volatile.Read(ref _input);
            var selection = range is Range pageRange ? ResolvePages(pageRange) : ResolvePages(pages, cancellationToken);
            var outputIndex = 0;
            foreach (var page in selection)
            {
                using var data = await EncodePageAsync(format, page, options, quality, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                var output = StreamLifetime.GetFactoryOutput(outputStreamFactory, new PdfPageOutputContext(page, outputIndex++), input);
                await WriteOutputAsync(data, output, leaveOutputOpen, cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task<SKData> EncodePageAsync(SKEncodedImageFormat format, Index page, RenderOptions options, int quality, CancellationToken cancellationToken)
        {
            using var bitmap = await ToImageAsync(page, options, cancellationToken).ConfigureAwait(false);
            return await Task.Run(() => bitmap.Encode(format, quality) ?? throw EncodingFailed(format),
                cancellationToken).ConfigureAwait(false);
        }

        private static async Task WriteOutputAsync(SKData data, Stream output, bool leaveOutputOpen, CancellationToken cancellationToken)
        {
            Exception? failure = null;
            try
            {
                ValidateDestination(output, input: null);
                cancellationToken.ThrowIfCancellationRequested();
                using var encoded = data.AsStream(streamDisposesData: false);
                await encoded.CopyToAsync(output, bufferSize: 64 * 1024, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (Exception exception)
            {
                failure = exception;
                throw;
            }
            finally
            {
                if (!leaveOutputOpen)
                    await StreamLifetime.DisposeAfterOperationAsync(output, failure).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }

        private static void ValidateDestination(Stream imageStream, Stream? input)
        {
            if (imageStream == null)
                throw new ArgumentNullException(nameof(imageStream));

            if (!imageStream.CanWrite || ReferenceEquals(imageStream, input))
                throw new ArgumentException("The destination must be a separate writable stream.", nameof(imageStream));
        }

        internal static void ValidateQuality(int quality)
        {
            if (quality is < 0 or > 100)
                throw new ArgumentOutOfRangeException(nameof(quality), "Quality must be between 0 and 100.");
        }

        internal static void EncodeImage(SKBitmap bitmap, Stream output, SKEncodedImageFormat format, int quality)
        {
            if (!bitmap.Encode(output, format, quality))
                throw EncodingFailed(format);
        }

        private static IOException EncodingFailed(SKEncodedImageFormat format) =>
            new($"Skia could not encode the rendered page as {format}.");
    }
}
