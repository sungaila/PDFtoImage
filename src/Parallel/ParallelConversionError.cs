namespace PDFtoImage.Parallel
{
    /// <summary>Identifies the cause of a failed PDF conversion.</summary>
    public enum ParallelConversionError
    {
        /// <summary>The cause is unknown or the error code is not recognized.</summary>
        Unknown = 0,

        /// <summary>PDFium could not parse the document.</summary>
        InvalidDocument = 1,

        /// <summary>The document requires a password.</summary>
        PasswordRequired = 2,

        /// <summary>The supplied password could not open the document.</summary>
        InvalidPassword = 3,

        /// <summary>PDFium does not support the document's security scheme.</summary>
        UnsupportedDocumentSecurity = 4,

        /// <summary>The PDF source could not be read or opened.</summary>
        DocumentAccessFailed = 5,

        /// <summary>PDFium could not load or inspect the requested page.</summary>
        PageNotFound = 6,

        /// <summary>The rendering options are invalid for the requested operation.</summary>
        InvalidRenderOptions = 7,

        /// <summary>The raster could not be produced.</summary>
        RenderFailed = 8,

        /// <summary>The image encoder could not encode the raster.</summary>
        EncodingFailed = 9,

        /// <summary>An input, raster, or transfer limit was exceeded.</summary>
        ResourceLimitExceeded = 10,

        /// <summary>An operation on a temporary PDF or image file failed.</summary>
        TemporaryStorageFailed = 11,

        /// <summary>A configured deadline expired.</summary>
        Timeout = 12,

        /// <summary>The worker process terminated unexpectedly.</summary>
        WorkerCrashed = 13,

        /// <summary>The worker could not start or complete its handshake.</summary>
        WorkerStartupFailed = 14,

        /// <summary>An IPC exchange was interrupted or contained an invalid message.</summary>
        CommunicationFailed = 15,

        /// <summary>Reserved for an admission limit. The processor does not currently return this value.</summary>
        QueueFull = 16
    }

    /// <summary>Identifies the deadline that expired during a conversion.</summary>
    public enum ParallelTimeoutPhase
    {
        /// <summary>The worker did not connect and complete its handshake in time.</summary>
        WorkerStartup = 1,

        /// <summary>The operation did not acquire a worker slot in time.</summary>
        Queue = 2,

        /// <summary>A worker operation did not complete in time.</summary>
        Render = 3
    }
}