# CommunityToolkit.DataRetrieval

Retrieval pipelines for RAG applications over
[Microsoft.Extensions.VectorData](https://www.nuget.org/packages/Microsoft.Extensions.VectorData.Abstractions)
collections:

- `RetrievalPipeline`: query processors, then the search of the collection (by vector, or hybrid
  where the collection supports it, with an optional filter), then result processors. Query
  variants are merged by reciprocal rank fusion.
- Query processors: `MultiQueryExpander`, `HydeQueryTransformer`, `AdaptiveRouter`, `TreeSearchRetriever`.
- Result processors: `RerankingProcessor` (any `IReranker`, replacing or fusing the order of the
  search), `LlmReranker`, `CragValidator`, `PerSourceLimiter`.
- `HybridRetriever`, which fuses several retrievers, and the `SelfRagOrchestrator` and
  `SpeculativeRagOrchestrator` orchestrators.
- `AddRetrievalPipeline` and `AsRetriever` for dependency injection.

The pipeline was proposed for `Microsoft.Extensions.DataRetrieval` in
[dotnet/extensions#7507](https://github.com/dotnet/extensions/issues/7507) and is incubated here
until it has a home in dotnet/extensions.

## Install

```shell
dotnet add package CommunityToolkit.DataRetrieval --prerelease
```

```csharp
using var pipeline = new RetrievalPipeline();
pipeline.QueryProcessors.Add(new MultiQueryExpander(chatClient));
pipeline.ResultProcessors.Add(new RerankingProcessor(reranker) { Mode = RerankingMode.Fuse });

RetrievalResults results = await pipeline.ProcessAsync(
    collection, "How do I reset my password?", topK: 20, contentSelector: record => record.Text);
```

The [data retrieval guide](https://github.com/CommunityToolkit/AI/blob/main/DataRetrieval/README.md)
has more examples. The APIs are experimental and emit `CTDR0001`. The package targets
.NET Standard 2.0 and .NET 10.

## Feedback and license

Feedback and contributions are welcome in [the AI Community Toolkit repository](https://github.com/CommunityToolkit/AI).
The package is licensed under the MIT license.
