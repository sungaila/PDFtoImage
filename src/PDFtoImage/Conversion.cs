using PDFtoImage.Internals;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage
{
    /// <summary>
    /// Provides methods to render PDFs into images.
    /// </summary>
#pragma warning disable IDE0079
#pragma warning disable CA1510
#pragma warning restore IDE0079
#if NET6_0_OR_GREATER
    [SupportedOSPlatform("Windows")]
    [SupportedOSPlatform("Linux")]
    [SupportedOSPlatform("macOS")]
    [SupportedOSPlatform("iOS17.4")]
    [SupportedOSPlatform("MacCatalyst17.4")]
    [SupportedOSPlatform("Android31.0")]
    [SupportedOSPlatform("browser")]
#endif
    public static partial class Conversion
    {
        internal static int[] SnapshotPages(IEnumerable<int> pages, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (pages is int[] array)
                return (int[])array.Clone();
            if (pages is List<int> list)
                return list.ToArray();

            // Preserve cancellation checks while enumerating other collections,
            // but avoid repeated growth when their count is already available.
#if NET6_0_OR_GREATER
            var capacity = pages.TryGetNonEnumeratedCount(out var count) ? count : 0;
#else
            var capacity = pages is ICollection<int> collection ? collection.Count : 0;
#endif
            var result = new List<int>(capacity);
            using var iterator = pages.GetEnumerator();

            while (!cancellationToken.IsCancellationRequested && iterator.MoveNext())
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Add(iterator.Current);
            }

            cancellationToken.ThrowIfCancellationRequested();

            return result.ToArray();
        }

        internal static IEnumerable<SKBitmap> ToImagesImpl(Stream pdfStream, bool leaveOpen, string? password, RenderOptions options, IEnumerable<int>? pages)
        {
            if (pdfStream == null)
                throw new ArgumentNullException(nameof(pdfStream));

            // Stream -> Internals.PdfDocument
            using var pdfDocument = PdfDocument.Load(pdfStream, password, !leaveOpen);

            foreach (var bitmap in ToImagesImpl(pdfDocument, options, pages))
            {
                yield return bitmap;
            }
        }

        internal static IEnumerable<SKBitmap> ToImagesImpl(PdfDocument pdfDocument, RenderOptions options, IEnumerable<int>? pages)
        {
            if (options == default)
                options = new();

            var renderFlags = PdfDocument.GetRenderFlags(options);
            pages ??= Enumerable.Range(0, pdfDocument.PageSizes.Count);

            foreach (var page in pages)
            {
                // Internals.PdfDocument -> Image
                yield return RenderImpl(pdfDocument, page, renderFlags, options, CancellationToken.None);
            }
        }

#if NET6_0_OR_GREATER
        internal static async IAsyncEnumerable<SKBitmap> ToImagesImplAsync(Stream pdfStream, bool leaveOpen, string? password, RenderOptions options, IEnumerable<int>? pages, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (pdfStream == null)
                throw new ArgumentNullException(nameof(pdfStream));

            // Own the stream even if cancellation prevents the load delegate from running.
            try
            {
                using var pdfDocument = await Task.Run(() => PdfDocument.Load(pdfStream, password, disposeStream: false), cancellationToken).ConfigureAwait(false);

                await foreach (var bitmap in ToImagesImplAsync(pdfDocument, options, pages, cancellationToken).ConfigureAwait(false))
                    yield return bitmap;
            }
            finally
            {
                if (!leaveOpen)
                    await pdfStream.DisposeAsync().ConfigureAwait(false);
            }
        }

        internal static async IAsyncEnumerable<SKBitmap> ToImagesImplAsync(PdfDocument pdfDocument, RenderOptions options, IEnumerable<int>? pages, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (options == default)
                options = new();

            var renderFlags = PdfDocument.GetRenderFlags(options);
            pages ??= Enumerable.Range(0, pdfDocument.PageSizes.Count);

            foreach (var page in pages)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Internals.PdfDocument -> Image
                yield return await Task.Run(() => RenderImpl(pdfDocument, page, renderFlags, options, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
        }
#endif

        private static SKBitmap RenderImpl(PdfDocument pdfDocument, int page, NativeMethods.FPDFRenderFlags renderFlags, RenderOptions options, CancellationToken cancellationToken)
        {
            return pdfDocument.Render(
                    page,
                    options.Width,
                    options.Height,
                    options.Dpi,
                    options.Dpi,
                    options.Rotation,
                    renderFlags,
                    options.WithFormFill,
                    options.BackgroundColor ?? SKColors.White,
                    options.Bounds,
                    options.UseTiling,
                    options.WithAspectRatio,
                    options.DpiRelativeToBounds,
                    cancellationToken);
        }
    }
}
