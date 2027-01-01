using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;

namespace PDFtoImage
{
    /// <summary>
    /// Renders and saves images from a PDF and manages the document lifetime for each conversion.
    /// </summary>
    /// <remarks>Use <see cref="PdfDocument"/> to keep a PDF open across several operations.</remarks>
    /// <seealso cref="PdfDocument"/>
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

    }
}
