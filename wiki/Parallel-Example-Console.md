[Parallel](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Overview) / Console · [Processor API](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage.Parallel.ParallelPdfProcessor)

# Convert two documents concurrently

Use the .NET 11 SDK on a [supported desktop or server](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Overview). Choose two small, trusted PDFs with different first pages. One processor can serve both requests.

```sh
dotnet new console -n PdfBatch --use-program-main
cd PdfBatch
dotnet add package PDFtoImage.Parallel --version 2.0.0
```

## Replace `Program.cs`

```csharp
using PDFtoImage.Parallel;

internal static class Program
{
    static async Task Main()
    {
        await using var pool = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 2 });
        await Task.WhenAll(ConvertAsync("a.pdf", "a.png"), ConvertAsync("b.pdf", "b.png"));

        async Task ConvertAsync(string input, string output)
        {
            await using var pdf = File.OpenRead(input);
            await using var png = File.Create(output);
            await pool.EncodeAsync(pdf, png, ImageEncodingFormat.Png, leaveOpen: true);
            Console.WriteLine(output);
        }
    }
}
```

Place `a.pdf` and `b.pdf` in the project directory. Running `dotnet run` writes `a.png` and `b.png` there, overwriting any previous results. The two filenames can appear in either order. Verify that each PNG matches its own source.

Each task owns its streams. Both calls start before the explicit asynchronous `Main` awaits completion. The workers encode the PNGs, so the caller needs no intermediate bitmap. Disposing the pool after both calls releases its workers.

## Publish with Native AOT

Install the [Native AOT prerequisites](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#prerequisites). Publish on the target OS for its own architecture. This example uses Linux x64.

```sh
dotnet publish -c Release -r linux-x64 -p:PublishAot=true -o ../native-batch
../native-batch/PdfBatch
```

For macOS on Apple silicon use `osx-arm64`. For Windows x64 use `win-x64` and run `../native-batch/PdfBatch.exe`. Keep the whole publish directory together. Run from the directory containing the two PDFs and check both images again.

The Native AOT module initializer selects worker mode before `Main`. If the published program fails to start workers, verify that the process can start a second copy of itself and use local pipes. For continuous processing see the [Worker Service](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Example-Worker-Service).
