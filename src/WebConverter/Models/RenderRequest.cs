using Microsoft.AspNetCore.Components.Forms;
using SkiaSharp;
using System;
using System.ComponentModel.DataAnnotations;
using System.Drawing;
using System.IO;

namespace PDFtoImage.WebConverter.Models
{
    public sealed class RenderRequest : IDisposable
    {
        [Required(ErrorMessage = "Select a PDF file to convert.")]
        public IBrowserFile? File { get; set; }
        public MemoryStream? Input { get; set; }
        public string? Password { get; set; }

        [Range(1, int.MaxValue, ErrorMessage = "Page must be at least 1.")]
        public int Page { get; set; } = 1;
        public int PageIndex => Page - 1;

        public SKEncodedImageFormat Format { get; set; } = SKEncodedImageFormat.Png;

        public int Quality { get; set; } = 100;
        [Range(0, 100, ErrorMessage = "JPEG quality must be between 0 and 100.")]
        public int EncodingQuality => Format == SKEncodedImageFormat.Jpeg ? Quality : 100;

        [Range(1, int.MaxValue, ErrorMessage = "Width must be at least 1 pixel.")]
        public int? Width { get; set; }

        [Range(1, int.MaxValue, ErrorMessage = "Height must be at least 1 pixel.")]
        public int? Height { get; set; }

        public int Dpi { get; set; } = 300;
        public bool UseDpi => Width == null && Height == null;
        [Range(1, int.MaxValue, ErrorMessage = "DPI must be at least 1.")]
        public int EffectiveDpi => UseDpi ? Dpi : new RenderOptions().Dpi;

        public bool WithAnnotations { get; set; } = true;
        public bool WithFormFill { get; set; } = true;
        public bool Grayscale { get; set; }
        public bool WithAspectRatio { get; set; } = true;
        public bool AntiAliasingText { get; set; } = true;
        public bool AntiAliasingImages { get; set; } = true;
        public bool AntiAliasingPaths { get; set; } = true;
        public string BackgroundColor { get; set; } = "#FFFFFF";

        [Range(0, 255, ErrorMessage = "Opacity must be between 0 and 255.")]
        public int Opacity { get; set; } = 255;

        public PdfRotation Rotation { get; set; }
        public bool UseBounds { get; set; }
        public float BoundsX { get; set; }
        public float BoundsY { get; set; }
        public float BoundsWidth { get; set; } = 1000;
        public float BoundsHeight { get; set; } = 1000;
        public bool UseTiling { get; set; } = true;
        public bool DpiRelativeToBounds { get; set; }

        public RenderOptions Options => new(
            Dpi: EffectiveDpi,
            Width: Width,
            Height: Height,
            WithAnnotations: WithAnnotations,
            WithFormFill: WithFormFill,
            WithAspectRatio: WithAspectRatio,
            Rotation: Rotation,
            AntiAliasing: (AntiAliasingText ? PdfAntiAliasing.Text : 0)
                | (AntiAliasingImages ? PdfAntiAliasing.Images : 0)
                | (AntiAliasingPaths ? PdfAntiAliasing.Paths : 0),
            BackgroundColor: SKColor.Parse(BackgroundColor).WithAlpha((byte)Opacity),
            Bounds: UseBounds ? new RectangleF(BoundsX, BoundsY, BoundsWidth, BoundsHeight) : null,
            UseTiling: UseTiling,
            DpiRelativeToBounds: UseBounds && DpiRelativeToBounds,
            Grayscale: Grayscale);

        public string Extension => Format.ToString().ToLowerInvariant();
        public string MimeType => $"image/{Extension}";

        public void Dispose() => Input?.Dispose();
    }
}
