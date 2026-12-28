[<img src="https://raw.githubusercontent.com/dotnet-foundation/swag/master/logo/dotnetfoundation_v4.svg" alt=".NET Foundation" width=100>](https://dotnetfoundation.org)

# AI Community Toolkit

The AI Community Toolkit is a collection of .NET providers, integrations and extensions for developing AI applications with .NET.

## 📖 Documentation

Please take a look at the [Microsoft.Extensions.VectorData documentation](https://learn.microsoft.com/en-us/dotnet/ai/vector-stores/overview) on Microsoft Learn.

The providers are also listed among the [.NET community projects](https://learn.microsoft.com/en-us/agent-framework/integrations/community-projects#context-providers) of Microsoft Agent Framework on Microsoft Learn.

## 📦 NuGet Packages

The following NuGet packages have been published:

| Package | Version | Downloads |
|---------|---------|-----------|
| [CommunityToolkit.VectorData.AzureAISearch] | ![AzureAISearch Version][v-azureaisearch] | ![AzureAISearch Downloads][d-azureaisearch] |
| [CommunityToolkit.VectorData.AzureCosmosDB] | ![AzureCosmosDB Version][v-azurecosmosdb] | ![AzureCosmosDB Downloads][d-azurecosmosdb] |
| [CommunityToolkit.VectorData.AzureDocumentDB] | ![AzureDocumentDB Version][v-azuredocumentdb] | ![AzureDocumentDB Downloads][d-azuredocumentdb] |
| [CommunityToolkit.VectorData.Chroma] | ![Chroma Version][v-chroma] | ![Chroma Downloads][d-chroma] |
| [CommunityToolkit.VectorData.InMemory] | ![InMemory Version][v-inmemory] | ![InMemory Downloads][d-inmemory] |
| [CommunityToolkit.VectorData.Milvus] | ![Milvus Version][v-milvus] | ![Milvus Downloads][d-milvus] |
| [CommunityToolkit.VectorData.PgVector] | ![PgVector Version][v-pgvector] | ![PgVector Downloads][d-pgvector] |
| [CommunityToolkit.VectorData.Qdrant] | ![Qdrant Version][v-qdrant] | ![Qdrant Downloads][d-qdrant] |
| [CommunityToolkit.VectorData.Redis] | ![Redis Version][v-redis] | ![Redis Downloads][d-redis] |
| [CommunityToolkit.VectorData.SqlServer] | ![SqlServer Version][v-sqlserver] | ![SqlServer Downloads][d-sqlserver] |
| [CommunityToolkit.VectorData.SqliteVec] | ![SqliteVec Version][v-sqlitevec] | ![SqliteVec Downloads][d-sqlitevec] |
| [CommunityToolkit.VectorData.Weaviate] | ![Weaviate Version][v-weaviate] | ![Weaviate Downloads][d-weaviate] |

## Document extraction providers

The [document extraction providers](DocumentExtraction/README.md) extract text,
tables, images and source locations into a common `ExtractionDocument` graph.
Choose lightweight PdfPig for existing PDF text. Local model-driven layout,
rendering and OCR/table inference are deferred to a separate advanced companion;
they are not dependencies of these five providers. Azure
Content Understanding and Document Intelligence provide hosted document analysis;
their native SDK clients expose `AsDocumentExtractionClient()` through the
corresponding Toolkit namespaces.
One Mistral package and `MistralDocumentExtractionClient` support native OCR
through direct Mistral or Microsoft Foundry endpoints, with configurable operation
URI, model and API-key or Entra authentication. Vision Language Model forwards original PDF or
image bytes in one request through an application-supplied `IChatClient`, without
local PDF rendering. Its adapter/API/model must support the requested file format;
image support alone does not establish PDF support. See the provider guide for installation, hosting
requirements and complete examples. These explicitly experimental preview
packages include .NET Standard 2.0 and .NET 10 assets; the component guide
explains `CTDE0001` opt-in and other experimental diagnostics.

## Data retrieval

The [data retrieval packages](DataRetrieval/README.md) build retrieval pipelines for RAG
applications over `Microsoft.Extensions.VectorData` collections: query expansion, hybrid search with
an optional filter, re-ranking with a chat model or a local ONNX cross-encoder, fusion of several
searches and a limit of chunks per source. They incubate the abstractions proposed for
`Microsoft.Extensions.DataRetrieval` in [dotnet/extensions#7507](https://github.com/dotnet/extensions/issues/7507)
until those have a home in dotnet/extensions; the guide lists which types should move there. These
explicitly experimental preview packages include .NET Standard 2.0 and .NET 10 assets.

## Framework support

Packages no longer ship dedicated .NET 8 assets. Most remain compatible
through their .NET Standard assets, subject to dependency requirements. We
recommend .NET 10 or later because .NET 8 and .NET 9 reached end of support on
November 10, 2026. Dedicated .NET Framework assets target 4.7.2 where available.
The SQLite vector provider targets only .NET 10. PgVector does not ship a
.NET Standard asset; it targets .NET 10 and .NET Framework 4.7.2.

## Running Live Tests

The majority of tests in the test suite use [Testcontainers](https://testcontainers.com/) so that conformance tests are run against real servers running inside Docker containers. Docker must be running on your machine for this to work.

Some providers (AzureAISearch, AzureDocumentDB) require a cloud-hosted service and cannot be tested with containers. For those, first create the required cloud service, then configure the required settings (e.g., endpoint and API key) using environment variables or the `testsettings.development.json` file in the relevant test project directory.

> **NOTE**: The `testsettings.development.json` file contains secrets and is git-ignored. It should not be checked in.

## 🚀 Contribution

We welcome community contributions. Check out our [contributing guide](CONTRIBUTING.md) to get started.

## 📄 Code of Conduct

This project has adopted the code of conduct defined by the [Contributor Covenant](https://www.contributor-covenant.org/) to clarify expected behavior in our community.
For more information, see the [Code of Conduct](CODE_OF_CONDUCT.md).

## 🏢 .NET Foundation

This project is supported by the [.NET Foundation](https://dotnetfoundation.org).

## History

The Vector Data connectors in this toolkit were initially part of the [Semantic Kernel](https://github.com/microsoft/semantic-kernel) repository. They were extracted and donated to the AI Community Toolkit to provide a vendor-neutral, community-maintained home for `Microsoft.Extensions.VectorData` providers and integrations across the .NET ecosystem.

<!-- Package links -->
[CommunityToolkit.VectorData.AzureAISearch]: https://www.nuget.org/packages/CommunityToolkit.VectorData.AzureAISearch
[CommunityToolkit.VectorData.AzureCosmosDB]: https://www.nuget.org/packages/CommunityToolkit.VectorData.AzureCosmosDB
[CommunityToolkit.VectorData.AzureDocumentDB]: https://www.nuget.org/packages/CommunityToolkit.VectorData.AzureDocumentDB
[CommunityToolkit.VectorData.Chroma]: https://www.nuget.org/packages/CommunityToolkit.VectorData.Chroma
[CommunityToolkit.VectorData.InMemory]: https://www.nuget.org/packages/CommunityToolkit.VectorData.InMemory
[CommunityToolkit.VectorData.Milvus]: https://www.nuget.org/packages/CommunityToolkit.VectorData.Milvus
[CommunityToolkit.VectorData.PgVector]: https://www.nuget.org/packages/CommunityToolkit.VectorData.PgVector
[CommunityToolkit.VectorData.Qdrant]: https://www.nuget.org/packages/CommunityToolkit.VectorData.Qdrant
[CommunityToolkit.VectorData.Redis]: https://www.nuget.org/packages/CommunityToolkit.VectorData.Redis
[CommunityToolkit.VectorData.SqlServer]: https://www.nuget.org/packages/CommunityToolkit.VectorData.SqlServer
[CommunityToolkit.VectorData.SqliteVec]: https://www.nuget.org/packages/CommunityToolkit.VectorData.SqliteVec
[CommunityToolkit.VectorData.Weaviate]: https://www.nuget.org/packages/CommunityToolkit.VectorData.Weaviate

<!-- Version badges -->
[v-azureaisearch]: https://badgen.net/nuget/v/CommunityToolkit.VectorData.AzureAISearch
[v-azurecosmosdb]: https://badgen.net/nuget/v/CommunityToolkit.VectorData.AzureCosmosDB
[v-azuredocumentdb]: https://badgen.net/nuget/v/CommunityToolkit.VectorData.AzureDocumentDB
[v-chroma]: https://badgen.net/nuget/v/CommunityToolkit.VectorData.Chroma
[v-inmemory]: https://badgen.net/nuget/v/CommunityToolkit.VectorData.InMemory
[v-milvus]: https://badgen.net/nuget/v/CommunityToolkit.VectorData.Milvus
[v-pgvector]: https://badgen.net/nuget/v/CommunityToolkit.VectorData.PgVector
[v-qdrant]: https://badgen.net/nuget/v/CommunityToolkit.VectorData.Qdrant
[v-redis]: https://badgen.net/nuget/v/CommunityToolkit.VectorData.Redis
[v-sqlserver]: https://badgen.net/nuget/v/CommunityToolkit.VectorData.SqlServer
[v-sqlitevec]: https://badgen.net/nuget/v/CommunityToolkit.VectorData.SqliteVec
[v-weaviate]: https://badgen.net/nuget/v/CommunityToolkit.VectorData.Weaviate

<!-- Download badges -->
[d-azureaisearch]: https://badgen.net/nuget/dt/CommunityToolkit.VectorData.AzureAISearch
[d-azurecosmosdb]: https://badgen.net/nuget/dt/CommunityToolkit.VectorData.AzureCosmosDB
[d-azuredocumentdb]: https://badgen.net/nuget/dt/CommunityToolkit.VectorData.AzureDocumentDB
[d-chroma]: https://badgen.net/nuget/dt/CommunityToolkit.VectorData.Chroma
[d-inmemory]: https://badgen.net/nuget/dt/CommunityToolkit.VectorData.InMemory
[d-milvus]: https://badgen.net/nuget/dt/CommunityToolkit.VectorData.Milvus
[d-pgvector]: https://badgen.net/nuget/dt/CommunityToolkit.VectorData.PgVector
[d-qdrant]: https://badgen.net/nuget/dt/CommunityToolkit.VectorData.Qdrant
[d-redis]: https://badgen.net/nuget/dt/CommunityToolkit.VectorData.Redis
[d-sqlserver]: https://badgen.net/nuget/dt/CommunityToolkit.VectorData.SqlServer
[d-sqlitevec]: https://badgen.net/nuget/dt/CommunityToolkit.VectorData.SqliteVec
[d-weaviate]: https://badgen.net/nuget/dt/CommunityToolkit.VectorData.Weaviate
