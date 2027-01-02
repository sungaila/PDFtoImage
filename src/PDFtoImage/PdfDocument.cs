using PDFtoImage.Internals;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using NativePdfDocument = PDFtoImage.Internals.PdfDocument;

#pragma warning disable RS0026 // Required input and range parameters distinguish these overloads.

namespace PDFtoImage
{
    /// <summary>Keeps a PDF open for repeated queries, rendering and encoding.</summary>
    /// <remarks>
    /// The caller owns the document and must dispose it when finished. Operations on the native
    /// document are serialized. A paused image enumeration does not prevent disposal.
    /// Use <see cref="Conversion"/> for an individual conversion that manages the document lifetime for you.
    /// </remarks>
    /// <seealso cref="Conversion"/>
#if NET6_0_OR_GREATER
    [SupportedOSPlatform("Windows")]
    [SupportedOSPlatform("Linux")]
    [SupportedOSPlatform("macOS")]
    [SupportedOSPlatform("iOS17.4")]
    [SupportedOSPlatform("MacCatalyst17.4")]
    [SupportedOSPlatform("Android31.0")]
    [SupportedOSPlatform("browser")]
#endif
    public sealed partial class PdfDocument : IPdfDocument
    {
        private NativePdfDocument? _document;
        private Stream? _input;
        private readonly bool _leaveOpen;

        // A waiter must be able to cancel or wait asynchronously while another thread uses PDFium.
        private readonly SemaphoreSlim _access = new(1, 1);
        private TaskCompletionSource<bool>? _disposal;

        [ThreadStatic]
        private static bool s_inNativeAccess;
        private static readonly AsyncLocal<PdfDocument?> s_closingStream = new();

        private PdfDocument(NativePdfDocument document, Stream input, bool leaveOpen)
        {
            _document = document;
            _input = input;
            _leaveOpen = leaveOpen;
        }

        /// <summary>Opens a PDF from a readable, seekable stream.</summary>
        /// <param name="pdfStream">The stream containing the PDF from offset zero.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership of the stream, including if opening fails.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <remarks>Keep the stream accessible and do not read, seek or modify it while the document is open.</remarks>
        public static PdfDocument Open(Stream pdfStream, bool leaveOpen = false, string? password = null)
        {
            if (pdfStream == null)
                throw new ArgumentNullException(nameof(pdfStream));

            RejectNativeReentrancy();
            try
            {
                return OpenCore(pdfStream, leaveOpen, password);
            }
            catch
            {
                if (!leaveOpen)
                    pdfStream.Dispose();

                throw;
            }
        }

        /// <summary>Opens a PDF from a readable, seekable stream on the thread pool.</summary>
        /// <param name="pdfStream">The PDF stream. Keep it accessible and unchanged while the document is open.</param>
        /// <param name="leaveOpen">Whether the caller retains ownership, including on failure or cancellation.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="cancellationToken">Cancels opening before the native load starts.</param>
        public static async Task<PdfDocument> OpenAsync(Stream pdfStream, bool leaveOpen = false, string? password = null, CancellationToken cancellationToken = default)
        {
            if (pdfStream == null)
                throw new ArgumentNullException(nameof(pdfStream));

            RejectNativeReentrancy();
            try
            {
                return await Task.Run(() => OpenCore(pdfStream, leaveOpen, password), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                if (!leaveOpen)
                    await StreamLifetime.DisposeAfterOperationAsync(pdfStream, failure).ConfigureAwait(false);
                throw;
            }
        }

        private static PdfDocument OpenCore(Stream pdfStream, bool leaveOpen, string? password)
        {
            EnterNativeAccess();
            try
            {
                return new PdfDocument(NativePdfDocument.Load(pdfStream, password, disposeStream: false), pdfStream, leaveOpen);
            }
            finally
            {
                ExitNativeAccess();
            }
        }

        /// <summary>Opens a PDF from a byte array without copying it.</summary>
        /// <param name="pdfBytes">The PDF bytes. Do not modify the array before disposal.</param>
        /// <param name="password">The optional PDF password.</param>
        public static PdfDocument Open(byte[] pdfBytes, string? password = null)
        {
            if (pdfBytes == null)
                throw new ArgumentNullException(nameof(pdfBytes));

            return Open((ReadOnlyMemory<byte>)pdfBytes, password);
        }

        /// <summary>Opens a PDF from a borrowed memory region without copying it.</summary>
        /// <param name="pdfBytes">The PDF bytes. Keep the region valid and unchanged until the document is disposed.</param>
        /// <param name="password">The optional PDF password.</param>
        public static PdfDocument Open(ReadOnlyMemory<byte> pdfBytes, string? password = null)
        {
            RejectNativeReentrancy();
            var stream = MemoryMarshal.TryGetArray(pdfBytes, out var array) && array.Array != null
                ? (Stream)new MemoryStream(array.Array, array.Offset, array.Count, writable: false)
                : new PdfMemoryStream(pdfBytes);
            return Open(stream, password: password);
        }

        /// <summary>Opens a PDF from borrowed memory on the thread pool without copying it.</summary>
        /// <param name="pdfBytes">Keep the memory valid and unchanged until the document is disposed.</param>
        /// <param name="password">The optional PDF password.</param>
        /// <param name="cancellationToken">Cancels opening before the native load starts.</param>
        public static Task<PdfDocument> OpenAsync(ReadOnlyMemory<byte> pdfBytes, string? password = null, CancellationToken cancellationToken = default)
        {
            RejectNativeReentrancy();
            return Task.Run(() => Open(pdfBytes, password), cancellationToken);
        }

        /// <inheritdoc />
        public int PageCount
        {
            get
            {
                var document = Volatile.Read(ref _document);
                ThrowIfClosing();
                return document!.PageSizes.Count;
            }
        }

        /// <summary>Gets the size of the selected page in PDF points.</summary>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        public SizeF GetPageSize(Index page = default) =>
            Access(document => document.PageSizes[ResolvePage(page, document.PageSizes.Count)]);

        /// <summary>Gets a read-only snapshot of all page sizes in PDF points.</summary>
        /// <returns>A list in document order that remains valid after disposal.</returns>
        public IReadOnlyList<SizeF> GetPageSizes() => GetPageSizesSnapshot(cache: true);

        internal ReadOnlyCollection<SizeF> GetPageSizesSnapshot(bool cache) =>
            Access(document => document.GetPageSizesSnapshot(cache));

        /// <inheritdoc />
        public Task<SizeF> GetPageSizeAsync(Index page = default, CancellationToken cancellationToken = default) =>
            AccessAsync(document => document.PageSizes[ResolvePage(page, document.PageSizes.Count)], cancellationToken);

        /// <summary>Renders the selected page. The caller must dispose the returned bitmap.</summary>
        /// <param name="page">The zero-based page index, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        public SKBitmap ToImage(Index page = default, RenderOptions options = default) =>
            Access(document => document.Render(ResolvePage(page, document.PageSizes.Count), options, CancellationToken.None));

        /// <inheritdoc />
        public Task<SKBitmap> ToImageAsync(Index page = default, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            AccessAsync(document => document.Render(ResolvePage(page, document.PageSizes.Count), options, cancellationToken), cancellationToken);

        /// <summary>Renders the selected range. The caller must dispose each returned bitmap.</summary>
        /// <param name="pages">The range of zero-based page indices, optionally counted from the end.</param>
        /// <param name="options">The rendering options.</param>
        public IEnumerable<SKBitmap> ToImages(Range pages, RenderOptions options = default)
        {
            foreach (var page in ResolvePages(pages))
                yield return ToImage(page, options);
        }

        /// <summary>Renders a selection of pages in order. The caller must dispose each returned bitmap.</summary>
        /// <param name="pages">Zero-based page indices, or <see langword="null"/> for all pages.</param>
        /// <param name="options">The rendering options.</param>
        public IEnumerable<SKBitmap> ToImages(IEnumerable<int>? pages = null, RenderOptions options = default)
        {
            foreach (var page in ResolvePages(pages, CancellationToken.None))
                yield return ToImage(page, options);
        }

        /// <inheritdoc />
        public async IAsyncEnumerable<SKBitmap> ToImagesAsync(Range pages, RenderOptions options = default, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var page in ResolvePages(pages))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return await ToImageAsync(page, options, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async IAsyncEnumerable<SKBitmap> ToImagesAsync(IEnumerable<int>? pages = null, RenderOptions options = default, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var page in ResolvePages(pages, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return await ToImageAsync(page, options, cancellationToken).ConfigureAwait(false);
            }
        }

        private static int ResolvePage(Index page, int count)
        {
            var offset = page.GetOffset(count);
            if ((uint)offset >= (uint)count)
                throw new ArgumentOutOfRangeException(nameof(page), $"The page number must be between 0 and {count - 1}. The PDF has {count} pages in total.");

            return offset;
        }

        private IEnumerable<int> ResolvePages(Range pages)
        {
            var (offset, length) = pages.GetOffsetAndLength(PageCount);
            return Enumerable.Range(offset, length);
        }

        private IEnumerable<int> ResolvePages(IEnumerable<int>? pages, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = PageCount;
            if (pages == null)
                return Enumerable.Range(0, count);

            var selection = Conversion.SnapshotPages(pages, cancellationToken);
            foreach (var page in selection)
            {
                if ((uint)page >= (uint)count)
                    throw new ArgumentOutOfRangeException(nameof(pages), $"The page numbers must be between 0 and {count - 1}. The PDF has {count} pages in total.");
            }

            return selection;
        }

        private T Access<T>(Func<NativePdfDocument, T> operation)
        {
            RejectNativeReentrancy();
            ThrowIfClosing();
            WaitForAccess();
            try
            {
                return AccessNative(operation);
            }
            finally
            {
                _access.Release();
            }
        }

        private async Task<T> AccessAsync<T>(Func<NativePdfDocument, T> operation, CancellationToken cancellationToken)
        {
            RejectNativeReentrancy();
            ThrowIfClosing();
#if NET6_0_OR_GREATER
            // On single-threaded WebAssembly a synchronous caller cannot wait for queued work.
            // Acquire the gate inside the work item so it is held only for synchronous PDFium calls.
            if (OperatingSystem.IsBrowser())
                return await Task.Run(() => Access(operation), cancellationToken).ConfigureAwait(false);
#endif
            await _access.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await Task.Run(() => AccessNative(operation), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _access.Release();
            }
        }

        private void WaitForAccess()
        {
#if NET6_0_OR_GREATER
            if (OperatingSystem.IsBrowser())
            {
                if (!_access.WaitAsync(0).GetAwaiter().GetResult())
                    throw new InvalidOperationException("The PDF document is already in use.");

                return;
            }
#endif
            _access.Wait();
        }

        private T AccessNative<T>(Func<NativePdfDocument, T> operation)
        {
            ThrowIfClosing();
            EnterNativeAccess();
            try
            {
                return operation(_document!);
            }
            finally
            {
                ExitNativeAccess();
            }
        }

        private void ThrowIfClosing()
        {
            if (Volatile.Read(ref _disposal) != null)
                throw new ObjectDisposedException(nameof(PdfDocument));
        }

        private static void RejectNativeReentrancy()
        {
            if (s_inNativeAccess)
                throw new InvalidOperationException("A PDF stream callback cannot start another PDF operation or dispose a document.");
        }

        // The guard covers callbacks across documents on the same thread.
        private static void EnterNativeAccess() => s_inNativeAccess = true;

        private static void ExitNativeAccess() => s_inNativeAccess = false;

        /// <summary>Closes the document and disposes any input it owns.</summary>
        public void Dispose() => StartDisposal(asynchronous: false).GetAwaiter().GetResult();

        /// <summary>Closes the document and asynchronously disposes any input it owns where supported.</summary>
        public ValueTask DisposeAsync() => new(StartDisposal(asynchronous: true));

        private Task StartDisposal(bool asynchronous)
        {
            RejectNativeReentrancy();
            var existing = Volatile.Read(ref _disposal);
            if (existing != null)
            {
                if (!existing.Task.IsCompleted && ReferenceEquals(s_closingStream.Value, this))
                    throw new InvalidOperationException("The document cannot be disposed again from its input stream's disposal.");

                return existing.Task;
            }

            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            existing = Interlocked.CompareExchange(ref _disposal, completion, null);
            if (existing != null)
                return existing.Task;

            _ = CloseAsync(completion, asynchronous);
            return completion.Task;
        }

        private static void CloseNative(NativePdfDocument document)
        {
            EnterNativeAccess();
            try
            {
                document.Dispose();
            }
            finally
            {
                ExitNativeAccess();
            }
        }

        private async Task CloseAsync(TaskCompletionSource<bool> completion, bool asynchronous)
        {
            try
            {
                if (asynchronous)
                    await _access.WaitAsync().ConfigureAwait(false);
                else
                    WaitForAccess();

                var input = _input!;
                _input = null;
                var document = _document!;
                _document = null;
                try
                {
                    // Even an idle document can wait for another document's PDFium call.
                    if (asynchronous)
                        await Task.Run(() => CloseNative(document)).ConfigureAwait(false);
                    else
                        CloseNative(document);
                }
                finally
                {
                    _access.Release();
                    if (!_leaveOpen)
                    {
                        var previous = s_closingStream.Value;
                        s_closingStream.Value = this;
                        try
                        {
                            await StreamLifetime.Dispose(input, asynchronous).ConfigureAwait(false);
                        }
                        finally
                        {
                            s_closingStream.Value = previous;
                        }
                    }
                }

                completion.SetResult(true);
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        }
    }
}
