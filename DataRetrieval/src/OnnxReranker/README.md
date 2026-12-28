# CommunityToolkit.DataRetrieval.OnnxReranker

`CrossEncoderReranker` re-ranks retrieval results with a local ONNX cross-encoder, without calls to
an LLM or a hosted service. It implements `IReranker`, and it is also a result processor of a
retrieval pipeline.

## Install

```shell
dotnet add package CommunityToolkit.DataRetrieval.OnnxReranker --prerelease
dotnet add package Microsoft.ML.OnnxRuntime
```

The package references `Microsoft.ML.OnnxRuntime.Managed`; the application references the native
runtime it wants, for example `Microsoft.ML.OnnxRuntime` for the CPU.

```csharp
using var reranker = new CrossEncoderReranker(new CrossEncoderRerankerOptions
{
    ModelPath = "models/rerank-mini-32m/onnx/model_int8.onnx",
    TokenizerPath = "models/rerank-mini-32m",
});

IReadOnlyList<RetrievalChunk> reranked = await reranker.RerankAsync("How do I reset my password?", chunks);
```

- On .NET Framework, build the application for x64: with AnyCPU, the native runtime of
  `Microsoft.ML.OnnxRuntime` is not copied next to it, and Windows can load the older
  `onnxruntime.dll` of its System32 folder instead.
- The score of the cross-encoder goes in `RetrievalChunk.RerankScore`; `RetrievalChunk.Score` keeps
  the score of the search.
- `TokenizerPath` is the folder of the model, with a `tokenizer_config.json`, or a vocabulary file.
  `tokenizer.json` is read first, as Hugging Face tokenizers reads it; a part of it that the reranker does not
  reproduce exactly is refused. Without it, BERT (`vocab.txt`) and byte-level BPE (`vocab.json` and `merges.txt`)
  files are read. SentencePiece models, such as the BGE re-rankers, need their `tokenizer.json`:
  `AutoTokenizer.from_pretrained(folder).save_pretrained(folder)` writes it.
- The tokenizer reads the characters with the Unicode data of Hugging Face tokenizers, not with that of .NET, so
  the ids are the same on every runtime, in the invariant globalization mode too.
- `RerankScore` is a sigmoid of the logit of the model, between 0 and 1; with `ApplySigmoid = false`
  it is the raw logit of the model.
- A pair longer than `MaxTokenLength` (512) loses tokens from its longer text first; the separators stay.
- `BatchSize` is 1: with a quantized model, the padding of a batch changes the scores of the shorter
  pairs. A larger batch can be faster with a full-precision model on a GPU; the passages are then
  batched by length, as in sentence-transformers.
- Check the license of the model and of its training data: some cross-encoders are trained on
  MS MARCO, whose terms allow non-commercial research only.

The APIs are experimental and emit `CTDR0001`; see the
[data retrieval guide](https://github.com/CommunityToolkit/AI/blob/main/DataRetrieval/README.md#experimental-api-diagnostics).
The package targets .NET Standard 2.0 and .NET 10.

## Feedback and license

Feedback and contributions are welcome in [the AI Community Toolkit repository](https://github.com/CommunityToolkit/AI).
The package is licensed under the MIT license.
