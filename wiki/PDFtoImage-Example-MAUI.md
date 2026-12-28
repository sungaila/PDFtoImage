[PDFtoImage](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-Overview) / .NET MAUI · [Conversion API](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage.Conversion)

# Browse a local PDF in .NET MAUI

Use the .NET 11 SDK and a MAUI development environment for your target platform. On a Windows or Mac development machine with the platform tools installed, create the C# UI template.

```sh
dotnet workload install maui
dotnet new maui -n PdfPocket --ui csharp
cd PdfPocket
```

In `PdfPocket.csproj` edit the existing conditional `SupportedOSPlatformVersion` values. Set Android to `31.0` and iOS and Mac Catalyst to `17.4`. Leave the Windows value unchanged. Then run `dotnet add package PDFtoImage --version 6.1.0`.

Keep the template's platform entry points, `MauiProgram.CreateMauiApp` and shell. They already open `MainPage`. The file picker can return a stream without a usable local path, so copy it before rendering.

## Replace `MainPage.cs`

```csharp
using PDFtoImage;

namespace PdfPocket;

public class MainPage : ContentPage
{
    readonly Button open = new() { Text = "Open PDF" };
    readonly Button back = new() { Text = "Previous", IsEnabled = false };
    readonly Button next = new() { Text = "Next", IsEnabled = false };
    readonly Label status = new() { Text = "Choose a PDF" };
    readonly Image preview = new() { Aspect = Aspect.AspectFit };
    byte[]? pdf;
    int page, count;

    public MainPage()
    {
        Title = "Reader";
        var grid = new Grid { Padding = 12, RowSpacing = 8 };
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        grid.Add(new HorizontalStackLayout { Spacing = 6, Children = { open, back, next } });
        grid.Add(status, 0, 1);
        grid.Add(preview, 0, 2);
        Content = grid;

        open.Clicked += async (_, _) => await LoadAsync(0, true);
        back.Clicked += async (_, _) => await LoadAsync(page - 1, false);
        next.Clicked += async (_, _) => await LoadAsync(page + 1, false);
    }

    async Task LoadAsync(int index, bool pick)
    {
        open.IsEnabled = back.IsEnabled = next.IsEnabled = false;
        try
        {
            var bytes = pdf;
            if (pick)
            {
                var file = await FilePicker.Default.PickAsync(new PickOptions
                {
                    FileTypes = FilePickerFileType.Pdf
                });
                if (file is null) return;
                await using var source = await file.OpenReadAsync();
                using var buffer = new MemoryStream();
                await source.CopyToAsync(buffer);
                bytes = buffer.ToArray();
            }
            if (bytes is null) return;

            var total = pick ? await Task.Run(() => Conversion.GetPageCount(bytes)) : count;
            var png = await Task.Run(() =>
            {
                using var output = new MemoryStream();
                Conversion.SavePng(output, bytes, page: index,
                    options: new RenderOptions(Width: 1000, WithAspectRatio: true));
                return output.ToArray();
            });
            preview.Source = ImageSource.FromStream(() => new MemoryStream(png));
            pdf = bytes;
            count = total;
            page = index;
            status.Text = $"Page {page + 1} of {count}";
        }
        catch (Exception ex) { status.Text = ex.Message; }
        finally
        {
            open.IsEnabled = true;
            back.IsEnabled = page > 0;
            next.IsEnabled = page + 1 < count;
        }
    }
}
```

## Run on a device

Select a device in your IDE or start an Android emulator with API 31 or later and run `dotnet build -t:Run -f net11.0-android`. Put a small, trusted PDF in Downloads on the device. Tap **Open PDF**, pick the file and move between pages.

The page label starts at one, while PDF indices start at zero. Each request from the MAUI image loader gets a fresh stream. The app keeps the PDF and the current preview in memory. Rendering off the UI thread keeps navigation responsive.
