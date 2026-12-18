namespace PDFtoImage.Parallel
{
    /// <summary>Output image formats supported by the parallel PDF processor.</summary>
    public enum ImageEncodingFormat
    {
        /// <summary>Lossless PNG.</summary>
        Png = 0,

        /// <summary>JPEG.</summary>
        Jpeg = 1,

        /// <summary>WebP.</summary>
        Webp = 2
    }

    /// <summary>Options used when encoding a rendered page in a worker.</summary>
    public sealed record ImageEncodingOptions
    {
        /// <summary>
        /// JPEG or WebP quality in the inclusive range 0 to 100. The default <see langword="null"/>
        /// uses quality 100. WebP at quality 100 is lossless. For PNG this property must be <see langword="null"/>.
        /// </summary>
        public int? Quality { get; init; }
    }
}