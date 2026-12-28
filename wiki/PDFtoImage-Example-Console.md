[PDFtoImage](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-Overview) / Console · [Conversion API](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage.Conversion)

# Save the first page as a PNG

Use the .NET 11 SDK on Windows, Linux or macOS and a small PDF you can open without a password. These commands create a console application with an explicit `Main` entry point. The platform analyzer can report `CA1416` because the template also targets platforms without native PDFium support.

```sh
dotnet new console -n PdfFirst --use-program-main
cd PdfFirst
dotnet add package PDFtoImage --version 6.1.0
```

## Replace `Program.cs`

```csharp
using PDFtoImage;

internal static class Program
{
    static int Main(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("Usage: PdfFirst <input.pdf>");
            return 1;
        }

        using var pdf = File.OpenRead(args[0]);
        Conversion.SavePng("page-1.png", pdf, page: 0, leaveOpen: true);
        Console.WriteLine(Path.GetFullPath("page-1.png"));
        return 0;
    }
}
```

## Run it

Copy your PDF into the project directory as `document.pdf`. Use an empty output location because the example writes the same filename on each run.

```sh
dotnet run -- document.pdf
```

Open `page-1.png`. It should show the first page. The `using` declaration closes the input after the conversion. Change `page: 0` to `page: ^1` to select the last page.

## Publish with Native AOT

Install the [native compiler prerequisites](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#prerequisites) on the target OS. Run the following on Windows x64, or replace `win-x64` with your local runtime identifier, such as `linux-x64` or `osx-arm64`.

```sh
dotnet publish -c Release -r win-x64 -p:PublishAot=true -o ../native-first
../native-first/PdfFirst.exe document.pdf
```

On Linux or macOS run `../native-first/PdfFirst document.pdf`. Use the complete publish directory, including native PDFium and SkiaSharp files. Check the printed path and the PNG again. This verifies the published binary can actually load its native dependencies.
