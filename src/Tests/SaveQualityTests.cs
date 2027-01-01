using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkiaSharp;
using System;
using System.IO;
using System.Linq;

namespace PDFtoImage.Tests
{
    [TestClass]
    public sealed class SaveQualityTests : TestBase
    {
        private static readonly byte[] Pdf = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "Assets", "SocialPreview.pdf"));
        private static readonly RenderOptions Small = new(Dpi: 48);

        [TestMethod]
        [DataRow(SKEncodedImageFormat.Jpeg, 0)]
        [DataRow(SKEncodedImageFormat.Jpeg, 85)]
        [DataRow(SKEncodedImageFormat.Jpeg, 99)]
        [DataRow(SKEncodedImageFormat.Jpeg, 100)]
        [DataRow(SKEncodedImageFormat.Webp, 0)]
        [DataRow(SKEncodedImageFormat.Webp, 85)]
        [DataRow(SKEncodedImageFormat.Webp, 99)]
        [DataRow(SKEncodedImageFormat.Webp, 100)]
        public void QualityIsForwardedForEverySourceAndDestination(SKEncodedImageFormat format, int quality)
        {
            using var bitmap = Conversion.ToImage(Pdf, options: Small);
            using var data = bitmap.Encode(format, quality);
            var expected = data.ToArray();
            if (format == SKEncodedImageFormat.Webp)
                Assert.AreEqual(quality == 100 ? "VP8L" : "VP8 ", System.Text.Encoding.ASCII.GetString(expected, 12, 4));

            var filename = Path.GetTempFileName();
            try
            {
                var base64 = Convert.ToBase64String(Pdf);
                using var output = new MemoryStream();
                using var input = new MemoryStream(Pdf);
                if (format == SKEncodedImageFormat.Jpeg)
                {
                    Conversion.SaveJpeg(output, input, leaveOpen: true, options: Small, quality: quality);
                    AssertOutput(output, expected);
                    Conversion.SaveJpeg(output, Pdf, options: Small, quality: quality);
                    AssertOutput(output, expected);
                    Conversion.SaveJpeg(output, base64, options: Small, quality: quality);
                    AssertOutput(output, expected);

                    Conversion.SaveJpeg(filename, input, leaveOpen: true, options: Small, quality: quality);
                    CollectionAssert.AreEqual(expected, File.ReadAllBytes(filename));
                    Conversion.SaveJpeg(filename, Pdf, options: Small, quality: quality);
                    CollectionAssert.AreEqual(expected, File.ReadAllBytes(filename));
                    Conversion.SaveJpeg(filename, base64, options: Small, quality: quality);
                    CollectionAssert.AreEqual(expected, File.ReadAllBytes(filename));
                    if (quality == 100)
                    {
                        Conversion.SaveJpeg(output, Pdf, options: Small);
                        AssertOutput(output, expected);
                    }
                }
                else
                {
                    Conversion.SaveWebp(output, input, leaveOpen: true, options: Small, quality: quality);
                    AssertOutput(output, expected);
                    Conversion.SaveWebp(output, Pdf, options: Small, quality: quality);
                    AssertOutput(output, expected);
                    Conversion.SaveWebp(output, base64, options: Small, quality: quality);
                    AssertOutput(output, expected);

                    Conversion.SaveWebp(filename, input, leaveOpen: true, options: Small, quality: quality);
                    CollectionAssert.AreEqual(expected, File.ReadAllBytes(filename));
                    Conversion.SaveWebp(filename, Pdf, options: Small, quality: quality);
                    CollectionAssert.AreEqual(expected, File.ReadAllBytes(filename));
                    Conversion.SaveWebp(filename, base64, options: Small, quality: quality);
                    CollectionAssert.AreEqual(expected, File.ReadAllBytes(filename));
                    if (quality == 100)
                    {
                        Conversion.SaveWebp(output, Pdf, options: Small);
                        AssertOutput(output, expected);
                    }
                }
            }
            finally
            {
                File.Delete(filename);
            }
        }

        [TestMethod]
        [DataRow(-1)]
        [DataRow(101)]
        public void BadQualityLeavesExistingDestinationUntouched(int quality)
        {
            var filename = Path.GetTempFileName();
            var original = new byte[] { 1, 2, 3 };
            try
            {
                File.WriteAllBytes(filename, original);
                using var owned = new MemoryStream(Pdf);
                using var borrowed = new MemoryStream(Pdf);
                Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Conversion.SaveJpeg(filename, owned, quality: quality));
                Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Conversion.SaveWebp(filename, borrowed, leaveOpen: true, quality: quality));
                Assert.IsFalse(owned.CanRead);
                Assert.IsTrue(borrowed.CanRead);
                CollectionAssert.AreEqual(original, File.ReadAllBytes(filename));
            }
            finally
            {
                File.Delete(filename);
            }
        }

        [TestMethod]
        public void Base64OverloadsWarnAndPngExposesNoQualityParameter()
        {
            var methods = typeof(Conversion).GetMethods();
            var base64 = methods.Where(method => method.GetParameters().Any(parameter => parameter.Name == "pdfAsBase64String")).ToArray();
            Assert.AreEqual(16, base64.Length);
            Assert.IsTrue(base64.All(method => ((ObsoleteAttribute?)Attribute.GetCustomAttribute(method, typeof(ObsoleteAttribute))) is { IsError: false }));
            Assert.IsTrue(methods.Where(method => method.Name.StartsWith("SavePng", StringComparison.Ordinal))
                .All(method => method.GetParameters().All(parameter => parameter.Name != "quality")));
        }

        private static void AssertOutput(MemoryStream output, byte[] expected)
        {
            CollectionAssert.AreEqual(expected, output.ToArray());
            output.SetLength(0);
        }
    }
}
