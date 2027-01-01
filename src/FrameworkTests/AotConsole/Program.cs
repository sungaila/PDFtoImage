using System.Runtime.InteropServices;

namespace PDFtoImage.FrameworkTests.AotConsole;

public static class Program
{
    private const int ExpectedWidth = 5333;
    private const int ExpectedHeight = 2666;

    public static async Task Main()
    {
        Console.WriteLine($"Framework: {RuntimeInformation.FrameworkDescription}");
        Console.WriteLine($"OS: {RuntimeInformation.OSDescription}");
        Console.WriteLine($"Process architecture: {RuntimeInformation.ProcessArchitecture}");
        Console.WriteLine();

        Directory.SetCurrentDirectory(AppContext.BaseDirectory);

        using var input = new FileStream(
            "SocialPreview.pdf",
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);

#if PDFTOIMAGE_PARALLEL
        Console.WriteLine("Renderer: PDFtoImage.Parallel");
        await using var processor = new PDFtoImage.Parallel.ParallelPdfProcessor(
            new PDFtoImage.Parallel.ProcessorOptions { WorkerCount = 2 });
        using var bitmap = await processor.ToImageAsync(input, 0, leaveOpen: true);
        var count = await processor.GetPageCountAsync(input, leaveOpen: true);
        var sizes = await processor.GetPageSizesAsync(input, leaveOpen: true);
        if (count != 1 || sizes.Count != count || sizes[0] != await processor.GetPageSizeAsync(input, ^1, leaveOpen: true))
            throw new InvalidOperationException("The worker returned unexpected page metadata.");

        using var encoded = new MemoryStream();
        await processor.EncodeAsync(input, encoded, PDFtoImage.Parallel.ImageEncodingFormat.Png,
            options: new PDFtoImage.RenderOptions(Width: 128, Height: 64));
        using var decoded = SkiaSharp.SKBitmap.Decode(encoded.ToArray());
        if (decoded is not { Width: 128, Height: 64 })
            throw new InvalidOperationException("The worker did not encode the expected PNG image.");

        using var batchOutput = new MemoryStream();
        await processor.EncodePagesAsync(File.OpenRead("SocialPreview.pdf"),
            page => page == new PdfPageOutputContext(0, 0) ? batchOutput
                : throw new InvalidOperationException("Unexpected output page."),
            PDFtoImage.Parallel.ImageEncodingFormat.Png, 0..1, leaveOutputOpen: true,
            options: new RenderOptions(Width: 128, Height: 64));
        if (!batchOutput.ToArray().AsSpan().SequenceEqual(encoded.ToArray()))
            throw new InvalidOperationException("The worker batch did not encode the expected PNG image.");
#else
        Console.WriteLine("Renderer: PDFtoImage");
        using var bitmap = PDFtoImage.Conversion.ToImage(input, 0);
        await using IPdfDocument document = PdfDocument.Open(File.ReadAllBytes("SocialPreview.pdf"));
        using var preview = await document.ToImageAsync(options: new RenderOptions(Width: 128, Height: 64));
        if (document.PageCount != 1 || preview is not { Width: 128, Height: 64 })
            throw new InvalidOperationException("The document did not render the expected preview.");
#endif

        Console.WriteLine($"SocialPreview.pdf size: {bitmap.Width}x{bitmap.Height}");
        Console.WriteLine();

        if (ExpectedWidth != bitmap.Width || ExpectedHeight != bitmap.Height)
        {
            throw new InvalidOperationException($"Expected {ExpectedWidth}x{ExpectedHeight}, but received {bitmap.Width}x{bitmap.Height}.");
        }

        Console.WriteLine("PDFtoImage smoke test passed.");
    }
}
