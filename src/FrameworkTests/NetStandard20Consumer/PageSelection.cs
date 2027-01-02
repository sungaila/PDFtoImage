using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PDFtoImage.FrameworkTests.NetStandard20Consumer
{
    public static class PageSelection
    {
        public static SizeF GetLastPageSize(byte[] pdf) => Conversion.GetPageSize(pdf, ^1);

        public static int RenderLastPageWidth(byte[] pdf)
        {
            using var page = Conversion.ToImage(pdf, ^1, options: new RenderOptions { Dpi = 72 });
            return page.Width;
        }

        public static int RenderFirstPageWidth(byte[] pdf)
        {
            using var page = Conversion.ToImages(pdf, 0..1, options: new RenderOptions { Dpi = 72 }).Single();
            return page.Width;
        }

        public static async Task<int> RenderAsync(byte[] pdf, CancellationToken cancellationToken)
        {
            IPdfDocument document = await IPdfDocument.OpenAsync(pdf, cancellationToken: cancellationToken).ConfigureAwait(false);
            await using var lifetime = document.ConfigureAwait(false);
            var width = 0;
            await foreach (var image in document.ToImagesAsync(0..1, new RenderOptions(Dpi: 72), cancellationToken).ConfigureAwait(false))
            {
                using (image)
                    width += image.Width;
            }

            await foreach (var image in Conversion.ToImagesAsync(pdf, 0..1,
                options: new RenderOptions(Dpi: 72), cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                using (image)
                    width += image.Width;
            }

            return width;
        }
    }
}
