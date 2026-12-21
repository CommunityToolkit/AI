// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

/// <summary>
/// Batch of tokenized text pairs for ONNX cross-encoder inference.
/// </summary>
internal sealed class TokenizedBatch
{
    public long[][] TokenIds { get; }
    public long[][] AttentionMasks { get; }
    public long[][] TokenTypeIds { get; }
    public int SequenceLength { get; }
    public int Count => TokenIds.Length;

    public TokenizedBatch(long[][] tokenIds, long[][] attentionMasks, long[][] tokenTypeIds, int sequenceLength)
    {
        TokenIds = tokenIds;
        AttentionMasks = attentionMasks;
        TokenTypeIds = tokenTypeIds;
        SequenceLength = sequenceLength;
    }
}

/// <summary>How transformers pads a batch: with the id of the padding token, on the left or on the right.</summary>
internal sealed record Padding(int Id, bool Left);

/// <summary>
/// Tokenizes query-document pairs for cross-encoder models, as the pair template of the tokenizer says, for example
/// [CLS] query [SEP] document [SEP], with its token type ids.
/// </summary>
internal sealed class TextPairTokenizer
{
    private readonly TextEncoder _encoder;
    private readonly PairTemplate _template;
    private readonly int _maxTokenLength;
    private readonly Padding? _padding;

    public TextPairTokenizer(TextEncoder encoder, PairTemplate template, int maxTokenLength, Padding? padding)
    {
        _encoder = encoder ?? throw new ArgumentNullException(nameof(encoder));
        _template = template ?? throw new ArgumentNullException(nameof(template));
        _maxTokenLength = maxTokenLength;
        _padding = padding;
    }

    /// <summary>The ids of a text alone, without special tokens.</summary>
    public IReadOnlyList<int> Encode(string text) => _encoder.Encode(text);

    /// <summary>
    /// Tokenizes a batch of query-document pairs for cross-encoder scoring.
    /// </summary>
    /// <remarks>
    /// The pairs are padded to the longest pair of the batch, not to the maximum token length, so a batch of one pair
    /// has no padding. They are padded as transformers pads them, with the padding token of the tokenizer and on its
    /// side; a batch of more pairs needs a padding token.
    /// </remarks>
    public TokenizedBatch TokenizePairs(IReadOnlyList<string> queries, IReadOnlyList<string> documents)
    {
        if (queries.Count != documents.Count)
            throw new ArgumentException("queries and documents must have the same length.");

        int batchSize = queries.Count;
        if (batchSize > 1 && _padding is null)
            throw new NotSupportedException(
                "The tokenizer has no padding token, or a padding side that transformers refuses, so it cannot pad a batch of pairs as transformers does: set BatchSize to 1, or set pad_token and padding_side in tokenizer_config.json.");

        var pairs = new (List<int> Ids, List<int> TypeIds)[batchSize];
        for (int i = 0; i < batchSize; i++)
            pairs[i] = TokenizeSinglePair(queries[i], documents[i]);

        int sequenceLength = batchSize == 0 ? 0 : pairs.Max(p => p.Ids.Count);
        var allTokenIds = new long[batchSize][];
        var allAttentionMasks = new long[batchSize][];
        var allTokenTypeIds = new long[batchSize][];

        for (int i = 0; i < batchSize; i++)
        {
            var tokenIds = new long[sequenceLength];
            var attentionMask = new long[sequenceLength];
            var tokenTypeIds = new long[sequenceLength];
            var (ids, typeIds) = pairs[i];

            // The padding goes before the pair on the left side, after it on the right one, with the token type id 0.
            int padding = sequenceLength - ids.Count;
            int start = _padding is { Left: true } ? padding : 0;
            for (int s = 0; s < ids.Count; s++)
            {
                tokenIds[start + s] = ids[s];
                attentionMask[start + s] = 1;
                tokenTypeIds[start + s] = typeIds[s];
            }

            for (int s = 0; s < padding; s++)
                tokenIds[start == 0 ? ids.Count + s : s] = _padding!.Id;

            allTokenIds[i] = tokenIds;
            allAttentionMasks[i] = attentionMask;
            allTokenTypeIds[i] = tokenTypeIds;
        }

        return new TokenizedBatch(allTokenIds, allAttentionMasks, allTokenTypeIds, sequenceLength);
    }

    private (List<int> Ids, List<int> TypeIds) TokenizeSinglePair(string textA, string textB)
    {
        var encodedA = _encoder.Encode(textA);
        var encodedB = _encoder.Encode(textB);

        // When the pair is too long, the end of the longer text goes first, as the "longest_first"
        // truncation of Hugging Face tokenizers: the special tokens stay, and a long query does not push
        // the passage out. When both texts are longer than half of the room, the text that was
        // shorter keeps half of it, rounded down, and the other one the rest.
        int budget = Math.Max(0, _maxTokenLength - _template.SpecialTokenCount);
        int lengthA = encodedA.Count;
        int lengthB = encodedB.Count;
        if (lengthA + lengthB > budget)
        {
            bool aIsLonger = lengthA > lengthB;
            int shorter = aIsLonger ? lengthB : lengthA;
            int longer = shorter > budget ? shorter : Math.Max(shorter, budget - shorter);
            if (shorter + longer > budget)
            {
                shorter = budget / 2;
                longer = shorter + (budget % 2);
            }

            lengthA = Math.Min(lengthA, aIsLonger ? longer : shorter);
            lengthB = Math.Min(lengthB, aIsLonger ? shorter : longer);
        }

        var ids = new List<int>(_maxTokenLength);
        var typeIds = new List<int>(_maxTokenLength);
        foreach (var part in _template.Parts)
        {
            if (part.Ids != null)
            {
                foreach (int id in part.Ids)
                {
                    ids.Add(id);
                    typeIds.Add(part.TypeId);
                }

                continue;
            }

            var (encoded, length) = part.Sequence == 'A' ? (encodedA, lengthA) : (encodedB, lengthB);
            for (int j = 0; j < length; j++)
            {
                ids.Add(encoded[j]);
                typeIds.Add(part.TypeId);
            }
        }

        return (ids, typeIds);
    }
}
