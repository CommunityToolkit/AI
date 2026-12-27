# CommunityToolkit.DocumentExtraction.PdfPig

Extracts text and page geometry from PDFs that have a text layer, locally, using
[PdfPig](https://github.com/UglyToad/PdfPig). No service, credentials or model downloads.
It doesn't do OCR: scanned, image-only PDFs come back with no text.

It returns the same `ExtractionDocument` as every
[DocumentExtraction provider](https://github.com/CommunityToolkit/AI/blob/main/DocumentExtraction/README.md),
so you can add an OCR provider later without changing the code that reads the result.

## Getting started

### Install

```shell
dotnet add package CommunityToolkit.DocumentExtraction.PdfPig --prerelease
```

These APIs are experimental. Opt in from your project file
([details](https://github.com/CommunityToolkit/AI/blob/main/DocumentExtraction/README.md#experimental-api-diagnostics)):

```xml
<NoWarn>$(NoWarn);CTDE0001;MEDE0001;EXTEXP0019</NoWarn>
```

### Example usage

```csharp
using CommunityToolkit.DocumentExtraction.PdfPig;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Documents;

using var extractor = new PdfPigDocumentExtractionClient();
using var input = File.OpenRead("document.pdf");

ExtractionDocument document = await extractor.ExtractAsync(input, "document.pdf", "application/pdf");

foreach (var element in document.EnumerateContent())
{
    if (element.Content is TextContent text)
    {
        Console.WriteLine(text.Text);
    }
}
```

## Better blocks and headings

By default, each text block is a PdfPig segment. For paragraph-sized blocks, use the
Docstrum segmenter. To mark headings, pass a `roleResolver`. This one treats large text as a heading:

```csharp
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;

using var extractor = new PdfPigDocumentExtractionClient(
    pageSegmenter: DocstrumBoundingBoxes.Instance,
    roleResolver: block => block.TextLines[0].Words[0].Letters[0].PointSize >= 13 ? "heading" : null);
```

The role is your heuristic. PdfPig doesn't detect headings itself.

## Page geometry

Each text block records its page and a four-point bounding box, in PDF points with
the origin at the bottom-left:

```csharp
foreach (var text in document.EnumerateContent().OfType<ExtractionDocumentTextElement>())
foreach (var source in text.Sources)
{
    Console.WriteLine($"Page {source.Page.PageNumber}: {string.Join(" ", source.Polygon)}");
}
```

The native PdfPig `TextBlock` is available from `source.GetRawRepresentation()`.

## Configuration

All constructor parameters are optional:

| Parameter | Default | Purpose |
| --- | --- | --- |
| `pageSegmenter` | `DefaultPageSegmenter.Instance` | PdfPig `IPageSegmenter` that groups words into blocks. |
| `wordExtractor` | PdfPig default | PdfPig `IWordExtractor` that groups letters into words. |
| `roleResolver` | none | `Func<TextBlock, string?>` that sets each block's `Role`, such as `"heading"`. |

## Limitations

- Accepts `application/pdf` only.
- Scanned PDFs need OCR. Fall back to an OCR provider with
  [middleware](https://github.com/CommunityToolkit/AI/blob/main/DocumentExtraction/README.md#add-middleware).
- Doesn't detect tables or images. You get text blocks.
- Reads the whole file into memory. Set your own size limit.

## Additional information

- [Choosing a provider and working with results](https://github.com/CommunityToolkit/AI/blob/main/DocumentExtraction/README.md)
- [PdfPig documentation](https://github.com/UglyToad/PdfPig/wiki)

## Feedback & contributing

[Report issues](https://github.com/CommunityToolkit/AI/issues) on GitHub. MIT license.
