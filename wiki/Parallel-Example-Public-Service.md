[Parallel](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Overview) / Public conversion service · [Minimal API](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Example-Minimal-API)

# Bound the cost of a public PDF endpoint

This .NET 11 Minimal API accepts **one PDF and one page per request**. Clients send raw `application/pdf` bytes and a bearer key. They can choose a zero-based page and one of three formats. The server controls resolution and resource budgets. No user-supplied filename or URL reaches the filesystem.

Start with a single instance behind a TLS reverse proxy, two CPU cores and a 1 GiB memory budget. The numbers below are starting points for load testing. Worker processes isolate crashes but inherit the service identity. Read the deployment checklist before exposing the service.

## Create the application

```sh
dotnet new web -n PdfPublic
cd PdfPublic
dotnet add package PDFtoImage.Parallel --version 2.0.0
```

Keep the template's top-level entry point. ASP.NET Core generates `Main`. Middleware runs before the endpoint reads a byte of the request body.

## Replace `Program.cs`

```csharp
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.RateLimiting;
using PDFtoImage;
using PDFtoImage.Parallel;

const long maxInput = 8 * 1024 * 1024;
var builder = WebApplication.CreateBuilder(args);
var key = builder.Configuration["PDF_API_KEY"];
if (string.IsNullOrWhiteSpace(key) || key.Length < 32)
    throw new InvalidOperationException("Set PDF_API_KEY to a long random secret.");
var expected = Encoding.UTF8.GetBytes("Bearer " + key);
Environment.SetEnvironmentVariable("PDF_API_KEY", null); // Do not pass it on to worker processes.
var temp = builder.Configuration["PDF_TEMP"];
if (string.IsNullOrWhiteSpace(temp) || !Path.IsPathFullyQualified(temp) || !Directory.Exists(temp))
    throw new InvalidOperationException("Set PDF_TEMP to a private, existing absolute directory.");

builder.WebHost.ConfigureKestrel(server =>
{
    server.Limits.MaxRequestBodySize = maxInput;
    server.Limits.MaxConcurrentConnections = 64;
    server.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddRequestTimeouts(o => o.DefaultPolicy = new RequestTimeoutPolicy
{
    Timeout = TimeSpan.FromSeconds(30),
    TimeoutStatusCode = StatusCodes.Status504GatewayTimeout
});
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(_ =>
        RateLimitPartition.GetConcurrencyLimiter("instance", _ => new ConcurrencyLimiterOptions
        {
            PermitLimit = 4, QueueLimit = 0
        }));
    o.AddFixedWindowLimiter("uploads", window =>
    {
        window.PermitLimit = 30;
        window.Window = TimeSpan.FromMinutes(1);
        window.QueueLimit = 0;
    });
});
builder.Services.AddSingleton<IParallelPdfProcessor>(_ =>
    new ParallelPdfProcessor(new ProcessorOptions
    {
        WorkerCount = 2,
        SlotCount = 2,
        MaxParallelismPerDocument = 1,
        TransferMode = ProcessorTransferMode.MemoryMappedFile,
        TempDirectory = temp,
        ReuseFileStream = false,
        MaxPdfBytes = maxInput,
        MaxPageCount = 100,
        MaxRenderPixels = 4_000_000,
        MaxBitmapBytes = 16_000_000,
        WorkerStartupTimeout = TimeSpan.FromSeconds(8),
        QueueTimeout = TimeSpan.FromSeconds(2),
        RenderTimeout = TimeSpan.FromSeconds(10),
        MaxWorkerLifetime = TimeSpan.FromMinutes(20),
        MaxJobsPerWorker = 200
    }));

var app = builder.Build();
app.UseExceptionHandler(error => error.Run(ctx =>
    Results.Problem(statusCode: 500).ExecuteAsync(ctx)));
app.UseRouting();
app.UseRequestTimeouts();
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    if (!CryptographicOperations.FixedTimeEquals(expected,
        Encoding.UTF8.GetBytes(ctx.Request.Headers.Authorization.ToString())))
    {
        ctx.Response.Headers.WWWAuthenticate = "Bearer";
        ctx.Response.StatusCode = 401;
        return;
    }
    await next(ctx);
});
app.UseRateLimiter();

app.MapPost("/render", async Task<IResult> (HttpRequest request, IParallelPdfProcessor pool,
    int? page, string? format, CancellationToken token) =>
{
    if (!string.Equals(request.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase))
        return Results.StatusCode(415);
    if (request.ContentLength > maxInput) return Results.StatusCode(413);
    if (page is < 0 or >= 100) return Results.BadRequest();

    var choice = (format ?? "png").ToLowerInvariant();
    if (choice is not ("png" or "jpeg" or "webp")) return Results.BadRequest();
    var codec = choice switch
    {
        "jpeg" => ImageEncodingFormat.Jpeg,
        "webp" => ImageEncodingFormat.Webp,
        _ => ImageEncodingFormat.Png
    };
    var encoding = choice == "png" ? null : new ImageEncodingOptions { Quality = 85 };
    var render = new RenderOptions(Dpi: 144, WithAnnotations: false, WithFormFill: false);
    using var output = new MemoryStream();
    try
    {
        await pool.EncodeAsync(request.Body, output, codec, page: page ?? 0,
            leaveOpen: true, options: render, encodingOptions: encoding,
            cancellationToken: token);
        if (output.Length > 16 * 1024 * 1024) return Results.StatusCode(413);
        return Results.File(output.ToArray(), "image/" + choice);
    }
    catch (BadHttpRequestException ex) { return Results.StatusCode(ex.StatusCode); }
    catch (ParallelConversionException ex)
    {
        app.Logger.LogWarning("Conversion failed: {Error} ({Phase})", ex.Error, ex.TimeoutPhase);
        return Results.Problem(statusCode: ex.Error switch
        {
            ParallelConversionError.ResourceLimitExceeded => 413,
            ParallelConversionError.PageNotFound => 400,
            ParallelConversionError.InvalidDocument or ParallelConversionError.PasswordRequired
                or ParallelConversionError.InvalidPassword
                or ParallelConversionError.UnsupportedDocumentSecurity => 422,
            ParallelConversionError.Timeout when ex.TimeoutPhase == ParallelTimeoutPhase.Render => 504,
            ParallelConversionError.Timeout or ParallelConversionError.WorkerStartupFailed => 503,
            ParallelConversionError.WorkerCrashed or ParallelConversionError.CommunicationFailed => 502,
            _ => 500
        });
    }
}).RequireRateLimiting("uploads");

app.Run();
```

## Exercise the endpoint

For a local test in PowerShell 7, create a private directory under your user profile and generate an ephemeral key. Keep the key out of source control and logs. Run these commands in the project directory.

```powershell
$env:PDF_TEMP = (New-Item -ItemType Directory -Path (Join-Path $HOME ([guid]::NewGuid()))).FullName
$env:PDF_API_KEY = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
dotnet build
```

From that same shell start the app as a job so it inherits both variables. Use a small `document.pdf` and wait until the host is listening.

```powershell
$server = Start-Job -WorkingDirectory $PWD -ScriptBlock {
    dotnet run --no-build --no-launch-profile --urls http://127.0.0.1:5081
}
Receive-Job $server -Keep
$headers = @{ Authorization = "Bearer $env:PDF_API_KEY" }
$url = "http://127.0.0.1:5081/render?page=0&format=jpeg"
Invoke-WebRequest -Method Post -Uri $url -Headers $headers -ContentType application/pdf -InFile document.pdf -OutFile first.jpg
```

Check the JPEG. Omit the header to test 401, change the content type to test 415, request page 100 to test 400 and send an oversized PDF to test 413. With a valid key, exceed the per-minute budget to test 429. Use `Stop-Job $server` and `Remove-Job $server` after testing.

## Size the limits

| Layer | Budget and rationale |
| --- | --- |
| Admission | The shared key represents one client. Four active requests cover upload, processing and delivery. A fifth is rejected immediately. The 30 requests per minute policy limits sustained work per instance. The processor's queue timeout alone cannot bound incoming uploads. |
| Pool | Two workers and two slots allow two operations at once. The per-document limit matters for multi-page enumerations if added later. One call here requests exactly one page. |
| Storage | File-backed transfer uses the private directory for input and encoded results. File reuse is disabled as a precaution for future file inputs. It has no effect on a normal HTTP request stream. |
| Raster | At 144 DPI an A4 page uses roughly 2 million pixels. The two raster limits bound each final bitmap to 4 million pixels and 16 MB. A document can have up to 100 pages. The server rejects oversized pages before allocating the final raster. |
| Time | Startup, slot acquisition and each worker operation have separate deadlines. The request timeout covers the full endpoint and propagates through the bound token. Cancellation is cooperative. A disconnected client may never receive a response. |
| Recycling | Retire a worker after 20 minutes or 200 operations, whichever comes first. Recycling does not cap memory during an operation. |

The endpoint buffers the encoded result before sending headers so conversion errors can return a status. The 16 MiB response limit applies after encoding. Budget for the encoded buffer, its copy, native allocations and slow downloads in addition to the raster. PNG is lossless and has no quality option. JPEG and WebP use quality 85. Test limits on representative machines.

## Before accepting public traffic

- Terminate HTTPS at a trusted proxy. Restrict direct access to Kestrel. Set body, connection, response-size and timeout limits at the edge too. Apply abuse controls before authentication. In a multi-user deployment use an identity provider, per-client quotas and shared limits across replicas. Never ship this shared secret in a browser client.
- Run the host and workers in a restricted container or OS sandbox with CPU, memory, process and disk quotas. Permit child processes and local pipes. Keep the filesystem read-only except for private, quota-limited storage. Keep secrets out of the worker environment where possible. Update native dependencies and isolate the service from sensitive networks.
- Treat the MIME type as a hint. Reject malformed, encrypted or oversized documents. Disable proxy caching and body logging. Restrict access to diagnostics. Clean up abandoned temporary files after crashes without touching active requests.
- Track end-to-end latency, rejections, worker exits, memory and disk usage. Subscribe to the `PDFtoImage.Parallel` meter and activity source in OpenTelemetry. Load-test slow clients, burst traffic, cancellation and graceful shutdown before choosing production limits.

See [ProcessorOptions](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage.Parallel.ProcessorOptions), [ASP.NET Core rate limiting](https://learn.microsoft.com/aspnet/core/performance/rate-limit) and [OWASP file upload guidance](https://cheatsheetseries.owasp.org/cheatsheets/File_Upload_Cheat_Sheet.html).
