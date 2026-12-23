using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PDFtoImage.WebConverter.Models
{
    // Use the effective render options for both the field examples and the complete call.
    internal sealed class CodeSample(RenderRequest request)
    {
        public const string File = "using var pdf = System.IO.File.OpenRead(\"input.pdf\");";
        public const string Password = "password: \"YOUR_PDF_PASSWORD\"";
        public string Page => $"page: {request.PageIndex}";
        public string Method => $"PDFtoImage.Conversion.Save{request.Format}";
        public string Quality => $"// Web Converter quality: {request.Quality}. PDFtoImage.Conversion.SaveJpeg uses 100.\n" +
            "// For custom JPEG quality, use PDFtoImage.Conversion.ToImage and SkiaSharp.SKBitmap.Encode.";

        public string Option(string name)
        {
            var options = request.Options;
            var value = name switch
            {
                nameof(options.Dpi) => options.Dpi.ToString(),
                nameof(options.Width) => options.Width?.ToString() ?? "null",
                nameof(options.Height) => options.Height?.ToString() ?? "null",
                nameof(options.Rotation) => $"PDFtoImage.PdfRotation.{options.Rotation}",
                nameof(options.WithAspectRatio) => Boolean(options.WithAspectRatio),
                nameof(options.WithAnnotations) => Boolean(options.WithAnnotations),
                nameof(options.WithFormFill) => Boolean(options.WithFormFill),
                nameof(options.UseTiling) => Boolean(options.UseTiling),
                nameof(options.Grayscale) => Boolean(options.Grayscale),
                nameof(options.DpiRelativeToBounds) => Boolean(options.DpiRelativeToBounds),
                nameof(options.AntiAliasing) => string.Join(" | ", options.AntiAliasing.ToString()
                    .Split(", ").Select(flag => $"PDFtoImage.PdfAntiAliasing.{flag}")),
                nameof(options.BackgroundColor) => $"new SkiaSharp.SKColor(0x{(uint)options.BackgroundColor!.Value:X8})",
                nameof(options.Bounds) => options.Bounds is { } bounds
                    ? FormattableString.Invariant($"new System.Drawing.RectangleF({bounds.X:R}f, {bounds.Y:R}f, {bounds.Width:R}f, {bounds.Height:R}f)")
                    : "null",
                _ => throw new ArgumentOutOfRangeException(nameof(name))
            };
            return $"{name}: {value}";
        }

        private static string Boolean(bool value) => value ? "true" : "false";

        public string Full()
        {
            var options = request.Options;
            var defaults = new RenderOptions();
            var arguments = new List<string>();

            void AddIfChanged(string name, bool changed)
            {
                if (changed)
                    arguments.Add(Option(name));
            }

            AddIfChanged(nameof(options.Dpi), options.Dpi != defaults.Dpi);
            AddIfChanged(nameof(options.Width), options.Width != defaults.Width);
            AddIfChanged(nameof(options.Height), options.Height != defaults.Height);
            if (options.Width.HasValue != options.Height.HasValue)
                AddIfChanged(nameof(options.WithAspectRatio), options.WithAspectRatio != defaults.WithAspectRatio);

            AddIfChanged(nameof(options.Rotation), options.Rotation != defaults.Rotation);
            AddIfChanged(nameof(options.WithAnnotations), options.WithAnnotations != defaults.WithAnnotations);
            AddIfChanged(nameof(options.WithFormFill), options.WithFormFill != defaults.WithFormFill);
            AddIfChanged(nameof(options.UseTiling), options.UseTiling != defaults.UseTiling);
            AddIfChanged(nameof(options.Grayscale), options.Grayscale != defaults.Grayscale);
            AddIfChanged(nameof(options.AntiAliasing), options.AntiAliasing != defaults.AntiAliasing);
            AddIfChanged(nameof(options.BackgroundColor), options.BackgroundColor != SKColors.White);
            AddIfChanged(nameof(options.Bounds), options.Bounds != defaults.Bounds);
            AddIfChanged(nameof(options.DpiRelativeToBounds), options.DpiRelativeToBounds != defaults.DpiRelativeToBounds);

            var lines = new List<string> { File, "" };
            if (request.Format == SKEncodedImageFormat.Jpeg)
                lines.Add(Quality);

            var call = $"{Method}(\"output.{request.Extension}\", pdf";
            if (request.PageIndex != 0)
                call += $", {Page}";
            if (!string.IsNullOrEmpty(request.Password))
                call += $",\n    {Password}";
            if (arguments.Count > 0)
                call += ",\n    options: new PDFtoImage.RenderOptions(\n        " + string.Join(",\n        ", arguments) + ")";

            lines.Add(call + ");");
            return string.Join("\n", lines);
        }
    }
}
