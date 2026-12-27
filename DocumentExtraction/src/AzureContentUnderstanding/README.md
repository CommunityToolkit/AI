# CommunityToolkit.DocumentExtraction.AzureContentUnderstanding

Extracts text, tables, figures and page layout from documents using
[Azure Content Understanding](https://learn.microsoft.com/azure/ai-services/content-understanding/).
Your document is uploaded to your Azure resource and billed per page.

It returns the same `ExtractionDocument` as every
[DocumentExtraction provider](https://github.com/CommunityToolkit/AI/blob/main/DocumentExtraction/README.md),
so the code that reads the result doesn't depend on the Azure SDK.

## Getting started

### Prerequisites

- A Microsoft Foundry resource in a region that supports Content Understanding, with the
  [model defaults set up](https://github.com/Azure/azure-sdk-for-net/blob/Azure.AI.ContentUnderstanding_1.1.0/sdk/contentunderstanding/Azure.AI.ContentUnderstanding/README.md#prerequisites)
  for the analyzer you use.
- The **Cognitive Services User** role on that resource for your identity.
- The resource endpoint, for example in `AZURE_CONTENT_UNDERSTANDING_ENDPOINT`.

### Install

```shell
dotnet add package CommunityToolkit.DocumentExtraction.AzureContentUnderstanding --prerelease
dotnet add package Azure.Identity
```

These APIs are experimental. Opt in from your project file
([details](https://github.com/CommunityToolkit/AI/blob/main/DocumentExtraction/README.md#experimental-api-diagnostics)):

```xml
<NoWarn>$(NoWarn);CTDE0001;MEDE0001;EXTEXP0019</NoWarn>
```

### Example usage

```csharp
using Azure.AI.ContentUnderstanding;
using Azure.Identity;
using CommunityToolkit.DocumentExtraction.AzureContentUnderstanding;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DocumentExtraction;
using Microsoft.Extensions.Documents;

var endpoint = new Uri(Environment.GetEnvironmentVariable("AZURE_CONTENT_UNDERSTANDING_ENDPOINT")!);

using var extractor = new ContentUnderstandingClient(endpoint, new DefaultAzureCredential())
    .AsDocumentExtractionClient(new() { AnalyzerId = "prebuilt-layout" });

using var input = File.OpenRead("invoice.pdf");
ExtractionDocument document = await extractor.ExtractAsync(input, "invoice.pdf", "application/pdf");

foreach (var text in document.EnumerateContent().OfType<ExtractionDocumentTextElement>())
{
    Console.WriteLine(((TextContent)text.Content!).Text);
}
```

Sign in with `az login` for local development, or use a managed identity in Azure.

> [!IMPORTANT]
> The default analyzer, `prebuilt-document`, returns the whole document as a single Markdown
> text element with no tables. Use `prebuilt-layout`, or your own analyzer, for tables and layout.

## Configuration

| Option | Default | Purpose |
| --- | --- | --- |
| `ContentUnderstandingExtractionOptions.AnalyzerId` | `prebuilt-document` | Analyzer to run. |
| `DocumentExtractionOptions.ExtractorName` | client's `AnalyzerId` | Analyzer for one request. |
| `AdditionalProperties["processingLocation"]` | service default | Where the service processes data, for example `"DataZone"`. |

Other additional properties throw before any request is sent. For retries and transport settings,
configure the `ContentUnderstandingClient` you pass in.

```csharp
var options = new DocumentExtractionOptions { ExtractorName = "my-invoice-analyzer" };
options.AdditionalProperties["processingLocation"] = "DataZone";

using var nextInput = File.OpenRead("invoice.pdf");
document = await extractor.ExtractAsync(nextInput, "invoice.pdf", "application/pdf", options);
```

## Native result

Fields that aren't mapped to `ExtractionDocument` are on the SDK result:

```csharp
if (document.RawRepresentation is AnalysisResult result)
{
    Console.WriteLine($"Contents: {result.Contents.Count}");
}
```

## Limitations

- Documents only. Use the Azure SDK directly for audio and video.
- Figures come back with descriptions, not image bytes.
- Reads the whole file into memory. Set your own size limit.
- On `RequestFailedException`, check the endpoint, role assignment, analyzer ID and model defaults.

## Additional information

- [Choosing a provider and working with results](https://github.com/CommunityToolkit/AI/blob/main/DocumentExtraction/README.md)
- [Content Understanding documentation](https://learn.microsoft.com/azure/ai-services/content-understanding/)
- [Azure.AI.ContentUnderstanding SDK](https://github.com/Azure/azure-sdk-for-net/blob/Azure.AI.ContentUnderstanding_1.1.0/sdk/contentunderstanding/Azure.AI.ContentUnderstanding/README.md)

## Feedback & contributing

[Report issues](https://github.com/CommunityToolkit/AI/issues) on GitHub. MIT license.
