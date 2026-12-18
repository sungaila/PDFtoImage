namespace PDFtoImage.Parallel
{
    /// <summary>
    /// Suggested priorities for PDF conversion requests. Use the integral value or supply any <see cref="int"/>.
    /// Higher values are dispatched first when a worker slot becomes available. Equal values are dispatched in
    /// arrival order. Running work is not interrupted and sustained higher-priority traffic can starve lower priorities.
    /// </summary>
    public enum RequestPriority : int
    {
        /// <summary>The lowest possible priority.</summary>
        Lowest = int.MinValue,

        /// <summary>A priority below the default.</summary>
        Low = -1,

        /// <summary>The priority used when the caller does not specify one.</summary>
        Default = 0,

        /// <summary>A priority above the default.</summary>
        High = 1,

        /// <summary>The highest possible priority.</summary>
        Highest = int.MaxValue
    }
}