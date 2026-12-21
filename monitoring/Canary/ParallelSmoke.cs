#if PARALLEL
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PDFtoImage.Parallel;
using SkiaSharp;

namespace PDFtoImage.Tests;

[TestClass]
public sealed class ParallelSmoke
{
    private const string Document = "../Assets/Wikimedia_Commons_web.pdf";
    private const string Mixed = "mixed-document.pdf";

    [TestMethod, TestCategory("Parallel")]
    public async Task WarmupWorkers()
    {
        await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 2 });
        await processor.WarmupAsync();
        using var pdf = File.OpenRead(Document);
        Assert.AreEqual(20, await processor.GetPageCountAsync(pdf));
    }

    [TestMethod, TestCategory("Parallel")]
    public async Task ReadPageSizes()
    {
        using var serial = File.OpenRead(Mixed);
        using var pdf = File.OpenRead(Mixed);
        await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
        Assert.AreSequenceEqual(Conversion.GetPageSizes(serial), await processor.GetPageSizesAsync(pdf));
    }

    [TestMethod, TestCategory("Parallel")]
    [DataRow(ImageEncodingFormat.Jpeg, SKEncodedImageFormat.Jpeg)]
    [DataRow(ImageEncodingFormat.Png, SKEncodedImageFormat.Png)]
    [DataRow(ImageEncodingFormat.Webp, SKEncodedImageFormat.Webp)]
    public async Task EncodePage(ImageEncodingFormat format, SKEncodedImageFormat expectedFormat)
    {
        using var pdf = File.OpenRead(Document);
        using var output = new MemoryStream();
        await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
        await processor.EncodeAsync(pdf, output, format, options: new RenderOptions(Width: 256, Height: 362));
        using var data = SKData.CreateCopy(output.ToArray());
        using var codec = SKCodec.Create(data);
        Assert.IsNotNull(codec);
        Assert.AreEqual(expectedFormat, codec.EncodedFormat);
        using var bitmap = SKBitmap.Decode(codec);
        Assert.IsNotNull(bitmap);
        Assert.AreEqual(256, bitmap.Width);
        Assert.AreEqual(362, bitmap.Height);
    }

    [TestMethod, TestCategory("Parallel")]
    public async Task RenderFormFields()
    {
        const string form = "../Assets/hundesteuer-anmeldung.pdf";
        var options = new RenderOptions(Dpi: 40, WithFormFill: true);
        using var serial = File.OpenRead(form);
        using var expected = Conversion.ToImage(serial, options: options);
        using var pdf = File.OpenRead(form);
        await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
        using var image = await processor.ToImageAsync(pdf, options: options);
        TestUtils.AssertBitmapsEqual(expected, image);
    }

    [TestMethod, TestCategory("Parallel")]
    public Task RenderMixedPageSizes() => ComparePages(Mixed, new RenderOptions(Dpi: 36));

    [TestMethod, TestCategory("Parallel")]
    public Task RenderPagesInWorkers() => ComparePages(Document, new RenderOptions(Width: 256, Height: 362));

    private static async Task ComparePages(string path, RenderOptions options)
    {
        int[] pages = [0, 1, 2, 3];
        using var serialPdf = File.OpenRead(path);
        using var expected = Conversion.ToImages(serialPdf, pages, options: options).GetEnumerator();
        using var parallelPdf = File.OpenRead(path);
        await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 2 });
        var rendered = 0;
        await foreach (var image in processor.ToImagesAsync(parallelPdf, pages, options: options))
        {
            using (image)
            {
                Assert.IsTrue(expected.MoveNext());
                using var serial = expected.Current;
                TestUtils.AssertBitmapsEqual(serial, image);
                rendered++;
            }
        }

        Assert.AreEqual(pages.Length, rendered);
    }
}
#endif
