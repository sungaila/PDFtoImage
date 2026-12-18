using System;

namespace PDFtoImage.Parallel
{
    /// <summary>
    /// Settings for a <see cref="ParallelPdfProcessor"/>. The <see cref="IParallelPdfProcessor"/> reads them once during construction.
    /// </summary>
    public sealed record ProcessorOptions
    {
        internal static readonly TimeSpan DefaultWorkerStartupTimeout = TimeSpan.FromSeconds(30);
        internal static readonly TimeSpan MaximumTimerDuration = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

        /// <summary>
        /// Maximum number of worker processes kept by the pool. Workers start on demand.
        /// A positive value is required; <see langword="null"/> uses <see cref="System.Environment.ProcessorCount"/>.
        /// </summary>
        public int? WorkerCount { get; init; }

        /// <summary>
        /// Maximum number of simultaneous operations admitted to the worker pool, including document loading
        /// and page rendering. A positive value adds memory backpressure when <see cref="WorkerCount"/>
        /// is large. <see langword="null"/> adds no limit beyond <see cref="WorkerCount"/>.
        /// Input streams in <see cref="ProcessorTransferMode.Ipc"/> mode are buffered before entering these slots.
        /// Cleanup does not wait for render slots. Returned bitmaps are owned by the caller and are not counted.
        /// </summary>
        public int? SlotCount { get; init; }

        /// <summary>Maximum PDF input size in bytes. <see langword="null"/> adds no limit.</summary>
        public long? MaxPdfBytes { get; init; }

        /// <summary>Maximum number of pages in an input PDF. <see langword="null"/> adds no limit.</summary>
        public int? MaxPageCount { get; init; }

        /// <summary>
        /// Maximum width times height of a rendered page in pixels. <see langword="null"/> adds no limit.
        /// At 300 DPI (print quality), an A4 page (210 × 297 mm) is approximately 2,481 × 3,508 pixels
        /// (8.70 million pixels). A US Letter page (8.5 × 11 inches) is 2,550 × 3,300 pixels
        /// (8.42 million pixels).
        /// </summary>
        public long? MaxRenderPixels { get; init; }

        /// <summary>Maximum stride times height in bytes of the final raw raster. <see langword="null"/> adds no limit.</summary>
        public long? MaxBitmapBytes { get; init; }

        /// <summary>
        /// Maximum outstanding render jobs per page enumeration, including queued jobs and buffered results.
        /// <see langword="null"/> uses the default look-ahead based on pool capacity.
        /// </summary>
        public int? MaxParallelismPerDocument { get; init; }

        /// <summary>Deadline for a worker to connect and complete its handshake. The default is 30 seconds. <see langword="null"/> disables it.</summary>
        public TimeSpan? WorkerStartupTimeout { get; init; } = DefaultWorkerStartupTimeout;

        /// <summary>Deadline to acquire a worker slot after input preparation. The default <see langword="null"/> disables it.</summary>
        public TimeSpan? QueueTimeout { get; init; }

        /// <summary>
        /// Deadline for one worker operation after startup, including loading, metadata, rendering or encoding and its response.
        /// Applies separately to document unloading. The default <see langword="null"/> disables it.
        /// </summary>
        public TimeSpan? RenderTimeout { get; init; }

        /// <summary>
        /// Maximum age of a worker after its handshake. An expired worker completes its current job before retirement.
        /// The default <see langword="null"/> disables recycling.
        /// </summary>
        public TimeSpan? MaxWorkerLifetime { get; init; }

        /// <summary>
        /// Maximum number of jobs a worker handles before retiring. The default <see langword="null"/> disables this limit.
        /// Each render, encode, or metadata operation counts once, including failed attempts. Warmup and cleanup do not count.
        /// If <see cref="MaxWorkerLifetime"/> is also set, the first limit reached triggers retirement.
        /// </summary>
        public int? MaxJobsPerWorker { get; init; }

        /// <summary>
        /// How PDFs and images are exchanged with workers. The default
        /// <see cref="ProcessorTransferMode.Ipc"/> transfers data through local pipes.
        /// <see cref="ProcessorTransferMode.MemoryMappedFile"/> uses files and file-backed bitmap mappings.
        /// </summary>
        public ProcessorTransferMode TransferMode { get; init; }

        /// <summary>
        /// In <see cref="ProcessorTransferMode.MemoryMappedFile"/> mode, reuse a readable, seekable
        /// <see cref="System.IO.FileStream"/> without copying its PDF to a temporary file.
        /// Its current position is ignored; the whole file is rendered from offset zero.
        /// The file must remain unchanged while it is being rendered. If it cannot be reopened for reading,
        /// the processor copies the stream instead. The default is <see langword="true"/>; this setting has
        /// no effect in <see cref="ProcessorTransferMode.Ipc"/> mode.
        /// </summary>
        public bool ReuseFileStream { get; init; } = true;

        /// <summary>
        /// Directory for temporary PDFs, raw bitmaps and encoded images in <see cref="ProcessorTransferMode.MemoryMappedFile"/> mode.
        /// <see langword="null"/> uses <see cref="System.IO.Path.GetTempPath()"/>. A specified directory is resolved
        /// to an absolute path and created when the processor is constructed. Temporary files are deleted by the host
        /// when their requests finish or are cancelled; the directory itself is retained. On a multi-user host,
        /// choose a private directory that other users cannot read or modify. Newly created Unix directories
        /// allow access only to the owner (0700, subject to umask); existing directory permissions and Windows
        /// ACLs are not changed. Securing the directory and its parent directories is the caller's responsibility.
        /// </summary>
        public string? TempDirectory { get; init; }
    }
}