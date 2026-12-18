namespace PDFtoImage.FrameworkTests.AspNetCore
{
    public class Program
    {
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);
#if PDFTOIMAGE_PARALLEL
#pragma warning disable CA1416
            builder.Services.AddSingleton<PDFtoImage.Parallel.IParallelPdfProcessor>(_ =>
                new PDFtoImage.Parallel.ParallelPdfProcessor(
                    new PDFtoImage.Parallel.ProcessorOptions { WorkerCount = 2 }));
#pragma warning restore CA1416
#endif
            var app = builder.Build();

            app.MapGet("/", GetOutput);
#if PDFTOIMAGE_PARALLEL
            app.MapGet("/parallel/encoded", GetEncoded);
#endif

            app.Run();
        }

#if PDFTOIMAGE_PARALLEL
        private static async Task<IResult> GetEncoded(IWebHostEnvironment hostingEnvironment,
            PDFtoImage.Parallel.IParallelPdfProcessor processor, CancellationToken cancellationToken)
        {
            await using var input = File.OpenRead(Path.Combine(hostingEnvironment.WebRootPath, "SocialPreview.pdf"));
            var sizes = await processor.GetPageSizesAsync(input, leaveOpen: true, cancellationToken: cancellationToken);
            if (sizes.Count != 1 || sizes[0].Width <= 0 || sizes[0].Height <= 0)
                return Results.Problem("Unexpected PDF page metadata.");

            using var output = new MemoryStream();
            await processor.EncodeAsync(output, input, PDFtoImage.Parallel.ImageEncodingFormat.Png,
                renderOptions: new PDFtoImage.RenderOptions(Width: 128, Height: 64), cancellationToken: cancellationToken);
            return Results.File(output.ToArray(), "image/png");
        }

        private static async Task<string> GetOutput(IWebHostEnvironment hostingEnvironment, PDFtoImage.Parallel.IParallelPdfProcessor processor)
#else
        private static string GetOutput(IWebHostEnvironment hostingEnvironment)
#endif
        {
            try
            {
                using var input = new FileStream(Path.Combine(hostingEnvironment.WebRootPath, "SocialPreview.pdf"), FileMode.Open, FileAccess.Read);

#pragma warning disable IDE0079
#pragma warning disable CA1416
#if PDFTOIMAGE_PARALLEL
                using var bitmap = await processor.ToImageAsync(input, 0);
#else
                using var bitmap = PDFtoImage.Conversion.ToImage(input, 0);
#endif
#pragma warning restore CA1416
#pragma warning restore IDE0079

                return $"SocialPreview.pdf size: {bitmap.Width}x{bitmap.Height}";
            }
            catch (Exception ex)
            {
                return ex.ToString();
            }
        }
    }
}
