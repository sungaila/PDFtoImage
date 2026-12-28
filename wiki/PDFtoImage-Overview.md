[Home](https://github.com/sungaila/PDFtoImage/wiki/Home) / PDFtoImage · [API reference](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-API) · [Parallel](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Overview)

# PDFtoImage

Use [PDFtoImage](https://www.nuget.org/packages/PDFtoImage/) when the person using your app is looking at one document at a time. PDFium calls are serialized within a process. Running several tasks can keep a UI responsive, but those tasks still take turns in PDFium.

| Guide | What you will build | Key technique |
| --- | --- | --- |
| [Console and Native AOT](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-Example-Console) | A first-page exporter | Write directly to a PNG file |
| [Windows Forms](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-Example-WinForms) | A desktop viewer with an export button | Use the designer and replace old preview images |
| [.NET MAUI](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-Example-MAUI) | A touch-friendly reader | Pick a file and supply fresh image streams |
| [Unity](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-Example-Unity) | An in-game manual | Read a packaged PDF and reuse a texture |
| [Blazor WebAssembly](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-Example-Blazor) | A browser-only converter | Preview and download without uploading |

## Choose the output

- To write a file or stream, use `SavePng`, `SaveJpeg` or `SaveWebp`.
- For pixel access use `ToImage`. For a sequence, use `ToImages` or, on modern .NET, `ToImagesAsync`. Dispose each returned `SKBitmap` before moving to the next page when possible.
- For a preview, set a target width and preserve the aspect ratio. At fixed page dimensions, doubling the DPI uses about four times as many pixels.

See [Conversion](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage.Conversion) and [RenderOptions](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage.RenderOptions). These pages are generated from the .NET 11 build of `master`. The .NET Standard build, including the Unity package, omits `ToImagesAsync`.

The examples use small trusted PDFs. For untrusted uploads, plan for resource limits and isolation as described in the [public service guide](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Example-Public-Service).
