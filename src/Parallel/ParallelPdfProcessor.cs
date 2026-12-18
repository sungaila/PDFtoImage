using PDFtoImage.Parallel.Internals;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage.Parallel
{
    /// <summary>
    /// Renders PDF pages concurrently in isolated worker processes.
    /// </summary>
    [SupportedOSPlatform("windows10.0")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    public sealed class ParallelPdfProcessor : IParallelPdfProcessor
    {
        private readonly WorkerPool _pool;

        private readonly ProcessorTransferMode _transferMode;

        private readonly bool _reuseFileStream;

        private readonly int? _maxParallelismPerDocument;

        private readonly ConversionLimits _limits;

        private readonly string _tempDirectory;

        private readonly CancellationTokenSource _shutdown = new();

        private readonly Lock _gate = new();

        private readonly TaskCompletionSource _requestsDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly HashSet<PdfRequest> _fileRequests = [];

        private bool _disposed;

        private bool _cleanupFinished;

        private List<Exception>? _cleanupErrors;

        private int _activeRequests;

        /// <summary>Creates a reusable pool with default options.</summary>
        public ParallelPdfProcessor() : this(new ProcessorOptions()) { }

        /// <summary>Creates a reusable pool with the specified worker and transfer options.</summary>
        /// <param name="options">Settings read once when the processor is constructed.</param>
        public ParallelPdfProcessor(ProcessorOptions options) : this(options, null) { }

        /// <summary>Creates a processor and uses the supplied meter factory to publish metrics.</summary>
        public ParallelPdfProcessor(ProcessorOptions options, IMeterFactory? meterFactory)
            : this(options, meterFactory, TimeProvider.System) { }

        internal ParallelPdfProcessor(ProcessorOptions options, IMeterFactory? meterFactory, TimeProvider timeProvider)
        {
            ArgumentNullException.ThrowIfNull(options);
            ValidateLimit(options.WorkerCount, nameof(options.WorkerCount));
            ValidateLimit(options.SlotCount, nameof(options.SlotCount));
            ValidateLimit(options.MaxPdfBytes, nameof(options.MaxPdfBytes));
            ValidateLimit(options.MaxPageCount, nameof(options.MaxPageCount));
            ValidateLimit(options.MaxRenderPixels, nameof(options.MaxRenderPixels));
            ValidateLimit(options.MaxBitmapBytes, nameof(options.MaxBitmapBytes));
            ValidateLimit(options.MaxParallelismPerDocument, nameof(options.MaxParallelismPerDocument));
            ValidateDuration(options.WorkerStartupTimeout, nameof(options.WorkerStartupTimeout));
            ValidateDuration(options.QueueTimeout, nameof(options.QueueTimeout));
            ValidateDuration(options.RenderTimeout, nameof(options.RenderTimeout));
            ValidateDuration(options.MaxWorkerLifetime, nameof(options.MaxWorkerLifetime), TimeSpan.MaxValue);

            var count = options.WorkerCount ?? Environment.ProcessorCount;

            if (!Enum.IsDefined(options.TransferMode))
                throw new ArgumentOutOfRangeException(nameof(options.TransferMode));

            if (options.TransferMode == ProcessorTransferMode.MemoryMappedFile)
            {
                _tempDirectory = Path.GetFullPath(options.TempDirectory ?? Path.GetTempPath());
                if (OperatingSystem.IsWindows())
                    Directory.CreateDirectory(_tempDirectory);
                else
                    Directory.CreateDirectory(_tempDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            else
            {
                _tempDirectory = Path.GetTempPath();
            }

            _transferMode = options.TransferMode;
            _reuseFileStream = options.ReuseFileStream;
            _maxParallelismPerDocument = options.MaxParallelismPerDocument;
            _limits = new ConversionLimits(options.MaxPdfBytes, options.MaxPageCount, options.MaxRenderPixels, options.MaxBitmapBytes);
            _pool = new WorkerPool(count, options.SlotCount, options.TransferMode, _tempDirectory, options, timeProvider, ParallelTelemetry.For(meterFactory));
        }

        private static void ValidateLimit(long? value, string name)
        {
            if (value <= 0)
                throw new ArgumentOutOfRangeException(name, value, "The limit must be positive.");
        }

        private static void ValidateDuration(TimeSpan? value, string name, TimeSpan? maximum = null)
        {
            if (value <= TimeSpan.Zero || value > (maximum ?? ProcessorOptions.MaximumTimerDuration))
                throw new ArgumentOutOfRangeException(name, value, "The duration must be positive and within the supported range.");
        }

        internal int[] WorkerProcessIds => _pool.WorkerProcessIds;

        internal Guid?[] WorkerDocumentIds => _pool.WorkerDocumentIds;

        internal int[] WorkerDocumentLoadCounts => _pool.WorkerDocumentLoadCounts;

        internal string[] TemporaryPdfPaths
        {
            get
            {
                lock (_gate)
                    return [.. _fileRequests.Where(request => request.IsTemporaryFile).Select(request => request.FilePath!)];
            }
        }

        /// <summary>Stops all workers and cancels active and queued requests. Safe to call repeatedly.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                    return;

                _disposed = true;
            }

            var errors = new List<Exception>();

            TryCleanup(_shutdown.Cancel, errors);
            TryCleanup(_pool.Dispose, errors);
            TryCleanup(CleanupFileRequests, errors);

            lock (_gate)
            {
                _cleanupErrors = errors;
                _cleanupFinished = true;
                CompleteDisposalIfDrained();

                if (errors.Count > 0)
                    throw new AggregateException("PDF processor cleanup failed.", errors);
            }
        }

        /// <summary>Stops all workers and waits for outstanding worker requests and cleanup.</summary>
        public async ValueTask DisposeAsync()
        {
            try
            {
                Dispose();
            }
            catch (AggregateException)
            {
                /* Report all cleanup errors after draining below. */
            }

            await _requestsDrained.Task.ConfigureAwait(false);

            var errors = new List<Exception>(_cleanupErrors!);

            try
            {
                await _pool.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }

            // A previous deletion may have failed while a worker still held the file.
            TryCleanup(CleanupFileRequests, errors);

            if (errors.Count > 0)
            {
                // The pool reports its synchronous failures again after draining.
                var failures = new AggregateException(errors).Flatten().InnerExceptions.Distinct();

                throw new AggregateException("PDF processor cleanup failed.", failures);
            }
        }

        private static void TryCleanup(Action cleanup, List<Exception> errors)
        {
            try
            {
                cleanup();
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }
        }

        /// <inheritdoc />
        public Task<SKBitmap> ToImageAsync(Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            ToImageAsync(0, pdfStream, page, leaveOpen, password, options, cancellationToken);

        // The required leading integer separates these overloads from the existing stream-first API.
#pragma warning disable RS0026
        /// <inheritdoc />
        public Task<SKBitmap> ToImageAsync(int priority, Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            RunSingleAsync(pdfStream, leaveOpen, password, (pdf, token) => _pool.RenderPageAsync(pdf, page, options, token, priority), cancellationToken);

        /// <inheritdoc />
        public IAsyncEnumerable<SKBitmap> ToImagesAsync(Stream pdfStream, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            ToImagesAsync(0, pdfStream, leaveOpen, password, options, cancellationToken);

        /// <inheritdoc />
        public IAsyncEnumerable<SKBitmap> ToImagesAsync(Stream pdfStream, Range pages, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            ToImagesAsync(0, pdfStream, pages, leaveOpen, password, options, cancellationToken);

        /// <inheritdoc />
        public IAsyncEnumerable<SKBitmap> ToImagesAsync(Stream pdfStream, IEnumerable<int> pages, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            ToImagesAsync(0, pdfStream, pages, leaveOpen, password, options, cancellationToken);

        /// <inheritdoc />
        public IAsyncEnumerable<SKBitmap> ToImagesAsync(int priority, Stream pdfStream, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            ToImagesFromStreamAsync(pdfStream, PageSelection.All, leaveOpen, password, options, priority, cancellationToken);

        /// <inheritdoc />
        public IAsyncEnumerable<SKBitmap> ToImagesAsync(int priority, Stream pdfStream, Range pages, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default) =>
            ToImagesFromStreamAsync(pdfStream, PageSelection.FromRange(pages), leaveOpen, password, options, priority, cancellationToken);

        /// <inheritdoc />
        public IAsyncEnumerable<SKBitmap> ToImagesAsync(int priority, Stream pdfStream, IEnumerable<int> pages, bool leaveOpen = false, string? password = null, RenderOptions options = default, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(pages);

            return ToImagesFromPagesAsync(pdfStream, pages, leaveOpen, password, options, priority, cancellationToken);
        }

#pragma warning restore RS0026

        /// <inheritdoc />
        public Task<int> GetPageCountAsync(Stream pdfStream, bool leaveOpen = false, string? password = null, int priority = 0, CancellationToken cancellationToken = default) =>
            RunSingleAsync(pdfStream, leaveOpen, password, (pdf, token) => _pool.GetPageCountAsync(pdf, token, priority), cancellationToken);

        /// <inheritdoc />
        public Task<SizeF> GetPageSizeAsync(Stream pdfStream, Index page = default, bool leaveOpen = false, string? password = null, int priority = 0, CancellationToken cancellationToken = default) =>
            RunSingleAsync(pdfStream, leaveOpen, password, (pdf, token) => _pool.GetPageSizeAsync(pdf, page, priority, token), cancellationToken);

        /// <inheritdoc />
        public Task<IReadOnlyList<SizeF>> GetPageSizesAsync(Stream pdfStream, bool leaveOpen = false, string? password = null, int priority = 0, CancellationToken cancellationToken = default) =>
            RunSingleAsync(pdfStream, leaveOpen, password, (pdf, token) => _pool.GetPageSizesAsync(pdf, priority, token), cancellationToken);

        /// <inheritdoc />
        public Task WarmupAsync(CancellationToken cancellationToken = default) => _pool.WarmupAsync(cancellationToken);

        /// <inheritdoc />
        public async Task EncodeAsync(Stream destination, Stream pdfStream, ImageEncodingFormat format, Index page = default,
            bool leaveOpen = false, string? password = null, RenderOptions renderOptions = default,
            ImageEncodingOptions? encodingOptions = null, int priority = 0, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(destination);
            ArgumentNullException.ThrowIfNull(pdfStream);
            if (!destination.CanWrite || ReferenceEquals(destination, pdfStream))
                throw new ArgumentException("The destination must be a separate writable stream.", nameof(destination));
            if (!Enum.IsDefined(format))
                throw new ArgumentOutOfRangeException(nameof(format));
            if (encodingOptions?.Quality is < 0 or > 100)
                throw new ArgumentOutOfRangeException(nameof(encodingOptions), "Quality must be between 0 and 100.");
            if (format == ImageEncodingFormat.Png && encodingOptions?.Quality != null)
                throw new ArgumentException("PNG does not accept a quality setting.", nameof(encodingOptions));

            var (request, pdf) = await BeginAndReadPdfAsync(pdfStream, leaveOpen, password, cancellationToken).ConfigureAwait(false);

            using (request)
            {
                var quality = encodingOptions?.Quality ?? 100;
                var encoded = await RunOnDocumentAsync(pdf, (input, token) =>
                    _pool.EncodePageAsync(input, page, renderOptions, format, quality, priority, token), request.Token).ConfigureAwait(false);

                try
                {
                    await encoded.CopyToAsync(destination, request.Token).ConfigureAwait(false);
                }
                catch (Exception failure)
                {
                    DisposeAfterFailure(encoded, failure);
                    throw;
                }

                encoded.Dispose();
            }
        }

        private async Task<T> RunSingleAsync<T>(Stream pdfStream, bool leaveOpen, string? password,
            Func<PdfRequest, CancellationToken, Task<T>> run, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(pdfStream);

            var (request, pdf) = await BeginAndReadPdfAsync(pdfStream, leaveOpen, password, cancellationToken).ConfigureAwait(false);

            using (request)
                return await RunOnDocumentAsync(pdf, run, request.Token).ConfigureAwait(false);
        }

        private async Task<T> RunOnDocumentAsync<T>(PdfRequest pdf, Func<PdfRequest, CancellationToken, Task<T>> run, CancellationToken cancellationToken)
        {
            T? result = default;
            Exception? failure = null;

            try
            {
                result = await run(pdf, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            try
            {
                await _pool.ReleaseDocumentAsync(pdf).ConfigureAwait(false);
            }
            catch (Exception cleanup)
            {
                failure = CombineCleanupFailure(failure, cleanup);
            }

            try
            {
                pdf.Dispose();
            }
            catch (Exception cleanup)
            {
                failure = CombineCleanupFailure(failure, cleanup);
            }

            if (failure == null && cancellationToken.IsCancellationRequested)
                failure = new OperationCanceledException(cancellationToken);

            if (failure != null)
            {
                DisposeAfterFailure(result as IDisposable, failure);
                ExceptionDispatchInfo.Throw(failure);
            }

            return result!;
        }

        private static Exception CombineCleanupFailure(Exception? failure, Exception cleanup) =>
            failure == null ? cleanup : new AggregateException("The PDF operation and its cleanup failed.", failure, cleanup);

        private static void DisposeAfterFailure(IDisposable? result, Exception failure)
        {
            try
            {
                result?.Dispose();
            }
            catch (Exception cleanup)
            {
                throw new AggregateException("The PDF operation and result cleanup failed.", failure, cleanup);
            }
        }

        private async IAsyncEnumerable<SKBitmap> ToImagesFromPagesAsync(Stream pdfStream, IEnumerable<int> pages, bool leaveOpen, string? password, RenderOptions options, int priority, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(pdfStream);

            PageSelection selection;

            try
            {
                using var request = BeginRequest(cancellationToken);

                selection = PageSelection.FromPages(global::PDFtoImage.Conversion.SnapshotPages(pages, request.Token));
            }
            catch (Exception failure)
            {
                if (!leaveOpen)
                {
                    try
                    {
                        await pdfStream.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception cleanup)
                    {
                        throw CombineCleanupFailure(failure, cleanup);
                    }
                }

                throw;
            }

            await foreach (var bitmap in ToImagesFromStreamAsync(pdfStream, selection, leaveOpen, password, options, priority, cancellationToken).ConfigureAwait(false))
                yield return bitmap;
        }

        private async IAsyncEnumerable<SKBitmap> ToImagesFromStreamAsync(Stream pdfStream, PageSelection pages, bool leaveOpen, string? password, RenderOptions options, int priority, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(pdfStream);

            CancellationTokenSource enumerationCancellation;

            var (initialRequest, openedPdf) = await BeginAndReadPdfAsync(pdfStream, leaveOpen, password, cancellationToken).ConfigureAwait(false);
            using var pdf = openedPdf;

            using (var request = initialRequest)
            {
                enumerationCancellation = CreateEnumerationCancellation(cancellationToken);
            }

            using (enumerationCancellation)
            {
                var iterator = ToImagesCoreAsync(pdf, pages, options, priority, enumerationCancellation.Token)
                    .GetAsyncEnumerator(enumerationCancellation.Token);
                await using var iteratorCleanup = iterator.ConfigureAwait(false);

                while (true)
                {
                    SKBitmap image;

                    // A paused async iterator must not count as an active public request.
                    // The enumeration-level token still cancels queued/pending worker work
                    // when the processor is disposed.
                    using (var request = BeginRequest(enumerationCancellation.Token))
                    {
                        if (!await iterator.MoveNextAsync().ConfigureAwait(false))
                            yield break;

                        image = iterator.Current;
                    }

                    yield return image;
                }
            }
        }

        private async Task<(RequestCancellation Request, PdfRequest Pdf)> BeginAndReadPdfAsync(Stream pdfStream, bool leaveOpen, string? password, CancellationToken cancellationToken)
        {
            RequestCancellation? request = null;
            PdfRequest? pdf = null;
            Exception? failure = null;

            try
            {
                request = BeginRequest(cancellationToken);
                pdf = await ReadPdfAsync(pdfStream, password, request.Token).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            if (!leaveOpen)
            {
                try
                {
                    await pdfStream.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception cleanup)
                {
                    failure = CombineCleanupFailure(failure, cleanup);
                }
            }

            if (failure != null)
            {
                try
                {
                    DisposeAfterFailure(pdf, failure);
                }
                finally
                {
                    request?.Dispose();
                }

                ExceptionDispatchInfo.Throw(failure);
            }

            return (request!, pdf!);
        }

        private async Task<PdfRequest> ReadPdfAsync(Stream pdfStream, string? password, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(pdfStream);

            PdfRequest? result = null;

            try
            {
                _pool.ThrowIfDisposed();
                cancellationToken.ThrowIfCancellationRequested();

                if (_transferMode == ProcessorTransferMode.MemoryMappedFile)
                {
                    if (_reuseFileStream && pdfStream is FileStream source && PdfInputReader.TryOpenSourceFile(source) is FileStream readable)
                    {
                        result = new PdfRequest(readable.Name, readable, password, ReleaseFileRequest, deleteFile: false, limits: _limits);
                        _limits.CheckPdfLength(readable.Length);
                        RegisterFileRequest(result);

                        return result;
                    }

                    var (path, lifetime) = await PdfInputReader.WriteTempFileAsync(pdfStream, _tempDirectory, cancellationToken, _limits.MaxPdfBytes).ConfigureAwait(false);

                    result = new PdfRequest(path, lifetime, password, ReleaseFileRequest, deleteOnClose: OperatingSystem.IsWindows(), limits: _limits);
                    RegisterFileRequest(result);

                    return result;
                }

                var bytes = await PdfInputReader.ReadAsync(pdfStream, WorkerProtocol.GetMaximumPdfLength(password), cancellationToken,
                    _limits.MaxPdfBytes).ConfigureAwait(false);

                result = new PdfRequest(bytes, password, _limits);

                return result;
            }
            catch (Exception failure)
            {
                DisposeAfterFailure(result, failure);
                throw;
            }
        }

        private void RegisterFileRequest(PdfRequest request)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _fileRequests.Add(request);
            }
        }

        private void ReleaseFileRequest(PdfRequest request)
        {
            lock (_gate)
                _fileRequests.Remove(request);
        }

        private void CleanupFileRequests()
        {
            PdfRequest[] requests;

            lock (_gate)
                requests = [.. _fileRequests];

            List<Exception>? errors = null;

            foreach (var request in requests)
            {
                try
                {
                    request.Dispose();
                }
                catch (Exception exception)
                {
                    (errors ??= []).Add(exception);
                }
            }

            if (errors != null)
                throw new AggregateException("PDF file request cleanup failed.", errors);
        }

        private async IAsyncEnumerable<SKBitmap> ToImagesCoreAsync(PdfRequest request, PageSelection pages, RenderOptions options,
            int priority, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            _pool.ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            if (pages.MaximumCount == 0)
                yield break;

            try
            {
                var pageCount = await _pool.GetPageCountAsync(request, cancellationToken, priority).ConfigureAwait(false);
                var pageNumbers = pages.Resolve(pageCount);

                if (pageNumbers.Length == 0)
                    yield break;

                var lookAhead = Math.Min((long)_pool.EffectiveCapacity * 2, _maxParallelismPerDocument ?? int.MaxValue);

                await foreach (var bitmap in OrderedScheduler.RunAsync(
                    pageNumbers, (int)Math.Min(pageNumbers.Length, lookAhead),
                    (page, token) => _pool.RenderPageAsync(request, page, options, token, priority), cancellationToken).ConfigureAwait(false))
                {
                    try
                    {
                        _pool.ThrowIfDisposed();
                    }
                    catch
                    {
                        bitmap.Dispose();
                        throw;
                    }

                    yield return bitmap;
                }
            }
            finally
            {
                await _pool.ReleaseDocumentAsync(request).ConfigureAwait(false);
            }
        }

        private CancellationTokenSource CreateEnumerationCancellation(CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                return CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
            }
        }

        private RequestCancellation BeginRequest(CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _activeRequests++;
            }

            try
            {
                return new RequestCancellation(this, CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token));
            }
            catch
            {
                EndRequest();
                throw;
            }
        }

        private void EndRequest()
        {
            lock (_gate)
            {
                _activeRequests--;
                CompleteDisposalIfDrained();
            }
        }

        private void CompleteDisposalIfDrained()
        {
            if (!_cleanupFinished || _activeRequests != 0 || _requestsDrained.Task.IsCompleted)
                return;

            TryCleanup(_shutdown.Dispose, _cleanupErrors!);
            _requestsDrained.TrySetResult();
        }

        private sealed class RequestCancellation : IDisposable
        {
            private ParallelPdfProcessor? _processor;

            internal RequestCancellation(ParallelPdfProcessor processor, CancellationTokenSource source)
            {
                _processor = processor;
                Source = source;
            }

            private CancellationTokenSource Source { get; }

            internal CancellationToken Token => Source.Token;

            public void Dispose()
            {
                Source.Dispose();
                Interlocked.Exchange(ref _processor, null)?.EndRequest();
            }
        }

        private readonly struct PageSelection
        {
            private readonly Range? _range;

            private readonly int[]? _pages;

            private PageSelection(Range? range, int[]? pages)
            {
                _range = range;
                _pages = pages;
            }

            internal static PageSelection All => new(null, null);

            internal static PageSelection FromRange(Range range) => new(range, null);

            internal static PageSelection FromPages(int[] pages) => new(null, pages);

            internal int MaximumCount => _pages?.Length ?? int.MaxValue;

            [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2208")]
            internal int[] Resolve(int pageCount)
            {
                if (_pages != null)
                {
                    return _pages.Any(page => page < 0 || page >= pageCount)
                        ? throw new ArgumentOutOfRangeException("pages", $"The page numbers must be between 0 and {pageCount - 1}. The PDF has {pageCount} pages in total.")
                        : _pages;
                }

                if (_range.HasValue)
                {
                    var (offset, length) = _range.Value.GetOffsetAndLength(pageCount);

                    return [.. Enumerable.Range(offset, length)];
                }

                return [.. Enumerable.Range(0, pageCount)];
            }
        }
    }
}