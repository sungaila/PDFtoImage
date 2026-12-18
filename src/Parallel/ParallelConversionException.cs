using System;

namespace PDFtoImage.Parallel
{
    /// <summary>
    /// Represents an error reported by, or communicating with, a PDF conversion worker process.
    /// </summary>
    public sealed class ParallelConversionException : Exception
    {
        /// <summary>
        /// Gets the remote exception type name or worker failure category.
        /// </summary>
        public string RemoteExceptionType { get; }

        /// <summary>Gets the category of the failure.</summary>
        public ParallelConversionError Error { get; }

        /// <summary>Gets the expired timeout phase, if the failure was a timeout.</summary>
        public ParallelTimeoutPhase? TimeoutPhase { get; }

        internal bool IsRemoteError { get; }

        internal ParallelConversionException(string remoteExceptionType, string message, string? remoteStackTrace,
            Exception? innerException = null, ParallelConversionError error = ParallelConversionError.Unknown,
            ParallelTimeoutPhase? timeoutPhase = null, bool isRemoteError = false)
            : base(message + (string.IsNullOrWhiteSpace(remoteStackTrace) ? string.Empty : Environment.NewLine + remoteStackTrace), innerException)
        {
            RemoteExceptionType = remoteExceptionType;
            Error = error;
            TimeoutPhase = timeoutPhase;
            IsRemoteError = isRemoteError;
        }

        internal static ParallelConversionException FromTimeout(ParallelTimeoutPhase phase, Exception cause) =>
            new(nameof(TimeoutException), $"The PDF conversion timed out during {phase}.", null, cause, ParallelConversionError.Timeout, phase);

        internal static ParallelConversionException FromError(ParallelConversionError error, string message, Exception? cause = null) =>
            new(cause?.GetType().FullName ?? error.ToString(), message, null, cause, error);
    }
}