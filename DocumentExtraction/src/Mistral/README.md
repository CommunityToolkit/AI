# CommunityToolkit.DocumentExtraction.Mistral

Extracts page text, tables and images from PDFs and images using
[Mistral OCR](https://docs.mistral.ai/studio/document-processing/basic_ocr), from the Mistral API or
a model deployed in Microsoft Foundry. Your document is sent to the service and billed per page.

It returns the same `ExtractionDocument` as every
[DocumentExtraction provider](https://github.com/CommunityToolkit/AI/blob/main/DocumentExtraction/README.md),
so the code that reads the result doesn't depend on Mistral.

## Getting started

### Install

```shell
dotnet add package CommunityToolkit.DocumentExtraction.Mistral --prerelease
dotnet add package Azure.Identity # only for Microsoft Foundry with Entra ID
```

These APIs are experimental. Opt in from your project file
([details](https://github.com/CommunityToolkit/AI/blob/main/DocumentExtraction/README.md#experimental-api-diagnostics)):

```xml
<NoWarn>$(NoWarn);CTDE0001;MEDE0001;EXTEXP0019</NoWarn>
```

### Choose an endpoint

The client calls `OcrEndpoint` **exactly as given** and doesn't add a path.

| Host | `OcrEndpoint` | Auth | Model |
| --- | --- | --- | --- |
| Mistral API | `https://api.mistral.ai/v1/ocr` | API key | `mistral-ocr-latest` |
| Microsoft Foundry | The complete OCR URI from your deployment | `TokenCredential`, or an API key if the endpoint allows keys | Your deployed model, for example `mistral-ocr-4-0` |

### Example usage: Mistral API

```csharp
using CommunityToolkit.DocumentExtraction.Mistral;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DocumentExtraction;
using Microsoft.Extensions.Documents;

using var extractor = new MistralDocumentExtractionClient(
    new MistralDocumentExtractionClientOptions
    {
        OcrEndpoint = new Uri("https://api.mistral.ai/v1/ocr"),
        DefaultModel = "mistral-ocr-latest",
    },
    Environment.GetEnvironmentVariable("MISTRAL_API_KEY")!);

using var input = File.OpenRead("invoice.pdf");
ExtractionDocument document = await extractor.ExtractAsync(input, "invoice.pdf", "application/pdf");

foreach (var element in document.EnumerateContent())
{
    if (element.Content is TextContent text)
    {
        Console.WriteLine(text.Text);
    }
}
```

### Example usage: Microsoft Foundry

```csharp
using Azure.Identity;

using var extractor = new MistralDocumentExtractionClient(
    new MistralDocumentExtractionClientOptions
    {
        OcrEndpoint = new Uri(Environment.GetEnvironmentVariable("AZURE_MISTRAL_OCR_URI")!),
        DefaultModel = "mistral-ocr-4-0",
    },
    new DefaultAzureCredential());
```

Your identity needs access to the Foundry resource. If you only have the resource's base endpoint,
`new MistralDocumentExtractionClient(baseEndpoint, credential)` appends `/providers/mistral/azure/ocr`
and uses `mistral-ocr-4-0`.

## Configuration

`MistralDocumentExtractionClientOptions`:

| Option | Default | Purpose |
| --- | --- | --- |
| `OcrEndpoint` | required | Complete OCR operation URI. |
| `DefaultModel` | required | Model or deployment name sent with each request. |
| `TokenScope` | `https://cognitiveservices.azure.com/.default` | Entra token scope, used with a `TokenCredential`. |
| `IncludeImages` | `false` | Return extracted images as `DataContent`. |

Per-request `DocumentExtractionOptions`:

| Option | Type | Purpose |
| --- | --- | --- |
| `ExtractorName` | `string` | Model for this request. |
| `AdditionalProperties["includeImages"]` | `bool` | Return extracted images. |
| `AdditionalProperties["imageLimit"]` | `int` | Maximum images to return. |
| `AdditionalProperties["imageMinSize"]` | `int` | Minimum image width and height, in pixels. |

Other additional properties throw. To pass your own `HttpClient`, use the constructor overloads that accept one.

## Images

Send images with their real media type, and ask for extracted images per request:

```csharp
var options = new DocumentExtractionOptions();
options.AdditionalProperties["includeImages"] = true;

using var scan = File.OpenRead("scan.png");
document = await extractor.ExtractAsync(scan, "scan.png", "image/png", options);

foreach (var image in document.EnumerateContent().OfType<ExtractionDocumentImageElement>())
{
    Console.WriteLine($"{(image.Content as DataContent)?.MediaType}");
}
```

The native response is available as a `JsonElement` in `document.RawRepresentation`.

## Limitations

- Tables come back as Markdown or HTML in the table element's `Content`, not as a cell grid.
- HTTP 503 is retried, up to 5 attempts in total. Other failures throw `HttpRequestException`.
  For 401, 403 or 404, check the endpoint URI, the auth type and `TokenScope`.
- Reads the whole file into memory and sends it as base64. Check your host's file and page limits.

## Additional information

- [Choosing a provider and working with results](https://github.com/CommunityToolkit/AI/blob/main/DocumentExtraction/README.md)
- [Mistral OCR API reference](https://docs.mistral.ai/api/endpoint/ocr)
- [Mistral models in Microsoft Foundry](https://learn.microsoft.com/azure/foundry/foundry-models/concepts/models-sold-directly-by-azure#mistral-models-sold-by-azure)

## Feedback & contributing

[Report issues](https://github.com/CommunityToolkit/AI/issues) on GitHub. MIT license.
