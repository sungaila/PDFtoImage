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

        var report = new List<string> { RuntimeInformation.FrameworkDescription, RuntimeInformation.ProcessArchitecture.ToString() };
        report.AddRange(LoadedModulePaths());
        File.WriteAllLines("loaded.txt", report);
    }

    private static IEnumerable<string> LoadedModulePaths()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            // Process.Modules does not provide the loaded dylibs on macOS.
            var count = DyldImageCount();
            for (uint index = 0; index < count; index++)
            {
                var name = Marshal.PtrToStringAnsi(DyldGetImageName(index));
                if (!string.IsNullOrEmpty(name))
                    yield return name!;
            }
            yield break;
        }

        using var process = Process.GetCurrentProcess();
        foreach (ProcessModule module in process.Modules)
            yield return module.FileName;
    }

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "_dyld_image_count", ExactSpelling = true)]
    private static extern uint DyldImageCount();

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "_dyld_get_image_name", ExactSpelling = true)]
    private static extern IntPtr DyldGetImageName(uint index);
}
