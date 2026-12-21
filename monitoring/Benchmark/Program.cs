using System.Diagnostics;
using PDFtoImage;
using SkiaSharp;
#if PARALLEL
using PDFtoImage.Parallel;
#endif

// One process per sample. Read the fixture before timing and validate JPEGs afterwards.
const int pageCount = 20;
const int width = 840;
const int height = 1190;
var input = File.ReadAllBytes(args[0]);
var scenario = args[1];
var options = new RenderOptions(Dpi: 144, Width: width, Height: height);
var pages = new List<byte[]>();
var timer = new Stopwatch();
double warmupMs = 0;
int iterations = 1;

void Encode(SKBitmap image)
{
    using (image)
    using (var buffer = new MemoryStream())
    {
        if (!image.Encode(buffer, SKEncodedImageFormat.Jpeg, 85))
            throw new InvalidDataException("JPEG encoding failed.");
        pages.Add(buffer.ToArray());
    }
}

switch (scenario)
{
    case "pages":
        // Amortize first-call overhead for the short metadata query.
        iterations = 50;
        timer.Start();
        for (var i = 0; i < iterations; i++)
        {
            using var stream = new MemoryStream(input);
            if (Conversion.GetPageCount(stream) != pageCount)
                throw new InvalidDataException("Incorrect page count.");
        }
        timer.Stop();
        break;
    case "jpeg":
        timer.Start();
        using (var stream = new MemoryStream(input))
        {
            foreach (var image in Conversion.ToImages(stream, options: options))
                Encode(image);
        }
        timer.Stop();
        break;
#if PARALLEL
    case "cold":
#if HAS_WARMUP
    case "warm":
#endif
        await using (var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 2 }))
        {
#if HAS_WARMUP
            if (scenario == "warm")
            {
                timer.Start();
                await processor.WarmupAsync();
                warmupMs = timer.Elapsed.TotalMilliseconds;
            }
#endif
            timer.Restart();
            using var stream = new MemoryStream(input);
            await foreach (var image in processor.ToImagesAsync(stream, options: options))
                Encode(image);
            timer.Stop();
        }
        break;
#endif
    default:
        throw new ArgumentException("Unsupported scenario.");
}

if (scenario != "pages")
{
    if (pages.Count != pageCount)
        throw new InvalidDataException($"Expected {pageCount} pages, got {pages.Count}.");

    foreach (var bytes in pages)
    {
        using var jpeg = SKBitmap.Decode(bytes);
        if (jpeg == null || jpeg.Width != width || jpeg.Height != height)
            throw new InvalidDataException("Invalid JPEG dimensions.");
    }
}

Console.WriteLine(FormattableString.Invariant(
    $"sample {timer.Elapsed.TotalMilliseconds / iterations:R} {warmupMs:R} {Environment.Version} {Process.GetCurrentProcess().Id}"));
