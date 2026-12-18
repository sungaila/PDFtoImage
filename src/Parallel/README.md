# ![PDFtoImage.Parallel Logo](https://raw.githubusercontent.com/sungaila/PDFtoImage/master/etc/Icon_Parallel_64.png) PDFtoImage.Parallel
[![NuGet version](https://img.shields.io/nuget/v/PDFtoImage.Parallel.svg?style=flat-square&logo=nuget&logoColor=white)](https://www.nuget.org/packages/PDFtoImage.Parallel/)
[![NuGet downloads](https://img.shields.io/nuget/dt/PDFtoImage.Parallel.svg?style=flat-square&logo=nuget&logoColor=white)](https://www.nuget.org/packages/PDFtoImage.Parallel/)
[![GitHub license](https://img.shields.io/github/license/sungaila/PDFtoImage?style=flat-square)](https://github.com/sungaila/PDFtoImage/blob/master/LICENSE)

True parallel PDF rendering for [PDFtoImage](https://www.nuget.org/packages/PDFtoImage/) by distributing PDFium work across isolated worker processes.

## What this library provides
PDFium is not thread-safe, so parallel rendering requires multiple processes. PDFtoImage.Parallel provides a simple stream-to-[`SKBitmap`](https://learn.microsoft.com/en-us/dotnet/api/skiasharp.skbitmap?view=skiasharp) API and hides the process orchestration behind it.

It handles:

* Starting, monitoring, and reusing worker processes
* Sending requests and results through local IPC pipes
* Loading PDFs in workers and reusing documents across page jobs
* Scheduling page jobs and returning images in the requested order
* Detecting worker crashes and creating replacements for later requests
* Cancelling work and cleaning up workers, documents, and temporary files

## Requirements
* .NET 11 or later
* Windows 10 or later / Windows Server 2016 or later / Linux (glibc or musl) / macOS 14 or later
* Ability to launch child processes and use local pipes

## Getting started
Create one `ParallelPdfProcessor` and reuse it for multiple conversions. To save the first page of a PDF as a PNG, use `EncodeAsync`:

```csharp
await using var converter = new PDFtoImage.Parallel.ParallelPdfProcessor();
using var output = File.Create("page-1.png");

await converter.EncodeAsync(File.OpenRead("document.pdf"), output, PDFtoImage.Parallel.ImageEncodingFormat.Png);
```

To work with a page as a [`SKBitmap`](https://learn.microsoft.com/en-us/dotnet/api/skiasharp.skbitmap?view=skiasharp), use `ToImageAsync`:

```csharp
await using var converter = new PDFtoImage.Parallel.ParallelPdfProcessor();

using var image = await converter.ToImageAsync(
    File.OpenRead("document.pdf"),
    page: 0);
```

The same pool can serve concurrent requests for different PDFs:

```csharp
await using var converter = new PDFtoImage.Parallel.ParallelPdfProcessor();

var first = converter.ToImageAsync(File.OpenRead("a.pdf"), 0);
var second = converter.ToImageAsync(File.OpenRead("b.pdf"), 0);

using var imageA = await first;
using var imageB = await second;
```

To render multiple pages while receiving them in the requested order:

```csharp
await using var converter = new PDFtoImage.Parallel.ParallelPdfProcessor();

await foreach (var image in converter.ToImagesAsync(File.OpenRead("document.pdf")))
{
    using (image)
    {
        // process the page
    }
}
```

Dispose returned `SKBitmap` instances after use. To save one, use [`SKBitmap.Encode`](https://learn.microsoft.com/en-us/dotnet/api/skiasharp.skbitmap.encode?view=skiasharp).

## ASP.NET Core dependency injection
Register one processor as a singleton so requests share its worker pool. The public `IParallelPdfProcessor` interface can be used for injection:

```csharp
builder.Services.AddSingleton<PDFtoImage.Parallel.IParallelPdfProcessor>(_ =>
    new PDFtoImage.Parallel.ParallelPdfProcessor(new PDFtoImage.Parallel.ProcessorOptions
    {
        WorkerCount = 8
    }));
```

## Processor options

Pass a `ProcessorOptions` instance to the processor constructor. The settings apply to that processor and are read once when it is created.

| Option | Default | Description |
| --- | --- | --- |
| `WorkerCount` | `null` | Maximum number of worker processes in the pool. `null` uses `Environment.ProcessorCount`. An explicit value must be positive. |
| `SlotCount` | `null` | Optional cap on simultaneous worker operations, including document loading and page rendering. An explicit value must be positive. `null` leaves `WorkerCount` as the limit. |
| `TransferMode` | `ProcessorTransferMode.Ipc` | Transfers PDFs, raw pixels and encoded images through local pipes. Use `ProcessorTransferMode.MemoryMappedFile` for file-backed transfers. |
| `ReuseFileStream` | `true` | In `MemoryMappedFile` mode, reuse an eligible `FileStream` by reopening its path at offset zero. If the file cannot be reopened for reading, copy the input to a temporary PDF. |
| `TempDirectory` | `null` | Directory for temporary PDFs, raw bitmaps and encoded images in `MemoryMappedFile` mode. `null` uses `Path.GetTempPath()`. A configured path is resolved to an absolute path and created when the processor is constructed. |
| `MaxPdfBytes` | `null` | Maximum PDF input size in bytes across both transfer modes, including reused files. |
| `MaxPageCount` | `null` | Maximum number of pages in the input PDF, including pages outside the selection. |
| `MaxRenderPixels` | `null` | Maximum final width × height in pixels per page. |
| `MaxBitmapBytes` | `null` | Maximum stride × height in bytes of the final raw raster, including pages rendered for encoding. |
| `MaxParallelismPerDocument` | `null` | Maximum outstanding page jobs per enumeration, including queued jobs and buffered results. |
| `WorkerStartupTimeout` | 30 seconds | Deadline for connecting a newly started worker and completing its handshake. `null` disables it. |
| `QueueTimeout` | `null` | Optional deadline for acquiring a worker slot after input preparation. |
| `RenderTimeout` | `null` | Optional deadline per worker operation after startup, including loading, metadata, rendering or encoding and the response. Applies separately to document unloading. |
| `MaxWorkerLifetime` | `null` | Optional worker age limit measured from the handshake. A busy worker retires after its current job. |
| `MaxJobsPerWorker` | `null` | Optional positive job count per worker. The worker retires after completing its last allowed job. |

Set positive values for limits and durations. Start, queue, and render timeouts support intervals of up to about 49 days. Pass `PDFtoImage.RenderOptions` to an individual conversion to set its rasterization options.

## Processing API

These methods are available on both `IParallelPdfProcessor` and `ParallelPdfProcessor`.

| Method | Result |
| --- | --- |
| `ToImageAsync(pdfStream, page)` | One `SKBitmap`. The first page is the default. |
| `ToImagesAsync(pdfStream, pages)` | An async sequence for a `Range` or an `IEnumerable<int>`, in the requested order. Omit `pages` or pass `null` to render all pages in document order. |
| `EncodeAsync(pdfStream, destination, format, page)` | Writes one page as PNG, JPEG, or WebP to a writable stream. The destination stays open. |
| `GetPageCountAsync(pdfStream)` | The number of pages, without rendering. |
| `GetPageSizeAsync(pdfStream, page)` | The selected page's width and height in PDF points. The first page is the default. |
| `GetPageSizesAsync(pdfStream)` | A read-only list of all page sizes in document order, in PDF points. |

Page indices start at zero. Single-page methods accept an `Index`, so `^1` selects the last page. One inch equals 72 PDF points. Rendering methods accept `options` for `RenderOptions`. `EncodeAsync` also accepts `encodingOptions` for format-specific settings.

All processing methods accept `leaveOpen`, `password`, and `cancellationToken`. Use the optional `priority` parameter to set scheduling priority, for example `GetPageCountAsync(pdfStream, priority: RequestPriority.High)`. The default is `RequestPriority.Default` (0). The named priorities are suggestions. Cast any integer to `RequestPriority` to set a custom value, for example `priority: (RequestPriority)31`.

## Telemetry

The .NET meter and activity source are both named `PDFtoImage.Parallel`. When configuring OpenTelemetry, register that name with `AddMeter` for metrics and `AddSource` for traces. The processor can use the host's `IMeterFactory` when supplied.

| Metric (prefix `pdftoimage.parallel.`) | Instrument | Measures |
| --- | --- | --- |
| `workers.idle`, `workers.busy` | Observable gauge | Workers available or occupied. |
| `jobs.queued` | Observable gauge | Worker jobs waiting for a slot. |
| `workers.starts` | Counter | Worker start attempts, tagged by outcome. |
| `workers.stops` | Counter | Worker stops, tagged by reason, such as `crashed` or `recycled`. |
| `jobs.completed` | Counter | Completed worker jobs, including failures, timeouts, and cancellations. |
| `queue.duration` | Histogram | Seconds spent waiting in the worker queue. |
| `startup.duration` | Histogram | Seconds spent starting a worker and completing its handshake. |
| `operation.duration` | Histogram | Seconds spent on the worker operation after startup. |
| `output.pixels`, `output.bytes` | Counter | Pixels and bytes produced by successful render or encode jobs. Bytes represent the raw bitmap or encoded output. |

Activities use the names `pdftoimage.parallel.render`, `pdftoimage.parallel.encode`, `pdftoimage.parallel.page_count`, `pdftoimage.parallel.page_size`, and `pdftoimage.parallel.page_sizes`. Tags use the `pdftoimage.` prefix and identify the operation (on job metrics), transfer mode, outcome, and error category where applicable. These measurements describe worker jobs. Measure full request latency, memory use, and rejected uploads in the host.

## Limitations and integration notes

### Own the input stream and each returned bitmap

With the default `leaveOpen: false`, the processor takes ownership of the input and closes it after preparing the PDF for the workers. Use `leaveOpen: true` for a stream managed by another component, such as `HttpRequest.Body`. The caller then closes it. Keep the stream available until the operation has read it.

`ToImagesAsync` starts reading on enumeration. Keep the input open until enumeration begins, and dispose it yourself if you open it and decide never to enumerate. Open a separate stream per concurrent request. A seekable `FileStream` represents the whole PDF from offset zero in both transfer modes. Other input streams are read from their current position. In file-backed mode, a reused source file must also remain accessible by path and unchanged through the end of rendering.

Each returned `SKBitmap` belongs to the caller. Dispose it after using or encoding it. With `ToImagesAsync`, prefer processing and disposing one image at a time. If you retain several images, account for all their pixel buffers in the host.

Use `await foreach` so the enumerator is disposed when the loop completes, throws, or exits with `break`. If you create the enumerator manually, dispose it with `await using` or call `DisposeAsync` in a `finally` block. Disposing an enumeration cancels its pending jobs and releases its unreturned results. Bitmaps that have already been yielded remain the caller's responsibility.

### Know what the pool limits

Reuse a processor across conversions. In a web service, a singleton gives requests in that process a common pool. In a desktop app or a background service, give the processor a lifetime that covers the work it serves. Each additional processor and each service replica has its own pool and resource usage.

Workers start on demand, so a first conversion can take longer. An application can optionally call `WarmupAsync` to start workers up to the effective pool capacity. Warmup replaces workers that have already exited. Each slot counts once per call, so a short worker lifetime can expire while other workers are still starting.

A configured `MaxWorkerLifetime` retires idle workers when they expire, or busy workers after their current job. The pool starts replacements on demand. A worker runs PDFium operations one at a time. With several workers, pages from different requests or from the same request can render in parallel. `WorkerCount = 1` provides process isolation with serialized rendering. A worker can reuse a loaded document for page jobs within one request. Other workers can load their own copies, and separate conversion calls are independent even when they refer to the same file.

`MaxJobsPerWorker` counts each worker operation for rendering, encoding, or metadata, including failed attempts. A multi-page conversion can use several jobs. Startup, warmup, and document cleanup do not count. If both lifetime limits are configured, whichever is reached first triggers retirement. The host can monitor worker memory and choose limits appropriate to the workload.

For either limit, the pool closes the command pipe and waits for process exit asynchronously. The completed job can return while the worker is exiting. The pool keeps that slot reserved until the operating system confirms the exit, so capacity can temporarily drop while workers retire. A worker that is still running after five seconds is forcibly stopped. Host shutdown skips the grace period. `RenderTimeout` covers the worker operation, and `DisposeAsync` still waits for outstanding retirements.

The maximum number of simultaneous worker operations is the smaller of the resolved `WorkerCount` and `SlotCount`, or just the resolved worker count when `SlotCount` is `null`. That limit applies across all requests sharing the processor. Document unloading runs independently of the render queue. A worker unloading a PDF still counts toward `WorkerCount`. Each page enumeration schedules ahead by up to twice that effective limit, bounded by the number of requested pages and by `MaxParallelismPerDocument` if set. Results are yielded in the requested order. A slow page can keep later finished bitmaps waiting.

Higher integer request priorities are dispatched first when a worker slot becomes free. Equal priorities are served in arrival order. `RequestPriority` supplies example values and requests without an explicit priority use `0`. Running jobs keep their slots. Under sustained higher-priority load, lower-priority jobs may wait indefinitely.

Equal-priority ordering applies to individual worker jobs. One document can enqueue several page jobs ahead of another document. Use `MaxParallelismPerDocument` to limit how far each enumeration can schedule ahead. The application is responsible for fairness policies such as per-tenant concurrency limits or interleaving work from different documents.

Choose the worker and slot counts using the CPU and memory available to the service. Input buffering or temporary-file copying happens before admission to the pool, so apply an application-level concurrency limit before reading inputs when you need to bound the number of PDFs being staged or served. Budget separately for the bitmaps the application keeps after receiving them.

### Choose the transfer path for the workload

| Stage | `ProcessorTransferMode.Ipc` | `ProcessorTransferMode.MemoryMappedFile` |
| --- | --- | --- |
| PDF input | The host buffers the PDF in memory and sends the bytes through a local pipe. Workers may each keep a copy while using the document. | Workers open the same PDF file. With eligible input and `ReuseFileStream = true`, they reopen the original file. Otherwise the host stages the input once in a temporary PDF. |
| Bitmap output | The worker sends raw pixels through the pipe. The host validates the bitmap metadata before reading pixels into the returned `SKBitmap`. | The worker renders into a file-backed mapping. It sends bitmap metadata through the pipe. The host copies the pixels once from the mapping into the returned `SKBitmap` and removes the temporary bitmap file before returning it. |
| Resource to budget | In-memory input, pipe payloads, and native pixel buffers. Each binary message has a 1 GiB limit that includes its protocol metadata. | Input staging, temporary storage, and native pixel buffers. The PDF and raw bitmap file contents are outside the pipe message limit. The bitmap still needs to fit the renderer's dimensions and byte-count limits. |

IPC is a simple choice for modest PDFs and output sizes. File-backed transfer is useful when large inputs or raw bitmaps make pipe copies expensive. It can avoid the input copy when the application already has a stable, readable `FileStream`. An arbitrary upload stream can be used in either mode, but in file-backed mode it is staged in a temporary file if it cannot be reused.

File-backed transfer still needs writable temporary storage for results, even when the PDF is reused. Its returned bitmap is backed by host memory. Choose the transfer mode when constructing the processor and measure both modes with representative PDFs, output sizes, and concurrency.

For a caller that needs PNG, JPEG, or WebP output, `EncodeAsync` renders and encodes in the worker. IPC sends a compressed response. In file-backed mode, the worker writes the compressed result to a private temporary file and sends the size through the pipe. Both paths use a raw bitmap and a compressed buffer in the worker. The host writes the completed result to the destination after releasing the worker slot. That destination can be a non-seekable response stream and stays open. It must be separate from the PDF input. A write failure or cancellation can leave partial output, so delay publishing a result if the application requires all-or-nothing delivery.

For JPEG and WebP, quality can be set from 0 to 100. The default is 100. WebP at 100 is lossless. PNG uses lossless compression and requires the quality option to be unset. A slow destination can keep compressed output in host memory or temporary storage beyond the worker lease. Size the application concurrency limit for the full request, including delivery.

### Size rendered images before allocating them

The default `RenderOptions` uses 300 DPI. When dimensions are derived from PDF size, the same DPI can produce very different pixel counts on different pages. A portrait A4 page at 300 DPI uses about 33 MiB for one uncompressed BGRA bitmap. A US Letter page at the same DPI uses about 32 MiB. Doubling the DPI in both dimensions produces roughly four times as many pixels. Encoder output size is a separate quantity.

Use service-controlled `Width` and `Height` when you need fixed output dimensions. With only one dimension and `WithAspectRatio = true`, the other follows the source page aspect ratio, so account for extreme page shapes. Check the effect of rotation and bounds if your service accepts those options. Enforce the size budget before rendering so it applies to the worker allocation as well as the returned bitmap.

`UseTiling` is off by default. It can help PDFium render large pages by composing segments into the final image. The final image is still one bitmap and must fit in memory. The processor can enforce `MaxPdfBytes` and `MaxPageCount` before preparing a render. `MaxRenderPixels` and `MaxBitmapBytes` bound the final raster before pixel allocation. These are per-document or per-raster limits. Budget separately for native PDFium allocations, temporary tile and encoder buffers, and simultaneous requests. Treat the signed 32-bit bitmap byte-count limit and the IPC message limit as implementation ceilings.

### Bound request admission and execution in the host

For uploaded PDFs, set separate limits for input bytes, concurrent requests, page count or selected page count, output pixels, elapsed time, and temporary storage. A page-selection limit bounds how many pages you ask to render, even when a document contains many more. `MaxPageCount` caps the total number of pages in the PDF, including pages outside the selection.

The pool has no limit on the number of waiting jobs. `QueueTimeout` bounds how long an individual worker job can wait after input preparation. `ParallelConversionError.QueueFull` is reserved for a future admission limit and is currently never returned. The application owns the admission policy and the response sent when it rejects work. Budget total memory across the host and all worker processes, including uploads already being read, buffered results, and native allocations.

Use `GetPageCountAsync`, `GetPageSizeAsync`, or `GetPageSizesAsync` when you only need metadata. Page indices are zero-based, and page dimensions are in PDF points (72 points per inch). Metadata calls still load the PDF and participate in the same worker pool and input limits.

In ASP.NET Core, place a [concurrency limiter](https://learn.microsoft.com/en-us/aspnet/core/performance/rate-limit?view=aspnetcore-11.0) before the endpoint or middleware that reads or buffers the upload. A policy can bound both active requests and the waiting queue. Configure a request-body limit in the hosting stack, such as [Kestrel's request-body limit](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/options?view=aspnetcore-11.0#maximum-request-body-size), and account for any proxy in front of it. Configure endpoint-specific policies when the rest of the application has different needs. For non-HTTP inputs with unknown length, use a bounded stream or staging copy that enforces the byte limit as data is read.

Pass `HttpContext.RequestAborted` to the processor or link it to an application deadline with `CancellationTokenSource.CreateLinkedTokenSource` and `CancelAfter`. The start, queue, and render deadlines cover different phases. `QueueTimeout` starts after input preparation. `RenderTimeout` covers an individual operation and its worker response, including worker-side encoding if requested. Use the caller token for the whole conversion and delivery, including reading the input and writing the response. A deadline set inside an endpoint starts when that endpoint runs. Cancellation can take longer when a stream ignores its token or when a worker must be stopped before cleanup can finish.

For multiple pages, choose a response format that represents separate images. A batch can fail after producing some pages, so finish the batch before committing the response if your API promises all-or-nothing delivery.

### Protect temporary files and untrusted inputs

Worker processes isolate PDFium crashes from the host. They run under the host application's identity and privileges. For publicly supplied PDFs, give the service limited privileges and use an OS or container sandbox if the deployment requires a security boundary.

Set `TempDirectory` to a private, writable directory outside any publicly served path when files can contain sensitive data. The processor generates unique names for temporary PDFs, raw bitmaps and encoded images. On Unix it requests permissions `0600` for files and `0700` for newly created directories, subject to the process umask. Existing directory permissions and Windows ACLs are unchanged. The application is responsible for securing the directory and its parents against access or modification by other users.

A reused `FileStream` is reopened by path. Keep the original file in a protected location, and keep it available and unchanged until the request or page enumeration finishes. The library leaves that source file in place. Allow disk capacity for staged PDFs, raw bitmaps and encoded images across concurrent requests. The processor attempts to clean up its temporary files during request cleanup and disposal. A forced process exit can leave files behind, so account for stale files in the service's storage policy.

### Handle cancellation, worker errors, and shutdown

An individual request can be cancelled without disposing the processor. If cancellation interrupts worker communication, the pool can discard that worker and start a replacement when it needs the slot again. The rest of the pool stays available.

`ParallelConversionException.Error` is the category for conversion failures. It distinguishes errors such as a missing or incorrect password, an exceeded resource limit, a timeout, and a worker failure. For `Timeout`, use `TimeoutPhase` to distinguish worker startup, queueing, and execution. `RemoteExceptionType` remains available for diagnostics. If the pool detects that a worker has already exited when it takes the slot, it starts a replacement before sending the job. A worker can still exit after that check. If the IPC exchange fails, the job reports a failure and the pool can replace the worker for later jobs. A complete error reply from an otherwise healthy worker can leave the connection reusable.

Handle cancellation, invalid inputs, deployment and I/O failures, and temporary-storage problems according to the host application's policy. Invalid arguments and caller cancellation still use standard .NET exceptions. A startup deadline is reported as `ParallelConversionException` with `Error = Timeout` and `TimeoutPhase = WorkerStartup`. Remote errors can include a message and stack trace. Use those details in controlled diagnostics and return application-defined error responses to clients. Retrying a failed conversion is a caller decision and requires input that can be read again.

If an operation and its cleanup both fail, the call can throw an `AggregateException`. Inspect the inner exceptions to recover the original conversion failure and the cleanup errors.

Dispose the processor at host shutdown, or use `await using` when the application owns it directly. Disposal cancels active and queued requests and stops workers. If the host needs a graceful drain, stop accepting new requests and allow existing requests to finish within the host's shutdown budget before cancelling the remainder and disposing the processor. Dispose enumerators and returned bitmaps separately.

`DisposeAsync` waits for outstanding work and cleanup. Worker termination waits for process exit without a separate deadline. Input and output streams that ignore cancellation can also delay cleanup. The configured worker and queue timeouts do not guarantee a maximum duration for disposal.

For production diagnostics, monitor CPU, process memory in the host and workers, temporary-file usage, worker exits, request duration, and overload rejections. Native pixel buffers contribute to process memory as well as the managed allocations visible to the GC.

The host publishes metrics and traces under `PDFtoImage.Parallel` using .NET `Meter` and `ActivitySource`. A DI host can pass `IMeterFactory` to the processor constructor. Metrics cover worker starts and retirements, idle and busy workers, queue depth, outcomes, timings, and output sizes. The application chooses how to collect them.

### Deploy the worker with the application

PDFtoImage.Parallel starts another instance of the consuming application in worker mode before its entry point. Framework-dependent, self-contained, trimmed single-file, and Native AOT applications are supported. Deploy the application and its native assets for the target operating system and architecture, and allow it to start child processes and use local pipes.

CoreCLR uses a startup hook. Leave `System.StartupHookProvider.IsSupported` enabled. The package enables startup-hook support for trimmed CoreCLR publishes. Native AOT enters the worker through a module initializer.

When an apphost is available, the library can launch the application's executable directly. For managed applications published without an apphost, it can fall back to `dotnet exec`. In that case, ensure the worker's environment can resolve `dotnet` and that the application files and the appropriate runtime are available. Test an actual render from the published application under the same identity and process restrictions used in production. A successful application startup alone does not exercise worker startup.

## Minimal ASP.NET Core example

Use this as `Program.cs` in a .NET 11 ASP.NET Core project that references `PDFtoImage.Parallel`. The only route, `POST /render`, reads a PDF from the raw request body and returns the first page as a PNG. A singleton processor uses memory-mapped transfer, explicit worker timeouts, and a request-linked conversion deadline. The route maps input errors, limits, and worker failures to HTTP status codes before it sends the buffered PNG. For a public endpoint, also apply [host admission limits](#bound-request-admission-and-execution-in-the-host).

```csharp
using PDFtoImage.Parallel;

const long maxPdfBytes = 16 * 1024 * 1024;
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(server => server.Limits.MaxRequestBodySize = maxPdfBytes);
builder.Services.AddSingleton<IParallelPdfProcessor>(_ => new ParallelPdfProcessor(new ProcessorOptions
{
    WorkerCount = 2,
    TransferMode = ProcessorTransferMode.MemoryMappedFile,
    WorkerStartupTimeout = TimeSpan.FromSeconds(10),
    QueueTimeout = TimeSpan.FromSeconds(5),
    RenderTimeout = TimeSpan.FromSeconds(15),
    MaxPdfBytes = maxPdfBytes,
    MaxPageCount = 200,
    MaxRenderPixels = 10_000_000
}));

var app = builder.Build();
app.MapPost("/render", async Task<IResult> (HttpContext http, IParallelPdfProcessor processor) =>
{
    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
    deadline.CancelAfter(TimeSpan.FromSeconds(30));
    using var png = new MemoryStream();

    try
    {
        await processor.EncodeAsync(http.Request.Body, png, ImageEncodingFormat.Png, leaveOpen: true,
            options: new PDFtoImage.RenderOptions(Dpi: 150), cancellationToken: deadline.Token);
        return Results.File(png.ToArray(), "image/png");
    }
    catch (BadHttpRequestException error)
    {
        return Results.StatusCode(error.StatusCode);
    }
    catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
    {
        return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
    }
    catch (OperationCanceledException) when (deadline.IsCancellationRequested)
    {
        return Results.StatusCode(504);
    }
    catch (ParallelConversionException error)
    {
        return Results.StatusCode(error.Error switch
        {
            ParallelConversionError.InvalidDocument => 400,
            ParallelConversionError.PasswordRequired or ParallelConversionError.InvalidPassword or
                ParallelConversionError.UnsupportedDocumentSecurity => 422,
            ParallelConversionError.ResourceLimitExceeded => 413,
            ParallelConversionError.Timeout when error.TimeoutPhase == ParallelTimeoutPhase.Render => 504,
            ParallelConversionError.Timeout or ParallelConversionError.WorkerStartupFailed => 503,
            ParallelConversionError.WorkerCrashed or ParallelConversionError.CommunicationFailed => 502,
            _ => 500
        });
    }
});
app.Run();
```
