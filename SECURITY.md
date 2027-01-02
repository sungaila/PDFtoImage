# Security Policy

PDFtoImage and PDFtoImage.Parallel are .NET wrappers that use [PDFium](https://pdfium.googlesource.com/pdfium/) to render PDFs and [SkiaSharp](https://github.com/dotnet/SkiaSharp) to handle images. SkiaSharp is a C# wrapper for [Skia](https://skia.org/).

Google maintains PDFium and Skia. Microsoft's .NET team and Uno Platform maintain SkiaSharp.

Each new PDFtoImage release picks up upstream fixes from these projects by pinning the latest available NuGet dependency versions.

## Supported Versions

| Version of PDFtoImage or PDFtoImage.Parallel | Security updates   |
| -------------------------------------------- | ------------------ |
| Latest stable release of each package        | :white_check_mark: |
| Earlier releases                             | :x:                |

Each release supports only the PDFium and SkiaSharp versions pinned for that release. If a critical vulnerability becomes known, we may ship an out-of-band update once a fixed dependency build is available.

The [Canary dashboard](https://www.sungaila.de/PDFtoImage/canary) shows compatibility test results for newer PDFium and SkiaSharp versions, tested individually and together. Check the results for your package version and platform.

To use a newer PDFium version, add a direct NuGet reference in your application to the relevant `bblanchon.PDFium.*` package. To use a newer SkiaSharp version, add direct references to `SkiaSharp` and the matching `SkiaSharp.NativeAssets.*` packages.

We perform additional testing only on the pinned dependency versions. Newer versions are checked for basic compatibility by our standard automated Canary tests. Passing those tests provides no guarantee of full compatibility.

## Reporting a Vulnerability

Report vulnerabilities in upstream dependencies to the affected project first.

- **PDFium.** [Chromium security bug reporting](https://www.chromium.org/Home/chromium-security/reporting-security-bugs/)
- **Prebuilt PDFium binaries and their NuGet packaging.** [bblanchon/pdfium-binaries](https://github.com/bblanchon/pdfium-binaries)
- **SkiaSharp.** [Microsoft Security Response Center](https://msrc.microsoft.com/create-report)

For vulnerabilities in PDFtoImage or PDFtoImage.Parallel, or if you are unsure which component is affected, use **Report a vulnerability** on the project's [GitHub Security Advisories page](https://github.com/sungaila/PDFtoImage/security/advisories).

Include the affected package and dependency versions, the .NET version, the operating system and architecture and a description of the behavior and its security impact. If an upstream advisory already exists, include its link.

We share the outcome of our review and any next steps in your private report on the GitHub Security Advisories page. If we confirm a vulnerability, we coordinate the fix and disclosure in the same report. If we close the report, we explain why there.
