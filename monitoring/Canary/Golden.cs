using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkiaSharp;

namespace PDFtoImage.Tests;

public abstract partial class TestBase
{
    // One instance per test. Continue a multi-page comparison after an encoding-only difference.
    private static readonly AsyncLocal<TestBase?> Current = new();
    private bool encodingChanged;

    internal static void CheckPixels(Stream expected, Stream actual)
    {
        expected.Position = actual.Position = 0;
        using var left = Decode(expected);
        using var right = Decode(actual);
        TestUtils.AssertBitmapsEqual(left, right);
        Current.Value!.encodingChanged = true;
    }

    private static SKBitmap Decode(Stream stream)
    {
        using var codec = SKCodec.Create(stream);
        Assert.IsNotNull(codec);
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var bitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, bitmap.GetPixels());
        if (result != SKCodecResult.Success)
        {
            bitmap.Dispose();
            Assert.Fail($"Image decoding failed ({result}).");
        }
        return bitmap;
    }

    [TestCleanup]
    public void FinishComparison()
    {
        if (encodingChanged && TestContext!.CurrentTestOutcome == UnitTestOutcome.Passed)
            Assert.Fail("CANARY_ENCODING_ONLY: Golden bytes changed, pixels identical.");
    }
}
