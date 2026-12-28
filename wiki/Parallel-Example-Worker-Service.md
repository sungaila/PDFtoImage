[Parallel](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Overview) / Worker Service · [Processor options](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage.Parallel.ProcessorOptions)

# Process a PDF inbox as a service

Use a .NET 11 Worker Service for a trusted, single-producer inbox. Every five seconds it looks for PDFs and writes a PNG of each first page. Up to two files share one worker pool. The PDF stays in the inbox. An existing output means the job is complete. Use unique filenames and a single service instance per inbox.

## Create the host

```sh
dotnet new worker -n PdfWorker --use-program-main
cd PdfWorker
dotnet add package PDFtoImage.Parallel --version 2.0.0
dotnet add package Microsoft.Extensions.Hosting.WindowsServices --version 11.0.1
dotnet add package Microsoft.Extensions.Hosting.Systemd --version 11.0.1
```

The template supplies `Microsoft.Extensions.Hosting`. Delete the unused template `Worker.cs`. The example uses an explicit asynchronous `Main` and a `BackgroundService`, which implements `IHostedService`.

### Edit `PdfWorker.csproj`

Insert this group immediately before `</Project>`. The build targets plain `net11.0`. Select the integration using the **publish target** so cross-publishing works regardless of the developer's operating system.

```xml
<PropertyGroup>
  <DefineConstants Condition="$(RuntimeIdentifier.StartsWith('win-'))">$(DefineConstants);PDF_WINDOWS</DefineConstants>
  <DefineConstants Condition="$(RuntimeIdentifier.StartsWith('linux-'))">$(DefineConstants);PDF_LINUX</DefineConstants>
  <DefineConstants Condition="$(RuntimeIdentifier.StartsWith('osx-'))">$(DefineConstants);PDF_MACOS</DefineConstants>
</PropertyGroup>
```

### Replace `Program.cs`

```csharp
using PDFtoImage.Parallel;

internal static class Program
{
    static async Task Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });
#if PDF_WINDOWS
        builder.Services.AddWindowsService(o => o.ServiceName = "PdfWorker");
#elif PDF_LINUX
        builder.Services.AddSystemd();
#elif PDF_MACOS
        // launchd supervises the foreground process. ConsoleLifetime handles SIGTERM.
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
#endif
        builder.Services.AddSingleton<IParallelPdfProcessor>(_ =>
            new ParallelPdfProcessor(new ProcessorOptions
            {
                WorkerCount = 2,
                MaxPdfBytes = 16 * 1024 * 1024,
                MaxPageCount = 200,
                MaxRenderPixels = 8_000_000,
                RenderTimeout = TimeSpan.FromSeconds(20)
            }));
        builder.Services.AddHostedService<Inbox>();
        await builder.Build().RunAsync();
    }
}

sealed class Inbox(IParallelPdfProcessor pool, ILogger<Inbox> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var root = Environment.GetEnvironmentVariable("PDF_ROOT")
            ?? Path.Combine(AppContext.BaseDirectory, "data");
        if (!Path.IsPathFullyQualified(root))
            throw new InvalidOperationException("PDF_ROOT must be an absolute path.");

        var input = Directory.CreateDirectory(Path.Combine(root, "in")).FullName;
        var output = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
        log.LogInformation("Watching {Directory}", input);

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = 2, CancellationToken = stoppingToken
        };
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            await Parallel.ForEachAsync(Directory.EnumerateFiles(input, "*.pdf"), options,
                async (path, token) =>
                {
                    var name = Path.GetFileNameWithoutExtension(path);
                    var result = Path.Combine(output, name + ".png");
                    if (File.Exists(result)) return;
                    var partial = result + ".part";
                    try
                    {
                        await using var pdf = File.OpenRead(path);
                        await using (var png = File.Create(partial))
                        {
                            await pool.EncodeAsync(pdf, png, ImageEncodingFormat.Png,
                                leaveOpen: true, options: new PDFtoImage.RenderOptions(Dpi: 144),
                                cancellationToken: token);
                        }
                        File.Move(partial, result);
                        log.LogInformation("Rendered {Name}", name);
                    }
                    catch (ParallelConversionException ex)
                    {
                        log.LogWarning("Cannot render {Name}: {Reason}", name, ex.Error);
                    }
                    catch (IOException) { log.LogWarning("I/O failure for {Name}", name); }
                    finally
                    {
                        try
                        {
                            File.Delete(partial);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            log.LogWarning(ex, "Cannot remove temporary output for {Name}", name);
                        }
                    }
                });
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
```

## Check the foreground run

Run `dotnet run`. Without a runtime identifier this uses the console lifetime. Find the logged inbox path. Copy a trusted file there as `sample.tmp` and rename it to `sample.pdf` after the copy completes. Check `out/sample.png` in the adjacent output folder. Press Ctrl+C. The token cancels active calls and the host disposes the pool.

Publishers should use the same rename convention to avoid half-written inputs. The temporary PNG is renamed only after encoding succeeds. A failed file will be retried on each scan. Move permanently invalid inputs out of the inbox. Add a retry budget, quarantine and retention policy for unattended use.

## Install on one of the following platforms

Each section uses a self-contained publish. Choose the RID for your machine. Install the entire publish directory including native assets. Only register the main application. It needs permission to start child processes and use local pipes. Keep binaries read-only for the service identity and grant it write access to its data directory.

<details>
<summary>Windows x64</summary>

Publish from the project directory.

```powershell
dotnet publish -c Release -r win-x64 --self-contained -o ../publish-win
```

In elevated PowerShell, use fresh directories. This example runs as Local Service. The SID below identifies that account even on localized systems. Set the service-specific environment before starting the service.

```powershell
New-Item -ItemType Directory C:\PdfWorker, C:\ProgramData\PdfWorker
Copy-Item ..\publish-win\* C:\PdfWorker -Recurse
icacls C:\ProgramData\PdfWorker /grant '*S-1-5-19:(OI)(CI)M'
sc.exe create PdfWorker binPath= C:\PdfWorker\PdfWorker.exe obj= "NT AUTHORITY\LocalService" start= auto
New-ItemProperty HKLM:\SYSTEM\CurrentControlSet\Services\PdfWorker -Name Environment -PropertyType MultiString -Value 'PDF_ROOT=C:\ProgramData\PdfWorker'
Start-Service PdfWorker
Get-Service PdfWorker
```

Check `C:\ProgramData\PdfWorker\in` and `out`. See **Event Viewer → Windows Logs → Application** for warnings. To stop and unregister, run `Stop-Service PdfWorker` followed by `sc.exe delete PdfWorker`.

</details>

<details>
<summary>Linux x64 with systemd</summary>

Publish for a glibc distribution and install the application. Use `linux-musl-x64` for musl where applicable.

```sh
dotnet publish -c Release -r linux-x64 --self-contained -o ../publish-linux
sudo install -d /opt/pdfworker
sudo cp -a ../publish-linux/. /opt/pdfworker/
```

Create `/etc/systemd/system/pdfworker.service`. The systemd integration signals readiness with `Type=notify`. The service manager creates an isolated identity and writable state directory.

```ini
[Unit]
Description=PDF inbox renderer

[Service]
Type=notify
ExecStart=/opt/pdfworker/PdfWorker
WorkingDirectory=/opt/pdfworker
DynamicUser=yes
StateDirectory=pdfworker
Environment=PDF_ROOT=/var/lib/pdfworker
PrivateTmp=yes
NoNewPrivileges=yes
Restart=on-failure
RestartSec=10
KillMode=mixed
TimeoutStopSec=45

[Install]
WantedBy=multi-user.target
```

```sh
sudo systemctl daemon-reload
sudo systemctl enable --now pdfworker
sudo systemctl status pdfworker
sudo journalctl -u pdfworker -n 30
```

Use `/var/lib/pdfworker/in` and `out`. Make test files readable by the service. To uninstall, run `sudo systemctl disable --now pdfworker`, remove the unit file you created and run `sudo systemctl daemon-reload`.

</details>

<details>
<summary>macOS 14 or later with launchd</summary>

These commands target Apple silicon. Use `osx-x64` on Intel. Provision a dedicated unprivileged account named `pdfworker` first. The .NET Generic Host runs in the foreground and handles the termination signal from launchd.

```sh
dotnet publish -c Release -r osx-arm64 --self-contained -o ../publish-mac
sudo mkdir -p /usr/local/lib/pdfworker /var/db/pdfworker
sudo cp -R ../publish-mac/. /usr/local/lib/pdfworker/
sudo chown pdfworker /var/db/pdfworker
sudo chmod 700 /var/db/pdfworker
```

Create `/Library/LaunchDaemons/com.example.pdfworker.plist` as a root-owned file.

```xml
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>com.example.pdfworker</string>
  <key>ProgramArguments</key>
  <array><string>/usr/local/lib/pdfworker/PdfWorker</string></array>
  <key>UserName</key><string>pdfworker</string>
  <key>WorkingDirectory</key><string>/usr/local/lib/pdfworker</string>
  <key>EnvironmentVariables</key>
  <dict><key>PDF_ROOT</key><string>/var/db/pdfworker</string></dict>
  <key>RunAtLoad</key><true/>
  <key>KeepAlive</key><dict><key>SuccessfulExit</key><false/></dict>
  <key>StandardOutPath</key><string>/var/db/pdfworker/output.log</string>
  <key>StandardErrorPath</key><string>/var/db/pdfworker/error.log</string>
</dict>
</plist>
```

```sh
plist=/Library/LaunchDaemons/com.example.pdfworker.plist
sudo chown root:wheel "$plist"
sudo chmod 644 "$plist"
plutil -lint "$plist"
sudo launchctl bootstrap system "$plist"
sudo launchctl print system/com.example.pdfworker
sudo tail /var/db/pdfworker/output.log
```

Use `/var/db/pdfworker/in` and `out`. To stop, run `sudo launchctl bootout system/com.example.pdfworker`. Remove the plist to prevent startup on the next boot.

</details>

## Verify the installed service

Repeat the foreground test under the service identity. Submit two PDFs and check the PNGs, then restart the service. Completed files should be skipped. Ensure that access to the inbox is limited to trusted producers. Removing a service registration leaves the documents, outputs and deployment files in place.

See [Microsoft's Worker Service guide](https://learn.microsoft.com/dotnet/core/extensions/workers), [Windows services](https://learn.microsoft.com/dotnet/core/extensions/windows-service) and [Apple's launchd guide](https://developer.apple.com/library/archive/documentation/MacOSX/Conceptual/BPSystemStartup/Chapters/CreatingLaunchdJobs.html).
