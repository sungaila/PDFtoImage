using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkiaSharp;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PDFtoImage.Tests;

[TestClass]
public sealed class Smoke
{
    [TestMethod, TestCategory("Smoke")]
    public void FillBitmap()
    {
        using var bitmap = new SKBitmap(8, 8);
        bitmap.Erase(SKColors.Coral);
        Assert.AreEqual(SKColors.Coral, bitmap.GetPixel(4, 4));
        using var pdf = File.OpenRead("../Assets/SocialPreview.pdf");
        Assert.AreEqual(1, Conversion.GetPageCount(pdf));

        using var process = Process.GetCurrentProcess();
        var modules = process.Modules.Cast<ProcessModule>().ToArray();
        var report = new List<string> { RuntimeInformation.FrameworkDescription, RuntimeInformation.ProcessArchitecture.ToString() };
        foreach (var name in new[] { "pdfium.dll", "libSkiaSharp.dll" })
        {
            var module = modules.Single(m => string.Equals(m.ModuleName, name, StringComparison.OrdinalIgnoreCase));
            report.Add(module.FileName);
        }
        File.WriteAllLines("loaded.txt", report);
    }
}
