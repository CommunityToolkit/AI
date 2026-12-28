# Data retrieval

Retrieval pipelines for RAG applications in .NET. A pipeline runs query processors, searches a
[Microsoft.Extensions.VectorData](https://www.nuget.org/packages/Microsoft.Extensions.VectorData.Abstractions)
collection, and runs result processors that re-rank, check or limit the results.

## Where these packages come from, and where parts of them should go

The abstractions and the pipeline were proposed for `Microsoft.Extensions.DataRetrieval` in
[dotnet/extensions#7507](https://github.com/dotnet/extensions/issues/7507), with an implementation in
[dotnet/extensions#7508](https://github.com/dotnet/extensions/pull/7508). The processors and the ONNX
re-ranker that build on them come from [#11](https://github.com/CommunityToolkit/AI/pull/11). They are
incubated here, with the history of their commits, until the abstractions have a home in
dotnet/extensions.

| Package | Content | Should move to |
| --- | --- | --- |
| `CommunityToolkit.DataRetrieval.Abstractions` | `RetrievalQuery`, `RetrievalChunk`, `RetrievalResults`, `RetrievalQueryProcessor`, `RetrievalResultProcessor`, `IReranker`, `IRetriever` | `Microsoft.Extensions.DataRetrieval.Abstractions` |
| `CommunityToolkit.DataRetrieval` | `RetrievalPipeline`, `RetrievalPipelineOptions`, `RetrievalSearchOptions<TRecord>`, `VectorStoreRetriever<TKey, TRecord>`, `AsRetriever` | `Microsoft.Extensions.DataRetrieval` |
| `CommunityToolkit.DataRetrieval` | The processors (`MultiQueryExpander`, `HydeQueryTransformer`, `AdaptiveRouter`, `TreeSearchRetriever`, `LlmReranker`, `CragValidator`, `RerankingProcessor`, `PerSourceLimiter`), `SelfRagOrchestrator`, `SpeculativeRagOrchestrator`, `HybridRetriever`, `RetrievalPipelineBuilder` and `AddRetrievalPipeline` | Stays here |
| `CommunityToolkit.DataRetrieval.OnnxReranker` | `CrossEncoderReranker` | Stays here |

When the abstractions and the pipeline ship in `Microsoft.Extensions.DataRetrieval`, the types that
stay here will build on them, and the incubated ones will be deprecated.

## Experimental API diagnostics

All `CommunityToolkit.DataRetrieval.*` assemblies are marked experimental with **`CTDR0001`**: their
APIs may change or be removed without the compatibility guarantees of a stable release. Opt in
where you use them:

```csharp
#pragma warning disable CTDR0001 // Opt into the experimental data retrieval APIs.
using var pipeline = new RetrievalPipeline();
#pragma warning restore CTDR0001
```

or add `CTDR0001` to the `NoWarn` of the project.

## Install

```shell
dotnet add package CommunityToolkit.DataRetrieval --prerelease
dotnet add package CommunityToolkit.DataRetrieval.OnnxReranker --prerelease
```

The packages target .NET Standard 2.0 and .NET 10. A library that only implements a processor, a
re-ranker or a retriever needs only `CommunityToolkit.DataRetrieval.Abstractions`.

## Retrieve

```csharp
using var pipeline = new RetrievalPipeline();
pipeline.QueryProcessors.Add(new MultiQueryExpander(chatClient));
pipeline.ResultProcessors.Add(new RerankingProcessor(reranker) { Mode = RerankingMode.Fuse, MaxResults = 5 });

RetrievalResults results = await pipeline.ProcessAsync(
    collection,
    "How do I reset my password?",
    top: 20,
    contentSelector: record => record.Text,
    searchOptions: new RetrievalSearchOptions<Passage> { UseHybridSearch = true, Filter = record => record.Kind == "doc" });
```

- Each query variant is searched on its own, and the results of the variants are merged by
  reciprocal rank fusion of their ranks.
- `Filter` is applied by the collection. Two calls with different filters, for example source files
  first and then everything, keep one kind of record from pushing another out of the results.
- With `UseHybridSearch`, a collection that implements `IKeywordHybridSearchable<TRecord>` is searched
  with keywords and vectors; other collections are searched by vector. The keywords are the words of
  the query variant, or what `KeywordSelector` returns: collections use them in different ways, and
  the PostgreSQL provider matches a record only when it has all of them.
- `pipeline.AsRetriever(collection, contentSelector, searchOptions)` gives an `IRetriever` for
  dependency injection.

## Re-rank

`RetrievalChunk.Score` is the score of the search and `RetrievalChunk.RerankScore` the score of the
re-ranker, as `@search.score` and `@search.rerankerScore` in Azure AI Search, so a pipeline can use
both. After re-ranking, a filter or a sort on `Score` still uses the score of the search.
`RerankingProcessor` re-ranks the first `MaxCandidates` results (20) with any `IReranker` and keeps
`MaxResults` (5):

- `RerankingMode.Replace` orders them by the score of the re-ranker;
- `RerankingMode.Fuse` orders them by reciprocal rank fusion of the order of the search and the order
  of the re-ranker. On documentation pages, fusing the two orders can put the right page first more
  often than the order of the re-ranker alone; on source code, the order of the search can be better.

`LlmReranker` re-ranks with a chat model instead.

### A local cross-encoder

`CrossEncoderReranker` scores each query and passage pair with an ONNX cross-encoder, without calls
to a service:

```csharp
using var reranker = new CrossEncoderReranker(new CrossEncoderRerankerOptions
{
    ModelPath = "models/rerank-mini-32m/onnx/model_int8.onnx",
    TokenizerPath = "models/rerank-mini-32m",
});
```

- The package references `Microsoft.ML.OnnxRuntime.Managed`. The application references the native
  runtime it wants, for example `Microsoft.ML.OnnxRuntime` for the CPU.
- On .NET Framework, build the application for x64: with AnyCPU, the native runtime of
  `Microsoft.ML.OnnxRuntime` is not copied next to it, and Windows can load the older
  `onnxruntime.dll` of its System32 folder instead.
- `TokenizerPath` is the folder of the model, with a `tokenizer_config.json`, or a vocabulary file.
  `tokenizer.json` is read first, as Hugging Face tokenizers reads it; a part of it that the reranker does not
  reproduce exactly is refused. Without it, BERT (`vocab.txt`) and byte-level BPE (`vocab.json` and `merges.txt`)
  files are read. SentencePiece models, such as the BGE re-rankers, need their `tokenizer.json`:
  `AutoTokenizer.from_pretrained(folder).save_pretrained(folder)` writes it.
- The tokenizer reads the characters with the Unicode data of Hugging Face tokenizers, not with that of .NET, so
  the ids are the same on every runtime, in the invariant globalization mode too.
- `RerankScore` is a sigmoid of the logit of the model, between 0 and 1; with `ApplySigmoid = false`
  it is the raw logit of the model.
- A pair longer than `MaxTokenLength` (512) loses tokens from its longer text first; the separators
  stay.
- `BatchSize` is 1: with a quantized model, the padding of a batch changes the scores of the shorter
  pairs. A larger batch can be faster with a full-precision model on a GPU; the passages are then
  batched by length, as in sentence-transformers.
- Check the license of the model and of its training data: some cross-encoders are trained on
  MS MARCO, whose terms allow non-commercial research only. The tests use
  [christianengel/rerank-mini-32m](https://huggingface.co/christianengel/rerank-mini-32m)
  (Apache 2.0, English).

## Fuse several searches

`HybridRetriever` runs several retrievers and merges their results by reciprocal rank fusion: each
retriever adds `weight / (k + rank)` to a chunk, with `k` = 60 as in the original paper, the rank
starting at 1, and `Weights` (1 by default). The fused score goes in `Score`; it is at most about
1/61 per retriever, so a threshold meant for a similarity does not apply to it. `HybridRetriever`
fuses searches that one collection cannot run together, for example a keyword search over a local
full-text index, written as an `IRetriever`, with the vector search of a collection:

```csharp
IRetriever retriever = new HybridRetriever(keywordRetriever, pipeline.AsRetriever(collection, record => record.Text))
{
    CandidatesPerRetriever = 50,
};

RetrievalResults results = await retriever.RetrieveAsync("How do I reset my password?", top: 20);
results = await new RerankingProcessor(reranker) { Mode = RerankingMode.Fuse }
    .ProcessAsync(results, new RetrievalQuery("How do I reset my password?"));
```

## One source at a time

A long document split into many chunks can fill the results by itself. `PerSourceLimiter` keeps at
most `MaxPerSource` chunks (2) from the same source:

```csharp
pipeline.ResultProcessors.Add(new PerSourceLimiter(chunk => chunk.Record["Path"] as string));
```

## Building and testing

```shell
dotnet test DataRetrieval/DataRetrieval.slnf
```

The tests of `CrossEncoderReranker` download christianengel/rerank-mini-32m (the int8 ONNX model and
its tokenizer, about 95 MB) from Hugging Face at a fixed revision and check their SHA-256. Set
`DATARETRIEVAL_MODELS` to keep them in a folder of your choice.

## Feedback and license

Feedback and contributions are welcome in [this repository](https://github.com/CommunityToolkit/AI),
and on the abstractions in [dotnet/extensions#7507](https://github.com/dotnet/extensions/issues/7507).
The packages are licensed under the MIT license.
