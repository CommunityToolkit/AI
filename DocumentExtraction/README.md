# Document extraction

Turn PDFs and images into text, tables, figures and page locations with one API.
Write your code once against `DocumentExtractionClient`, then pick the provider:
a local PDF parser, a vision model or a cloud OCR service. Every provider returns
the same `ExtractionDocument`.

## Choose a provider

| Package | Runs | Good for |
| --- | --- | --- |
| [PdfPig](src/PdfPig/README.md) | Locally, in process | PDFs with a text layer. No OCR. |
| [AzureDocumentIntelligence](src/AzureDocumentIntelligence/README.md) | Azure | OCR, layout, tables and page coordinates |
| [AzureContentUnderstanding](src/AzureContentUnderstanding/README.md) | Azure | Layout and tables, with analyzers you can customize |
| [Mistral](src/Mistral/README.md) | Mistral API or Microsoft Foundry | Fast OCR to Markdown |
| [VisionLanguageModel](src/VisionLanguageModel/README.md) | Any vision `IChatClient`, local or hosted | Scans and images, when you can review the output |

Package IDs start with `CommunityToolkit.DocumentExtraction.`. Cloud providers send
your document to the service and bill per page.

## Get started

```shell
dotnet add package CommunityToolkit.DocumentExtraction.PdfPig --prerelease
```

```csharp
using CommunityToolkit.DocumentExtraction.PdfPig;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DocumentExtraction;
using Microsoft.Extensions.Documents;

using DocumentExtractionClient extractor = new PdfPigDocumentExtractionClient();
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

To switch providers, change only the line that creates `extractor`. Each provider
README shows its setup. Creating a client makes no network calls, and clients you
pass in (SDK, HTTP or chat clients) stay open when the extractor is disposed.

## Experimental API diagnostics

These packages are previews. Their APIs report experimental diagnostics that fail
the build until you opt in: `CTDE0001` for the Toolkit providers, `MEDE0001` and
`EXTEXP0019` for the underlying `Microsoft.Extensions` abstractions.

```xml
<PropertyGroup>
  <NoWarn>$(NoWarn);CTDE0001;MEDE0001;EXTEXP0019</NoWarn>
</PropertyGroup>
```

To opt in for less than the whole project, use `#pragma warning disable CTDE0001` around the code instead.

## Work with the result

| Element | What you get |
| --- | --- |
| `ExtractionDocumentTextElement` | `TextContent` plus an optional `Role` (for example `"heading"`) and `HeadingLevel`. |
| `ExtractionDocumentTableElement` | `Cells`: a grid with `RowCount`, `ColumnCount` and a `[row, column]` indexer. |
| `ExtractionDocumentImageElement` | Image bytes as `DataContent`, when the provider downloads them. |
| `Sources` (any element) | Page number and, when the provider knows it, a polygon on that page. |
| `RawRepresentation` | The provider's native response. |

`EnumerateContent()` yields text, table and image elements, but it doesn't enter
table cells. Walk tables yourself:

```csharp
foreach (var table in document.EnumerateContent().OfType<ExtractionDocumentTableElement>())
{
    Console.WriteLine($"Table: {table.Cells.RowCount} x {table.Cells.ColumnCount}");
    foreach (var cell in table.Cells)
    {
        if (cell is null) continue; // empty, or covered by a merged cell

        string text = cell.Content?.Content is TextContent t ? t.Text : "";
        string span = cell.RowSpan > 1 || cell.ColumnSpan > 1 ? $" spans {cell.RowSpan}x{cell.ColumnSpan}" : "";
        Console.WriteLine($"  [{cell.RowIndex},{cell.ColumnIndex}]{span} {text}");
    }
}
```

A merged cell appears once, at its top-left position. Mistral and free-form vision
results keep tables as Markdown in the table's `Content` instead of a cell grid.
Providers differ in what they return, so check for data rather than assume it.

## Add middleware

Wrap any provider with logging or your own behavior. Install the middleware package:

```shell
dotnet add package Microsoft.Extensions.DocumentExtraction --prerelease
```

This pipeline reads PDFs locally with PdfPig and sends scans, which have no text
layer, to an OCR provider:

```csharp
DocumentExtractionClient documents = new DocumentExtractionClientBuilder(new PdfPigDocumentExtractionClient())
    .UseLogging(loggerFactory)
    .Use(inner => new ScannedPdfFallback(inner, ocrExtractor))
    .Build();

sealed class ScannedPdfFallback(DocumentExtractionClient inner, DocumentExtractionClient ocr)
    : DelegatingDocumentExtractionClient(inner)
{
    public override async Task<ExtractionDocument> ExtractAsync(Stream stream, string identifier, string mediaType,
        DocumentExtractionOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var buffer = new MemoryStream(); // read the input twice
        await stream.CopyToAsync(buffer, cancellationToken);
        buffer.Position = 0;

        var document = await base.ExtractAsync(buffer, identifier, mediaType, options, cancellationToken);
        int characters = document.EnumerateContent().Sum(e => e.Content is TextContent t ? t.Text.Trim().Length : 0);
        if (characters > 100) return document;

        buffer.Position = 0;
        return await ocr.ExtractAsync(buffer, identifier, mediaType, options, cancellationToken);
    }
}
```

The first middleware you add is the outermost. With dependency injection, use
`services.AddDocumentExtractionClient(...)` or `AddKeyedDocumentExtractionClient(...)`
and chain the same `.UseLogging()` and `.Use(...)` calls.

## Agent skills

Each package includes an agent skill at `skills/ctk-document-extraction-<provider>/SKILL.md`
that teaches a coding agent to set up that provider. To copy the skills for the packages
your project references directly, use the
[`dotnet-package-skills` tool](https://github.com/NuGet/Client.Tools/blob/main/designs/dotnet-package-skills.md):

```shell
dotnet-package-skills install --source path/to/MyApp.csproj
```

## Feedback and license

[Report issues or request features](https://github.com/CommunityToolkit/AI/issues). Don't include
credentials or sensitive document content.

PDF segmentation and geometry mapping include contributions by
[@luisquintanilla](https://github.com/luisquintanilla).
Licensed under the [MIT license](https://github.com/CommunityToolkit/AI/blob/main/LICENSE).
