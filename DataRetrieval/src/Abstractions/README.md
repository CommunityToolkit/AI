# CommunityToolkit.DataRetrieval.Abstractions

Abstractions for retrieval pipelines in RAG applications: `RetrievalQuery`, `RetrievalChunk`,
`RetrievalResults`, the base classes of query and result processors, `IReranker` and `IRetriever`.

They were proposed for `Microsoft.Extensions.DataRetrieval.Abstractions` in
[dotnet/extensions#7507](https://github.com/dotnet/extensions/issues/7507) and are incubated in the
AI Community Toolkit until they have a home in dotnet/extensions. A library that implements a
processor, a re-ranker or a retriever needs only this package; applications use
[CommunityToolkit.DataRetrieval](https://www.nuget.org/packages/CommunityToolkit.DataRetrieval).

## Install

```shell
dotnet add package CommunityToolkit.DataRetrieval.Abstractions --prerelease
```

The APIs are experimental and emit `CTDR0001`; see the
[data retrieval guide](https://github.com/CommunityToolkit/AI/blob/main/DataRetrieval/README.md#experimental-api-diagnostics).
The package targets .NET Standard 2.0 and .NET 10.

## Feedback and license

Feedback and contributions are welcome in [the AI Community Toolkit repository](https://github.com/CommunityToolkit/AI).
The package is licensed under the MIT license.
