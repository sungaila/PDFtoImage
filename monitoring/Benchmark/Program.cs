using System.Diagnostics;
using PDFtoImage;
using SkiaSharp;
#if HAS_WARMUP
using PDFtoImage.Parallel;
#endif

// One process per sample. Read the fixture before timing and validate images afterwards.
const int pageCount = 20;
const int width = 840;
const int height = 1190;
var memoryOnly = args.LastOrDefault() == "--memory";
if (memoryOnly)
    args = args.Take(args.Length - 1).ToArray();
var scenario = args[1];
if (args.Length > 2 && args[2] == "--case")
{
    await BenchmarkCases.RunAsync(args[0], args.Skip(3).ToArray(), memoryOnly);
    return;
}
var singlePageEncoding = scenario.StartsWith("encoding-async-", StringComparison.Ordinal);
using var memory = memoryOnly ? new MemorySampler(singlePageEncoding || scenario is "cold" or "warm" or
    "sizes-parallel" or "render-async-cold" or "render-async-warm") : null;
var input = File.ReadAllBytes(args[0]);
if (args.Length > 2)
{
    var (ms, warmup) = await DocumentScenarios.MeasureAsync(input, scenario, args[2], int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture), memory);
    PrintResult(ms, warmup);
    return;
}

var options = new RenderOptions(Dpi: 144, Width: width, Height: height);
#if HAS_WARMUP
if (singlePageEncoding)
{
    var (format, expected) = scenario switch
    {
        "encoding-async-jpeg" => (ImageEncodingFormat.Jpeg, SKEncodedImageFormat.Jpeg),
        "encoding-async-png" => (ImageEncodingFormat.Png, SKEncodedImageFormat.Png),
        "encoding-async-webp" => (ImageEncodingFormat.Webp, SKEncodedImageFormat.Webp),
        _ => throw new ArgumentException("Unsupported encoding scenario.")
    };
    var encoding = format == ImageEncodingFormat.Png ? null : new ImageEncodingOptions { Quality = 85 };
    await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
    using var stream = new MemoryStream(input, writable: false);
    using var output = new MemoryStream();
    var watch = Stopwatch.StartNew();
    await processor.WarmupAsync();
    var startup = watch.Elapsed.TotalMilliseconds;
    watch.Restart();
    await processor.EncodeAsync(stream, output, format, page: 0, options: options, encodingOptions: encoding);
    watch.Stop();
    memory?.Stop();

    using var data = SKData.CreateCopy(output.ToArray());
    using var codec = SKCodec.Create(data);
    if (codec == null || codec.EncodedFormat != expected)
        throw new InvalidDataException($"Expected a {expected} image.");
    using var bitmap = SKBitmap.Decode(codec);
    if (bitmap == null || bitmap.Width != width || bitmap.Height != height)
        throw new InvalidDataException($"Invalid {expected} dimensions.");
    PrintResult(watch.Elapsed.TotalMilliseconds, startup);
    return;
}
#endif
var pages = new byte[pageCount][];
var timer = new Stopwatch();
double warmupMs = 0;
int iterations = 1;

byte[] Encode(SKBitmap image)
{
    using (image)
    using (var buffer = new MemoryStream())
    {
        if (!image.Encode(buffer, SKEncodedImageFormat.Jpeg, 85))
            throw new InvalidDataException("JPEG encoding failed.");
        return buffer.ToArray();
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
            var page = 0;
            foreach (var image in Conversion.ToImages(stream, options: options))
                pages[page++] = Encode(image);
        }
        timer.Stop();
        break;
#if HAS_WARMUP
    case "cold":
    case "warm":
        await using (var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 2 }))
        {
            if (scenario == "warm")
            {
                timer.Start();
                await processor.WarmupAsync();
                warmupMs = timer.Elapsed.TotalMilliseconds;
            }
            var encoding = new ImageEncodingOptions { Quality = 85 };
            var parallelism = new ParallelOptions { MaxDegreeOfParallelism = 2 };
            timer.Restart();
            await Parallel.ForEachAsync(Enumerable.Range(0, pageCount), parallelism, async (page, token) =>
            {
                using var stream = new MemoryStream(input, writable: false);
                using var output = new MemoryStream();
                await processor.EncodeAsync(stream, output, ImageEncodingFormat.Jpeg, page, options: options,
                    encodingOptions: encoding, cancellationToken: token);
                pages[page] = output.ToArray();
            });
            timer.Stop();
            memory?.Stop();
        }
        break;
#endif
    default:
        throw new ArgumentException("Unsupported scenario.");
}

memory?.Stop();
if (scenario != "pages")
{
    foreach (var bytes in pages)
    {
        if (bytes is not [0xff, 0xd8, ..])
            throw new InvalidDataException("Missing page or invalid JPEG header.");
        using var jpeg = SKBitmap.Decode(bytes);
        if (jpeg == null || jpeg.Width != width || jpeg.Height != height)
            throw new InvalidDataException("Invalid JPEG dimensions.");
    }
}

PrintResult(timer.Elapsed.TotalMilliseconds / iterations, warmupMs);

void PrintResult(double milliseconds, double warmup) =>
    Console.WriteLine(memory?.Finish() ?? FormattableString.Invariant(
        $"sample {milliseconds:R} {warmup:R} {Environment.Version} {Process.GetCurrentProcess().Id}"));
