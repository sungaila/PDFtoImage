using PDFtoImage.Internals;
using PDFtoImage.Parallel.Internals;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

#pragma warning disable RS0026 // The range overload requires a Range argument.

namespace PDFtoImage.Parallel
{
    public sealed partial class ParallelPdfProcessor
    {
        /// <inheritdoc />
        public Task EncodePagesAsync(Stream pdfStream, Func<PdfPageOutputContext, Stream> outputStreamFactory, ImageEncodingFormat format,
            Range pages, bool leaveOpen = false, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, ImageEncodingOptions? encodingOptions = null,
            RequestPriority priority = RequestPriority.Default, CancellationToken cancellationToken = default) =>
            EncodePagesCoreAsync(pdfStream, outputStreamFactory, format, pages, null, leaveOpen, leaveOutputOpen,
                password, options, encodingOptions, priority, cancellationToken);

        /// <inheritdoc />
        public Task EncodePagesAsync(Stream pdfStream, Func<PdfPageOutputContext, Stream> outputStreamFactory, ImageEncodingFormat format,
            IEnumerable<int>? pages = null, bool leaveOpen = false, bool leaveOutputOpen = false, string? password = null,
            RenderOptions options = default, ImageEncodingOptions? encodingOptions = null,
            RequestPriority priority = RequestPriority.Default, CancellationToken cancellationToken = default) =>
            EncodePagesCoreAsync(pdfStream, outputStreamFactory, format, null, pages, leaveOpen, leaveOutputOpen,
                password, options, encodingOptions, priority, cancellationToken);

        private async Task EncodePagesCoreAsync(Stream pdfStream, Func<PdfPageOutputContext, Stream> outputStreamFactory,
            ImageEncodingFormat format, Range? range, IEnumerable<int>? pages, bool leaveOpen, bool leaveOutputOpen,
            string? password, RenderOptions options, ImageEncodingOptions? encodingOptions, RequestPriority priority,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(pdfStream);
            ArgumentNullException.ThrowIfNull(outputStreamFactory);
            ValidateEncoding(format, encodingOptions);

            var (request, pdf) = await BeginAndReadPdfAsync(pdfStream, leaveOpen, password, cancellationToken).ConfigureAwait(false);
            using (request)
            {
                await RunOnDocumentAsync(pdf, async (input, token) =>
                {
                    var selection = PageSelection.All;
                    if (range is Range pageRange)
                        selection = PageSelection.FromRange(pageRange);
                    else if (pages != null)
                        selection = PageSelection.FromPages(Conversion.SnapshotPages(pages, token));

                    if (selection.MaximumCount == 0)
                        return true;

                    var count = await _pool.GetPageCountAsync(input, token, (int)priority).ConfigureAwait(false);
                    var (pageNumbers, requestedCount) = selection.Resolve(count);
                    if (requestedCount == 0)
                        return true;

                    var capacity = Math.Min((long)_pool.EffectiveCapacity * 2, _maxParallelismPerDocument ?? int.MaxValue);
                    var quality = encodingOptions?.Quality ?? 100;
                    var outputIndex = 0;
                    await foreach (var page in OrderedScheduler.RunAsync(
                        pageNumbers, (int)Math.Min(requestedCount, capacity),
                        async (index, itemToken) => new PageOutput(index,
                            await _pool.EncodePageAsync(input, index, options, format, quality, (int)priority, itemToken).ConfigureAwait(false)),
                        token).ConfigureAwait(false))
                    {
                        var context = new PdfPageOutputContext(page.SourceIndex, outputIndex++);
                        await WritePageOutputAsync(page, outputStreamFactory, context, pdfStream,
                            leaveOutputOpen, token).ConfigureAwait(false);
                    }

                    return true;
                }, request.Token, preserveOperationFailure: true).ConfigureAwait(false);
            }
        }

        private sealed record PageOutput(int SourceIndex, EncodedPage Encoded) : IDisposable
        {
            public void Dispose() => Encoded.Dispose();
        }

        private static async Task WritePageOutputAsync(PageOutput page, Func<PdfPageOutputContext, Stream> outputStreamFactory,
            PdfPageOutputContext context, Stream input, bool leaveOutputOpen, CancellationToken cancellationToken)
        {
            try
            {
                await CopyPageOutputAsync(page.Encoded, outputStreamFactory, context, input, leaveOutputOpen, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                try
                {
                    page.Dispose();
                }
                catch
                {
                    // Preserve the output failure if page cleanup also fails.
                }

                throw;
            }

            page.Dispose();
        }

        private static async Task CopyPageOutputAsync(EncodedPage page, Func<PdfPageOutputContext, Stream> outputStreamFactory,
            PdfPageOutputContext context, Stream input, bool leaveOutputOpen, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var output = StreamLifetime.GetFactoryOutput(outputStreamFactory, context, input);
            Exception? failure = null;
            try
            {
                if (!output.CanWrite)
                    throw new ArgumentException("The factory must return a writable stream.", nameof(outputStreamFactory));

                await page.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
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
        }

        private static void ValidateEncoding(ImageEncodingFormat format, ImageEncodingOptions? encodingOptions)
        {
            if (!Enum.IsDefined(format))
                throw new ArgumentOutOfRangeException(nameof(format));
            if (encodingOptions?.Quality is < 0 or > 100)
                throw new ArgumentOutOfRangeException(nameof(encodingOptions), "Quality must be between 0 and 100.");
            if (format == ImageEncodingFormat.Png && encodingOptions?.Quality != null)
                throw new ArgumentException("PNG does not accept a quality setting.", nameof(encodingOptions));
        }
    }
}
