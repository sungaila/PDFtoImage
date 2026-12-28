# PDFtoImage

Turn a page into a PNG, show a PDF inside an app, or run a conversion service. Both packages use PDFium to render pages and SkiaSharp to work with images. Choose the package according to **where the PDF runs** and **how many requests must make progress at once**.

| I want to… | Start here | API reference |
| --- | --- | --- |
| Preview a local document or export a few pages | [PDFtoImage](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-Overview) | [PDFtoImage API](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-API) |
| Keep several CPU cores busy across documents or requests | [Parallel](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Overview) | [PDFtoImage.Parallel API](https://github.com/sungaila/PDFtoImage/wiki/Parallel-API) |

## Try a conversion

The [console walkthrough](https://github.com/sungaila/PDFtoImage/wiki/PDFtoImage-Example-Console) saves the first page with one call. To see the same operation behind an HTTP endpoint, follow the [Minimal API walkthrough](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Example-Minimal-API). For uploads from the public, read the [service guide](https://github.com/sungaila/PDFtoImage/wiki/Parallel-Example-Public-Service) before accepting traffic.

## Reading this wiki

The guides use zero-based page numbers. Page `0` is the first page. A rendered image contains pixels, so text selection and links from the original PDF do not carry over.

The API reference is **automatically generated** from [master](https://github.com/sungaila/PDFtoImage/tree/master/src) for .NET 11. It may include changes newer than the packages used in the guides. Correct API descriptions in the source XML comments. Each publication replaces the contents of the wiki repository's `api/` directory.

## Maintaining the guides

The [wiki files in the repository](https://github.com/sungaila/PDFtoImage/tree/master/wiki) provide the initial text. Copy them manually to the root of the wiki repository, keeping their filenames. On a new wiki, create the Home page first. Edit the guides in the wiki after that. The workflow never imports those files or copies wiki edits back. Keep new manual pages outside `api/` and give them titles distinct from generated pages.
