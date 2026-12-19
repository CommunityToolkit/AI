// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace CommunityToolkit.DataRetrieval.OnnxReranker;

/// <summary>
/// Configuration for the ONNX cross-encoder reranker.
/// </summary>
public sealed class CrossEncoderRerankerOptions
{
    /// <summary>Path to the ONNX cross-encoder model file (.onnx).</summary>
    public required string ModelPath { get; set; }

    /// <summary>
    /// Path to tokenizer artifacts — either a directory containing tokenizer_config.json
    /// (or tokenizer.json, vocab.txt, etc.) or a direct path to one of those files.
    /// </summary>
    /// <remarks>
    /// tokenizer.json is read as Hugging Face tokenizers reads it, whatever is next to it. A tokenizer.json with a part
    /// that the reranker does not reproduce exactly, such as a normalizer or a pre-tokenizer of another kind, throws
    /// <see cref="NotSupportedException"/>. Without tokenizer.json, a directory is read from vocab.txt as BERT, or from
    /// vocab.json and merges.txt, with the settings and the special tokens of its tokenizer_config.json. A vocab.txt
    /// named alone is read alone; tokenizer_config.json is read with its directory. A SentencePiece model needs
    /// tokenizer.json, which transformers writes with <c>AutoTokenizer.from_pretrained(directory).save_pretrained(directory)</c>;
    /// without it the reranker throws <see cref="NotSupportedException"/>.
    /// </remarks>
    public required string TokenizerPath { get; set; }

    /// <summary>Maximum token length for the combined query + document pair. Default: 512.</summary>
    public int MaxTokenLength { get; set; } = 512;

    /// <summary>Batch size for ONNX inference. Default: 1.</summary>
    /// <remarks>
    /// The pairs of a batch are padded to the longest one. With a quantized model (for example int8),
    /// the padding changes the scores of the shorter pairs, so a passage would get a different score
    /// depending on the other passages. One pair at a time gives every passage the same score in every
    /// call, and on a CPU it is not slower; a larger batch can be faster with a full-precision model
    /// on a GPU. A batch is padded as transformers pads it, with the padding token of the tokenizer and on its side:
    /// without a padding token, a <see cref="BatchSize"/> above 1 throws <see cref="NotSupportedException"/>.
    /// </remarks>
    public int BatchSize { get; set; } = 1;

    /// <summary>
    /// Optional GPU device ID. Null = CPU only.
    /// Requires the consuming application to reference Microsoft.ML.OnnxRuntime.Gpu.
    /// </summary>
    public int? GpuDeviceId { get; set; }

    /// <summary>
    /// If true and GPU initialization fails, fall back to CPU instead of throwing.
    /// Default: false.
    /// </summary>
    public bool FallbackToCpu { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the logit of the model goes through a sigmoid, so that
    /// <see cref="RetrievalChunk.RerankScore"/> is between 0 and 1. Default: <see langword="true"/>.
    /// </summary>
    /// <remarks>
    /// With <see langword="false"/> the score is the raw logit, as raw_scores in Hugging Face
    /// text-embeddings-inference and scale_score = false in Haystack. The order is the same.
    /// </remarks>
    public bool ApplySigmoid { get; set; } = true;

    /// <summary>Maximum number of results to return after reranking. Default: 5.</summary>
    public int MaxResults { get; set; } = 5;

    /// <summary>
    /// Preferred ONNX output tensor names, searched in order.
    /// Default: ["logits", "output"] — appropriate for cross-encoder models.
    /// </summary>
    public string[] PreferredOutputNames { get; set; } = ["logits", "output"];
}
