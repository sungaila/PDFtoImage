[Home](https://github.com/sungaila/PDFtoImage/wiki/Home) / Parallel · [API reference](https://github.com/sungaila/PDFtoImage/wiki/Parallel-API) · [PDFtoImage](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-Overview)

# PDFtoImage.Parallel

[PDFtoImage.Parallel](https://www.nuget.org/packages/PDFtoImage.Parallel/) distributes rendering across worker processes. Each worker runs one PDFium operation at a time. Reuse a single processor so requests share the same pool.

| Guide | Workload | What to look for |
| --- | --- | --- |
| [Console and Native AOT](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Example-Console) | Two PDFs at once | Await independent conversions and dispose the pool |
| [Minimal API](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Example-Minimal-API) | First page as a PNG | Share a processor and forward cancellation |
| [Worker Service](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Example-Worker-Service) | Files arriving in a directory | Bound background work and stop cleanly on Windows, Linux and macOS |
| [Public conversion service](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Example-Public-Service) | Concurrent uploads | Limit admission, configure worker budgets and handle failures |

## Deployment checklist

Use .NET 11 on Windows 10 or Windows Server 2016 and later, Linux (glibc or musl), or macOS 14 and later. The host must be allowed to launch child processes and use local pipes. For mobile, Unity and browser apps, see [PDFtoImage](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-Overview).

The examples target plain `net11.0`, so the platform analyzer may report `CA1416` at calls to the processor. The examples assume one of the systems listed above. In a portable app, check the operating system before creating the pool.

1. Deploy the application with its native assets. The processor starts another instance of the application in worker mode before `Main`. Only the host needs service registration.
2. Keep CoreCLR startup hooks enabled. For Native AOT, worker startup uses a module initializer.
3. Render a real document under the deployment identity. Starting the web server alone does not exercise worker startup.

## API map

Start with [IParallelPdfProcessor](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage.Parallel.IParallelPdfProcessor) and [ProcessorOptions](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage.Parallel.ProcessorOptions). Use `EncodeAsync` when the destination wants encoded bytes. Use `ToImagesAsync` when processing individual bitmaps in order. Dispose each bitmap and propagate cancellation. The processor owns the input stream by default. Pass `leaveOpen: true` for a stream owned by another component.

The [API reference](https://github.com/sungaila/PDFtoImage/wiki/Parallel-API) is automatically generated from `master`. The guides target package 2.0.0.
