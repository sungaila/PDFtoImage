[PDFtoImage](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-Overview) / Blazor WebAssembly · [RenderOptions](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage.RenderOptions)

# Convert a PDF in the browser

Create a standalone .NET 11 Blazor WebAssembly app. The PDF stays in the browser. The app reads one small document, renders one page at a time and offers a PNG download.

```sh
dotnet workload install wasm-tools
dotnet new blazorwasm -n PdfBrowser --use-program-main
cd PdfBrowser
```

In `PdfBrowser.csproj` replace the existing `TargetFramework` line with these two lines inside the first `PropertyGroup`. This selects the browser package assets and the system JPEG implementation used by the [repository's web converter](https://github.com/sungaila/PDFtoImage/blob/master/src/WebConverter/WebConverter.csproj).

```xml
<TargetFramework>net11.0-browser</TargetFramework>
<PDFiumUseSystemLibjpeg>true</PDFiumUseSystemLibjpeg>
```

Run `dotnet add package PDFtoImage --version 6.1.0`. Keep the explicit asynchronous `Main` in the generated `Program.cs`. It starts the browser host. The home component below owns the UI and conversion.

## Replace `Pages/Home.razor`

```razor
@page "/"
@using PDFtoImage
@using Microsoft.AspNetCore.Components.Forms

<h1>PDF to PNG</h1>
<InputFile OnChange="OpenAsync" accept="application/pdf" disabled="@busy" />
<p role="status">@status</p>
@if (count > 0)
{
    <label>Page <input type="number" min="1" max="@count" @bind="number" /></label>
    <button @onclick="RenderPage" disabled="@busy">Preview</button>
}
@if (url is not null)
{
    <p><a download="@filename" href="@url">Download @filename</a></p>
    <img alt="Selected PDF page" src="@url" style="max-width:100%" />
}

@code {
    byte[]? pdf;
    int count, number;
    bool busy;
    string status = "Choose a PDF up to 8 MiB.";
    string? url, filename;

    async Task OpenAsync(InputFileChangeEventArgs args)
    {
        busy = true;
        count = 0;
        pdf = null;
        url = null;
        try
        {
            await using var file = args.File.OpenReadStream(8 * 1024 * 1024);
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer);
            pdf = buffer.ToArray();
            count = Conversion.GetPageCount(pdf);
            number = 1;
            RenderPage();
        }
        catch (Exception ex) { status = ex.Message; }
        finally { busy = false; }
    }

    void RenderPage()
    {
        url = null;
        if (pdf is null || number < 1 || number > count)
        {
            status = $"Choose a page from 1 to {count}.";
            return;
        }
        try
        {
            using var png = new MemoryStream();
            Conversion.SavePng(png, pdf, page: number - 1,
                options: new RenderOptions(Width: 1000, WithAspectRatio: true));
            url = "data:image/png;base64," + Convert.ToBase64String(png.ToArray());
            filename = $"page-{number}.png";
            status = $"Showing page {number} of {count}.";
        }
        catch (Exception ex) { status = ex.Message; }
    }
}
```

## Test locally and publish

Run `dotnet run` and open the printed URL. Select a small, trusted PDF. Verify the first page appears, then select another page and click **Preview**. Download the PNG. The browser's Network tab should show no PDF upload.

Run `dotnet publish -c Release` and serve the published `wwwroot` through a static web server with WebAssembly support. Test a conversion again to exercise the linked native libraries. Opening `index.html` directly from the file system will not start the app.

The 8 MiB limit applies to input bytes. A small PDF can still require substantial memory. The example uses a data URL for simplicity and renders synchronously on the browser thread. Prefer a single modest preview to a gallery of full-resolution pages.
