namespace PDFtoImage
{
    /// <summary>Identifies a page and its position in a multi-page output request.</summary>
    /// <param name="SourceIndex">The zero-based page index in the source PDF.</param>
    /// <param name="OutputIndex">The zero-based position in the requested output order.</param>
    public readonly record struct PdfPageOutputContext(int SourceIndex, int OutputIndex);
}
