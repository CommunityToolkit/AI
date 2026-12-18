# CommunityToolkit.DocumentExtraction.AzureDocumentIntelligence

Extracts text, tables, figures and page coordinates from documents, including scans, using
[Azure Document Intelligence](https://learn.microsoft.com/azure/ai-services/document-intelligence/).
Your document is uploaded to your Azure resource and billed per page.

It returns the same `ExtractionDocument` as every
[DocumentExtraction provider](https://github.com/CommunityToolkit/AI/blob/main/DocumentExtraction/README.md),
so the code that reads the result doesn't depend on the Azure SDK.

## Getting started

### Prerequisites

- A Document Intelligence resource with a
  [custom subdomain endpoint](https://github.com/Azure/azure-sdk-for-net/blob/Azure.AI.DocumentIntelligence_1.0.0/sdk/documentintelligence/Azure.AI.DocumentIntelligence/README.md#authenticate-the-client),
  which Microsoft Entra ID sign-in requires.
- The **Cognitive Services User** role on that resource for your identity.
- The resource endpoint, for example in `AZURE_DOCUMENT_INTELLIGENCE_ENDPOINT`.

### Install

```shell
dotnet add package CommunityToolkit.DocumentExtraction.AzureDocumentIntelligence --prerelease
dotnet add package Azure.Identity
```

These APIs are experimental. Opt in from your project file
([details](https://github.com/CommunityToolkit/AI/blob/main/DocumentExtraction/README.md#experimental-api-diagnostics)):

```xml
<NoWarn>$(NoWarn);CTDE0001;MEDE0001;EXTEXP0019</NoWarn>
```

### Example usage

```csharp
using Azure.AI.DocumentIntelligence;
using Azure.Identity;
using CommunityToolkit.DocumentExtraction.AzureDocumentIntelligence;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DocumentExtraction;
using Microsoft.Extensions.Documents;

var endpoint = new Uri(Environment.GetEnvironmentVariable("AZURE_DOCUMENT_INTELLIGENCE_ENDPOINT")!);

using var extractor = new DocumentIntelligenceClient(endpoint, new DefaultAzureCredential())
    .AsDocumentExtractionClient(new() { DefaultModel = "prebuilt-layout" });

using var input = File.OpenRead("invoice.pdf");
ExtractionDocument document = await extractor.ExtractAsync(input, "invoice.pdf", "application/pdf");

foreach (var text in document.EnumerateContent().OfType<ExtractionDocumentTextElement>())
{
    Console.WriteLine($"p{text.Sources.FirstOrDefault()?.Page.PageNumber}: {((TextContent)text.Content!).Text}");
}
```

Sign in with `az login` for local development, or use a managed identity in Azure.

## Configuration

Client options (`DocumentIntelligenceExtractionOptions`):

| Option | Default | Purpose |
| --- | --- | --- |
| `DefaultModel` | `prebuilt-layout` | Model ID, prebuilt or custom. |
| `IncludeImages` | `false` | Download figure images as `DataContent`. Adds a request per figure. |

Per-request options (`DocumentExtractionOptions`):

| Option | Type | Purpose |
| --- | --- | --- |
| `ExtractorName` | `string` | Model ID for this request. |
| `AdditionalProperties["pages"]` | `string` | Pages to analyze, for example `"1-3,5"`. |
| `AdditionalProperties["locale"]` | `string` | Locale hint, for example `"en-US"`. |
| `AdditionalProperties["features"]` | `IEnumerable<string>` | Add-ons: `ocrHighResolution`, `languages`, `barcodes`, `formulas`, `keyValuePairs`, `fontStyling`, `queryFields`. Some cost more. |

Other additional properties throw before any request is sent. For retries and transport settings,
configure the `DocumentIntelligenceClient` you pass in.

```csharp
var options = new DocumentExtractionOptions();
options.AdditionalProperties["pages"] = "1-2";
options.AdditionalProperties["features"] = new[] { "languages" };

using var firstPages = File.OpenRead("invoice.pdf");
document = await extractor.ExtractAsync(firstPages, "invoice.pdf", "application/pdf", options);
```

## Figures and the native result

With `IncludeImages = true`, figures carry their image bytes. Fields that aren't mapped to
`ExtractionDocument`, such as custom-model fields, are on the SDK result:

```csharp
foreach (var figure in document.EnumerateContent().OfType<ExtractionDocumentImageElement>())
{
    Console.WriteLine($"{figure.AlternativeText}: {(figure.Content as DataContent)?.Data.Length ?? 0} bytes");
}

if (document.RawRepresentation is AnalyzeResult result)
{
    Console.WriteLine($"Model: {result.ModelId}");
}
```

## Limitations

- Not every custom-model field is mapped. Read them from `AnalyzeResult`.
- Reads the whole file into memory. Set your own size limit.
- On `RequestFailedException`, check the endpoint, role assignment, model ID and feature support.

## Additional information

- [Choosing a provider and working with results](https://github.com/CommunityToolkit/AI/blob/main/DocumentExtraction/README.md)
- [Layout model](https://learn.microsoft.com/azure/ai-services/document-intelligence/prebuilt/layout)
- [Azure.AI.DocumentIntelligence SDK](https://github.com/Azure/azure-sdk-for-net/blob/Azure.AI.DocumentIntelligence_1.0.0/sdk/documentintelligence/Azure.AI.DocumentIntelligence/README.md)

## Feedback & contributing

[Report issues](https://github.com/CommunityToolkit/AI/issues) on GitHub. MIT license.
