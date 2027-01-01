# Benchmark and Canary reports

The [Benchmark workflow](../.github/workflows/benchmark.yml) runs weekly on Windows, Ubuntu and macOS. Current builds with Parallel run 61 scenarios per build. Windows also runs the 39 synchronous Core scenarios on .NET Framework 4.8.1. Older revisions have fewer supported scenarios. The archived reports identify the runtime, package graph, fixture hashes and scenario settings.

The DPI group renders the first page of `fixtures/mixed-document.pdf` at 72, 96, 150, 200, 300, 600 and 1200 DPI with `UseTiling` both enabled and disabled. At 600 and 1200 DPI, enabling it produces 4 and 12 tiles. At lower densities both settings use the single-image path. Use the same DPI and tiling setting when comparing commits. The difference between the two tiling settings within one build answers a separate question.

## Compare two revisions

1. In GitHub Actions, dispatch **Benchmark** from a branch that includes the benchmark harness. Set `comparison_ref` to the before commit and `pdftoimage_ref` to the after commit. An empty `pdftoimage_ref` selects Stable. Override PDFium or SkiaSharp if you need to repeat a measurement with exact versions.
2. Keep the runner, runtime and scenario fixed when reading a comparison. The report lists both resolved commits or package versions, the timing samples, median, median absolute deviation and the resolved dependencies. Changes within the measured noise threshold merit another run.
3. Download the artifacts within seven days. To keep a comparison available on the website, start the workflow on `master` with `publish_comparison` enabled. Open that attempt under **Benchmark → Run** and use **Share**. Only regular runs contribute to Overview and its automatic reference selection.

The Overview groups comparable Master runs by commit and dependency versions and Stable results by package versions. The latest 50 aggregate points per series are shown. On both Benchmark and Canary, the Run tab can open any published attempt through its URL.

Before optimizing the libraries, publish a complete regular benchmark from the unchanged library source and record the workflow commit and attempt. Check that all three runners report their supported cases, that both Windows runtimes are present, and that the RSS results for the highest DPI complete. If a runner nears the job limit, keep the full scenario set and split jobs while measuring both versions of each pair together.

## Validate changes

Run `node --test monitoring/*.test.mjs` from the repository root. The test suite checks the fixed fixture, catalog, URL format, manual inputs, archive, and grouping. Use the repository's .NET tests for raster output and worker behavior. Browser checks should include reloading a shared attempt under `/PDFtoImage/`, switching filters with browser history, and copying the link when the clipboard is unavailable.

Time and resident memory are measured in separate processes. RSS represents sampled resident host and worker memory. It can miss short peaks or count shared pages more than once. The IPC input scenarios also report managed bytes allocated by the host. The bitmap sequence reports a final RSS sample after freeing the returned images, while the worker remains running.
