using System.Drawing;
using System.Linq;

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
    }
}