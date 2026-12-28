[Parallel](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Overview) / Minimal API · [EncodeAsync](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage.Parallel.IParallelPdfProcessor)

# Return the first page over HTTP

This local example takes a trusted PDF as the raw request body and returns a PNG. Use .NET 11. The empty ASP.NET Core template uses top-level statements. The compiler supplies the entry point, so there is no explicit `Main` or controller.

```sh
dotnet new web -n PdfApi
cd PdfApi
dotnet add package PDFtoImage.Parallel --version 2.0.0
```

## Replace `Program.cs`

```csharp
using PDFtoImage.Parallel;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<IParallelPdfProcessor>(_ => new ParallelPdfProcessor());
var app = builder.Build();

app.MapPost("/render", async (HttpContext http, IParallelPdfProcessor processor, CancellationToken token) =>
{
    http.Response.ContentType = "image/png";
    try
    {
        await processor.EncodeAsync(http.Request.Body, http.Response.Body,
            ImageEncodingFormat.Png, leaveOpen: true, cancellationToken: token);
    }
    catch (ParallelConversionException ex) when (ex.Error == ParallelConversionError.InvalidDocument)
    {
        http.Response.ContentType = null;
        http.Response.StatusCode = StatusCodes.Status400BadRequest;
    }
});

app.Run();
```

The host owns the singleton and both HTTP streams. ASP.NET Core binds `token` to the request abort signal. The processor uses the first page and default rendering settings.

## Try it locally

```sh
dotnet run --no-launch-profile --urls http://127.0.0.1:5080
```

In another terminal, put `document.pdf` in the working directory and run the following command. In Windows PowerShell use `curl.exe`.

```sh
curl -f -H "Content-Type: application/pdf" --data-binary @document.pdf http://127.0.0.1:5080/render -o first.png
```

Open `first.png` and compare it with page one. Stop the server with Ctrl+C. This endpoint handles only invalid documents explicitly. Before exposing a service to other users, add [request limits, deadlines, isolation and error handling](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Example-Public-Service).
