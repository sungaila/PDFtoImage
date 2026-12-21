using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using PDFtoImage;
using SkiaSharp;
#if PARALLEL
using PDFtoImage.Parallel;
#endif

internal static class DocumentScenarios
{
    private const int SizeQueries = 50;

    public static async Task<(double Ms, double Warmup)> MeasureAsync(byte[] input, string scenario, string sizeFile, int dpi, MemorySampler? memory)
    {
        var sizes = File.ReadLines(sizeFile).Select(line =>
        {
            var pair = line.Split(' ');
            return new SizeF(int.Parse(pair[0], CultureInfo.InvariantCulture), int.Parse(pair[1], CultureInfo.InvariantCulture));
        }).ToArray();

        switch (scenario)
        {
            case "sizes":
                return (MeasureSizes(input, sizes, memory), 0);
#if PARALLEL && HAS_WARMUP
            case "sizes-parallel":
                return await MeasureParallelSizesAsync(input, sizes, memory);
#endif
#if NET6_0_OR_GREATER
            case "render-async":
                using (var stream = new MemoryStream(input))
                    return (await MeasureRenderAsync(Conversion.ToImagesAsync(stream, options: new RenderOptions(Dpi: dpi)), sizes, dpi, memory), 0);
#if PARALLEL
            case "render-async-cold":
                return await MeasureParallelRenderAsync(input, sizes, dpi, memory, warm: false);
#if HAS_WARMUP
            case "render-async-warm":
                return await MeasureParallelRenderAsync(input, sizes, dpi, memory, warm: true);
#endif
#endif
#endif
            default:
                throw new ArgumentException("Unsupported document scenario.", nameof(scenario));
        }
    }

    private static double MeasureSizes(byte[] input, SizeF[] expected, MemorySampler? memory)
    {
        var results = new IEnumerable<SizeF>[SizeQueries];
        var timer = Stopwatch.StartNew();
        for (var i = 0; i < results.Length; i++)
        {
            using var stream = new MemoryStream(input);
            results[i] = Conversion.GetPageSizes(stream);
        }
        timer.Stop();
        memory?.Stop();
        ValidateSizes(results, expected);
        return timer.Elapsed.TotalMilliseconds / results.Length;
    }

    private static void ValidateSizes(IEnumerable<SizeF>[] results, SizeF[] expected)
    {
        if (results.Any(result => !result.SequenceEqual(expected)))
            throw new InvalidDataException("Unexpected page sizes or page order.");
    }

#if PARALLEL && HAS_WARMUP
    private static async Task<(double Ms, double Warmup)> MeasureParallelSizesAsync(byte[] input, SizeF[] expected, MemorySampler? memory)
    {
        var results = new IEnumerable<SizeF>[SizeQueries];
        await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
        var timer = Stopwatch.StartNew();
        await processor.WarmupAsync();
        var warmup = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        for (var i = 0; i < results.Length; i++)
        {
            using var stream = new MemoryStream(input);
            results[i] = await processor.GetPageSizesAsync(stream);
        }
        timer.Stop();
        memory?.Stop();
        ValidateSizes(results, expected);
        return (timer.Elapsed.TotalMilliseconds / results.Length, warmup);
    }
#endif

#if NET6_0_OR_GREATER
    private static async Task<double> MeasureRenderAsync(IAsyncEnumerable<SKBitmap> images, SizeF[] expected, int dpi, MemorySampler? memory)
    {
        var rendered = new List<Size>(expected.Length);
        var timer = Stopwatch.StartNew();
        await foreach (var image in images)
        {
            using (image)
                rendered.Add(new Size(image.Width, image.Height));
        }
        timer.Stop();
        memory?.Stop();
        var expectedPixels = expected.Select(size => new Size((int)(size.Width * dpi / 72), (int)(size.Height * dpi / 72)));
        if (!rendered.SequenceEqual(expectedPixels))
            throw new InvalidDataException("Unexpected number, dimensions or order of rendered pages.");
        return timer.Elapsed.TotalMilliseconds;
    }

#if PARALLEL
    private static async Task<(double Ms, double Warmup)> MeasureParallelRenderAsync(byte[] input, SizeF[] expected, int dpi, MemorySampler? memory, bool warm)
    {
        await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 2 });
        var warmup = 0d;
#if HAS_WARMUP
        if (warm)
        {
            var timer = Stopwatch.StartNew();
            await processor.WarmupAsync();
            warmup = timer.Elapsed.TotalMilliseconds;
        }
#endif
        using var stream = new MemoryStream(input);
        var elapsed = await MeasureRenderAsync(processor.ToImagesAsync(stream, options: new RenderOptions(Dpi: dpi)), expected, dpi, memory);
        return (elapsed, warmup);
    }
#endif
#endif
}
