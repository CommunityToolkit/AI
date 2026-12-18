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

    // The added tokens by their first character, the longest first.
    private readonly Dictionary<char, AddedToken[]>? _addedTokens;

    // The token for white space at the end of a text, that the tokenizer drops ("▁" of XLM-RoBERTa).
    private readonly int? _trailingSpaceId;

    public TextPairTokenizer(
        Tokenizer tokenizer, int maxTokenLength, int bosTokenId, int sepTokenId, bool doubleSeparator = false, NormalizationForm? normalization = null,
        IReadOnlyList<AddedToken>? addedTokens = null, int? trailingSpaceId = null)
    {
        _tokenizer = tokenizer ?? throw new ArgumentNullException(nameof(tokenizer));
        _maxTokenLength = maxTokenLength;
        _bosTokenId = bosTokenId;
        _sepTokenId = sepTokenId;
        _doubleSeparator = doubleSeparator;
        _normalization = normalization;
        _trailingSpaceId = trailingSpaceId;
        if (addedTokens is { Count: > 0 })
        {
            _addedTokens = addedTokens
                .GroupBy(token => token.Content[0])
                .ToDictionary(group => group.Key, group => group.OrderByDescending(token => token.Content.Length).ToArray());
        }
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

        var encodedA = Encode(textA);
        var encodedB = Encode(textB);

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
            combined.Add(encodedA[j]);

        combined.Add(_sepTokenId);

        if (_doubleSeparator)
            combined.Add(_sepTokenId);

        int firstSepIdx = combined.Count - 1;

        for (int j = 0; j < lengthB; j++)
            combined.Add(encodedB[j]);

        combined.Add(_sepTokenId);

        return (combined, firstSepIdx);
    }

    // The ids of a text. As the added vocabulary of Hugging Face tokenizers, the added tokens are matched
    // first, the longest at the leftmost place, and the tokenizer reads the text between them.
    private List<int> Encode(string text)
    {
        var ids = new List<int>();
        int segmentStart = 0;
        int index = 0;
        while (index < text.Length)
        {
            if (Match(text, index) is not { } token)
            {
                index++;
                continue;
            }

            int start = index;
            int end = index + token.Content.Length;
            if (token.LeftStrip)
            {
                while (start > segmentStart && char.IsWhiteSpace(text[start - 1]))
                    start--;
            }

            if (token.RightStrip)
            {
                while (end < text.Length && char.IsWhiteSpace(text[end]))
                    end++;
            }

            EncodeSegment(text, segmentStart, start, ids);
            ids.Add(token.Id);
            segmentStart = index = end;
        }

        EncodeSegment(text, segmentStart, text.Length, ids);
        return ids;
    }

    private AddedToken? Match(string text, int index)
    {
        if (_addedTokens is null || !_addedTokens.TryGetValue(text[index], out var candidates))
            return null;

        foreach (var token in candidates)
        {
            int end = index + token.Content.Length;
            if (end <= text.Length
                && string.CompareOrdinal(text, index, token.Content, 0, token.Content.Length) == 0
                && (!token.SingleWord || ((index == 0 || !IsWordCharacter(text[index - 1])) && (end == text.Length || !IsWordCharacter(text[end])))))
                return token;
        }

        return null;
    }

    private static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c == '_';

    private void EncodeSegment(string text, int start, int end, List<int> ids)
    {
        if (end <= start)
            return;

        foreach (var token in _tokenizer.EncodeToTokens(text.Substring(start, end - start), out _))
            ids.Add(token.Id);

        if (_trailingSpaceId is { } trailingSpace && char.IsWhiteSpace(text[end - 1]))
            ids.Add(trailingSpace);
    }
}
