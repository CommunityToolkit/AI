// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;
using Microsoft.ML.Tokenizers;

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

/// <summary>
/// Tokenizes query-document pairs for cross-encoder models.
/// Produces [CLS] query_tokens [SEP] document_tokens [SEP] with proper token_type_ids.
/// </summary>
internal sealed class TextPairTokenizer
{
    private readonly Tokenizer _tokenizer;
    private readonly int _maxTokenLength;
    private readonly int _bosTokenId;
    private readonly int _sepTokenId;
    private readonly bool _doubleSeparator;
    private readonly NormalizationForm? _normalization;

    public TextPairTokenizer(
        Tokenizer tokenizer, int maxTokenLength, int bosTokenId, int sepTokenId, bool doubleSeparator = false, NormalizationForm? normalization = null)
    {
        _tokenizer = tokenizer ?? throw new ArgumentNullException(nameof(tokenizer));
        _maxTokenLength = maxTokenLength;
        _bosTokenId = bosTokenId;
        _sepTokenId = sepTokenId;
        _doubleSeparator = doubleSeparator;
        _normalization = normalization;
    }

    /// <summary>
    /// Tokenizes a batch of query-document pairs for cross-encoder scoring.
    /// </summary>
    /// <remarks>
    /// The pairs are padded to the longest pair of the batch, not to the maximum token length,
    /// so a batch of one pair has no padding.
    /// </remarks>
    public TokenizedBatch TokenizePairs(IReadOnlyList<string> queries, IReadOnlyList<string> documents)
    {
        if (queries.Count != documents.Count)
            throw new ArgumentException("queries and documents must have the same length.");

        int batchSize = queries.Count;
        var pairs = new (List<int> Ids, int FirstSepIdx)[batchSize];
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
            var (ids, firstSepIdx) = pairs[i];

            for (int s = 0; s < ids.Count; s++)
            {
                tokenIds[s] = ids[s];
                attentionMask[s] = 1;

                // Models with a double separator (RoBERTa, XLM-RoBERTa) have a single segment.
                tokenTypeIds[s] = _doubleSeparator || s <= firstSepIdx ? 0 : 1;
            }

            allTokenIds[i] = tokenIds;
            allAttentionMasks[i] = attentionMask;
            allTokenTypeIds[i] = tokenTypeIds;
        }

        return new TokenizedBatch(allTokenIds, allAttentionMasks, allTokenTypeIds, sequenceLength);
    }

    private (List<int> Ids, int FirstSepIdx) TokenizeSinglePair(string textA, string textB)
    {
        if (_normalization is { } form)
        {
            textA = textA.Normalize(form);
            textB = textB.Normalize(form);
        }

        var encodedA = _tokenizer.EncodeToTokens(textA, out _);
        var encodedB = _tokenizer.EncodeToTokens(textB, out _);

        // When the pair is too long, the end of the longer text goes first, as the "longest_first"
        // truncation of Hugging Face tokenizers: the separators stay, and a long query does not push
        // the passage out. When both texts are longer than half of the room, the text that was
        // shorter keeps half of it, rounded down, and the other one the rest.
        int budget = Math.Max(0, _maxTokenLength - (_doubleSeparator ? 4 : 3));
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

        var combined = new List<int>(_maxTokenLength);
        combined.Add(_bosTokenId);

        for (int j = 0; j < lengthA; j++)
            combined.Add(encodedA[j].Id);

        combined.Add(_sepTokenId);

        if (_doubleSeparator)
            combined.Add(_sepTokenId);

        int firstSepIdx = combined.Count - 1;

        for (int j = 0; j < lengthB; j++)
            combined.Add(encodedB[j].Id);

        combined.Add(_sepTokenId);

        return (combined, firstSepIdx);
    }
}
