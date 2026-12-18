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
        await processor.EncodeAsync(encoded, input, PDFtoImage.Parallel.ImageEncodingFormat.Png,
            renderOptions: new PDFtoImage.RenderOptions(Width: 128, Height: 64));
        using var decoded = SkiaSharp.SKBitmap.Decode(encoded.ToArray());
        if (decoded is not { Width: 128, Height: 64 })
            throw new InvalidOperationException("The worker did not encode the expected PNG image.");
#else
        Console.WriteLine("Renderer: PDFtoImage");
        using var bitmap = PDFtoImage.Conversion.ToImage(input, 0);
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
