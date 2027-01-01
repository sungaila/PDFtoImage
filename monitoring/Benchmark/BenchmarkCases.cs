using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using PDFtoImage;
using SkiaSharp;
#if HAS_WARMUP
using PDFtoImage.Parallel;
#endif

internal static class BenchmarkCases
{
    private record struct Result(double Ms, double Warmup = 0, long RetainedBytes = -1, long AllocatedBytes = -1);

    internal static async Task RunAsync(string path, string[] args, bool memoryOnly)
    {
        var input = File.ReadAllBytes(path);
        var operation = args[0];
        var parallel = operation is "raw" or "input" or "documents";
        using var memory = memoryOnly ? new MemorySampler(parallel) : null;
        var result = operation switch
        {
            "metadata" => MeasureMetadata(input, args, memory),
            "control-png" => MeasurePng(input, memory),
#if HAS_WARMUP
            "raw" => await MeasureRawAsync(input, args, memory),
            "input" => await MeasureInputAsync(path, input, args, memory),
            "documents" => await MeasureSwitchingAsync(input, args, memory),
#endif
            _ => MeasureImage(input, args, memory)
        };
        Console.WriteLine(memory == null
            ? FormattableString.Invariant($"sample {result.Ms:R} {result.Warmup:R} {Environment.Version} {Process.GetCurrentProcess().Id}")
            : FormattableString.Invariant($"{memory.Finish()} {result.RetainedBytes} {result.AllocatedBytes}"));
    }

    private static Result MeasureMetadata(byte[] input, string[] args, MemorySampler? memory)
    {
        var expectedCount = Number(args[2]);
        var expectedSize = new SizeF(float.Parse(args[3], CultureInfo.InvariantCulture), float.Parse(args[4], CultureInfo.InvariantCulture));
        var queries = Number(args[5]);
        Func<Stream, object> query = args[1] switch
        {
            "count" => stream => Conversion.GetPageCount(stream),
            "size" => stream => Conversion.GetPageSize(stream),
            "sizes" => stream => Conversion.GetPageSizes(stream).ToArray(),
            _ => throw new ArgumentException("Unknown metadata query.")
        };
        using (var stream = new MemoryStream(input, writable: false))
            query(stream);
        var results = new object[queries];
        var timer = Stopwatch.StartNew();
        for (var i = 0; i < results.Length; i++)
        {
            using var stream = new MemoryStream(input, writable: false);
            results[i] = query(stream);
        }
        timer.Stop();
        memory?.Stop();
        foreach (var result in results)
        {
            var valid = result switch
            {
                int count => count == expectedCount,
                SizeF size => Matches(size, expectedSize),
                SizeF[] sizes => sizes.Length == expectedCount && Matches(sizes[0], expectedSize) &&
                    sizes.All(size => size.Width > 0 && size.Height > 0),
                _ => false
            };
            if (!valid)
                throw new InvalidDataException("Unexpected document metadata.");
        }
        return new Result(timer.Elapsed.TotalMilliseconds / queries);
    }

    private static bool Matches(SizeF actual, SizeF expected) =>
        Math.Abs(actual.Width - expected.Width) < 0.02 && Math.Abs(actual.Height - expected.Height) < 0.02;

    private static Result MeasureImage(byte[] input, string[] args, MemorySampler? memory)
    {
        RenderOptions options;
        int width, height;
        switch (args[0])
        {
            case "tile":
                width = Number(args[1]);
                height = Number(args[2]);
                var dpi = Number(args[3]);
                var tiling = bool.Parse(args[4]);
                options = dpi == 0 ? new RenderOptions(Width: width, Height: height, UseTiling: tiling)
                    : new RenderOptions(Dpi: dpi, UseTiling: tiling);
                if (dpi != 0)
                {
                    width = (int)(595 * (dpi / 72f));
                    height = (int)(842 * (dpi / 72f));
                }
                break;
            case "preview":
                (width, height) = (200, 250);
                options = new RenderOptions(Width: width, Height: height, WithFormFill: bool.Parse(args[1]));
                break;
            case "background":
                (width, height) = (2480, 3508);
                options = new RenderOptions(Width: width, Height: height,
                    BackgroundColor: new SKColor(255, 255, 255, (byte)Number(args[1])));
                break;
            case "control-preview":
                (width, height) = (320, 160);
                options = new RenderOptions(Width: width, WithAspectRatio: true);
                break;
            case "control-crop":
                (width, height) = (320, 160);
                options = new RenderOptions(Dpi: 72, Rotation: PdfRotation.Rotate90,
                    Bounds: new RectangleF(Number(args[1]), Number(args[2]), width, height), DpiRelativeToBounds: true);
                break;
            default:
                throw new ArgumentException("Unknown image case.");
        }

        // Warm the same rendering path; dispose the warm-up bitmap before timing.
        using (var warm = Conversion.ToImage(input, options: options))
            ValidateBitmap(warm, width, height);
        var timer = Stopwatch.StartNew();
        using var bitmap = Conversion.ToImage(input, options: options);
        timer.Stop();
        memory?.Stop();
        ValidateBitmap(bitmap, width, height);
        return new Result(timer.Elapsed.TotalMilliseconds);
    }

    private static Result MeasurePng(byte[] input, MemorySampler? memory)
    {
        var options = new RenderOptions(Width: 840, Height: 420);
        using var output = new MemoryStream();
        Conversion.SavePng(output, input, options: options);
        output.SetLength(0);
        output.Capacity = 0;
        var timer = Stopwatch.StartNew();
        Conversion.SavePng(output, input, options: options);
        timer.Stop();
        memory?.Stop();
        output.Position = 0;
        using var codec = SKCodec.Create(output);
        if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Png)
            throw new InvalidDataException("Invalid PNG output.");
        using var bitmap = SKBitmap.Decode(codec);
        ValidateBitmap(bitmap, 840, 420);
        return new Result(timer.Elapsed.TotalMilliseconds);
    }

    private static void ValidateBitmap(SKBitmap? image, int width, int height)
    {
        if (image == null || image.Width != width || image.Height != height || image.GetPixels() == IntPtr.Zero)
            throw new InvalidDataException($"Expected {width} x {height}, received {image?.Width} x {image?.Height}.");

        // Cheap smoke check outside the timed interval, not a golden-image comparison.
        var first = image.GetPixel(0, 0);
        for (var y = 0; y < height; y += Math.Max(1, height / 128))
            for (var x = 0; x < width; x += Math.Max(1, width / 128))
                if (image.GetPixel(x, y) != first)
                    return;
        throw new InvalidDataException("Rendered fixture has no sampled pixel variation.");
    }

    private static int Number(string value) => int.Parse(value, CultureInfo.InvariantCulture);

#if HAS_WARMUP
    private static ProcessorTransferMode Mode(string value) =>
        value == "mmf" ? ProcessorTransferMode.MemoryMappedFile : ProcessorTransferMode.Ipc;

    private static async Task<Result> MeasureRawAsync(byte[] input, string[] args, MemorySampler? memory)
    {
        var width = Number(args[2]);
        var height = Number(args[3]);
        var pages = Number(args[4]);
        var options = new RenderOptions(Width: width, Height: height);
        await using var processor = new ParallelPdfProcessor(new ProcessorOptions
        {
            WorkerCount = 1, MaxParallelismPerDocument = 1, TransferMode = Mode(args[1])
        });
        var timer = Stopwatch.StartNew();
        await processor.WarmupAsync();
        using (var warm = new MemoryStream(input, writable: false))
        using (await processor.ToImageAsync(warm, options: options)) { }
        var warmup = timer.Elapsed.TotalMilliseconds;
        using var stream = new MemoryStream(input, writable: false);
        if (pages == 1)
        {
            timer.Restart();
            using var bitmap = await processor.ToImageAsync(stream, options: options);
            timer.Stop();
            memory?.Stop();
            ValidateBitmap(bitmap, width, height);
            return new Result(timer.Elapsed.TotalMilliseconds, warmup);
        }

        var count = 0;
        var valid = true;
        timer.Restart();
        await foreach (var image in processor.ToImagesAsync(stream, Enumerable.Repeat(0, pages), options: options))
        {
            using (image)
                valid &= image.Width == width && image.Height == height;
            count++;
        }
        timer.Stop();
        memory?.Stop();
        if (!valid || count != pages)
            throw new InvalidDataException("Unexpected raw bitmap sequence.");
        return new Result(timer.Elapsed.TotalMilliseconds, warmup, memory?.LastBytes ?? -1);
    }

    private static async Task<Result> MeasureInputAsync(string path, byte[] input, string[] args, MemorySampler? memory)
    {
        var transfer = Mode(args[1]);
        var kind = args[2];
        var pages = Number(args[3]);
        var queries = Number(args[4]);
        await using var processor = new ParallelPdfProcessor(new ProcessorOptions
        {
            WorkerCount = 1, TransferMode = transfer, ReuseFileStream = kind == "reuse"
        });
        Stream Open() => kind switch
        {
            "reuse" or "copy" => File.OpenRead(path),
            "unseekable" => new UnseekableStream(input),
            _ => new MemoryStream(input, writable: false)
        };
        var timer = Stopwatch.StartNew();
        await processor.WarmupAsync();
        using (var warm = Open())
            await processor.GetPageCountAsync(warm);
        var warmup = timer.Elapsed.TotalMilliseconds;
        var counts = new int[queries];
        var allocations = memory != null && transfer == ProcessorTransferMode.Ipc;
        var before = allocations ? GC.GetTotalAllocatedBytes(precise: true) : 0;
        timer.Restart();
        for (var i = 0; i < queries; i++)
        {
            using var stream = Open();
            counts[i] = await processor.GetPageCountAsync(stream);
        }
        timer.Stop();
        var allocated = allocations ? (GC.GetTotalAllocatedBytes(precise: true) - before) / queries : -1;
        memory?.Stop();
        if (counts.Any(count => count != pages))
            throw new InvalidDataException("Incorrect page count.");
        return new Result(timer.Elapsed.TotalMilliseconds / queries, warmup, AllocatedBytes: allocated);
    }

    private static async Task<Result> MeasureSwitchingAsync(byte[] input, string[] args, MemorySampler? memory)
    {
        using var first = new MemoryStream(input, writable: false);
        using var second = new MemoryStream(File.ReadAllBytes(args[1]), writable: false);
        var alternating = args[2] == "alternating";
        var options = new RenderOptions(Width: 125, Height: 155);
        await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 2, MaxParallelismPerDocument = 1 });
        var timer = Stopwatch.StartNew();
        await processor.WarmupAsync();
        var warmup = timer.Elapsed.TotalMilliseconds;
        var sizes = new Size[6];
        timer.Restart();
        await using (var a = processor.ToImagesAsync(first, new[] { 0, 1, 2 }, options: options).GetAsyncEnumerator())
        await using (var b = processor.ToImagesAsync(second, new[] { 0, 1, 2 }, options: options).GetAsyncEnumerator())
        {
            for (var i = 0; i < sizes.Length; i++)
            {
                var document = (alternating ? i % 2 == 0 : i < 3) ? a : b;
                if (!await document.MoveNextAsync())
                    throw new InvalidDataException("Unexpected end of document.");
                using var image = document.Current;
                sizes[i] = new Size(image.Width, image.Height);
            }
        }
        timer.Stop();
        memory?.Stop();
        if (sizes.Any(size => size != new Size(125, 155)))
            throw new InvalidDataException("Unexpected thumbnail size.");
        return new Result(timer.Elapsed.TotalMilliseconds, warmup);
    }

    private sealed class UnseekableStream(byte[] input) : Stream
    {
        private readonly MemoryStream inner = new(input, writable: false);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) => inner.ReadAsync(buffer, token);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
#endif
}
