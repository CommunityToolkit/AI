// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

/// <summary>
/// Encodes a text as Hugging Face tokenizers encodes a sequence: the added tokens that are not normalized are found
/// in the original text; the normalizer changes the text between them; the normalized added tokens are found in the
/// normalized text; and the pre-tokenizer and the model read the rest. Empty parts are dropped.
/// </summary>
internal sealed class TextEncoder
{
    private readonly AddedTokenMatcher _original;
    private readonly AddedTokenMatcher _normalizedTokens;
    private readonly TextNormalizer? _normalizer;
    private readonly Action<string, List<int>> _encodePart;

    public TextEncoder(IReadOnlyList<AddedToken> addedTokens, TextNormalizer? normalizer, Action<string, List<int>> encodePart)
    {
        _normalizer = normalizer;
        _encodePart = encodePart;
        _original = new AddedTokenMatcher(addedTokens.Where(token => !token.Normalized).Select(token => (token.Content, token)));

        // The normalizer changes the normalized tokens too, as in Hugging Face tokenizers.
        _normalizedTokens = new AddedTokenMatcher(addedTokens
            .Where(token => token.Normalized)
            .Select(token => (normalizer?.Normalize(token.Content) ?? token.Content, token)));
    }

    public List<int> Encode(string text)
    {
        var ids = new List<int>();
        if (text.Length == 0)
            return ids;

        _original.Split(
            text,
            (part, _) =>
            {
                string normalized = _normalizer?.Normalize(part) ?? part;
                if (normalized.Length == 0)
                    return;

                _normalizedTokens.Split(
                    normalized,
                    (normalizedPart, _) =>
                    {
                        if (normalizedPart.Length > 0)
                            _encodePart(normalizedPart, ids);
                    },
                    ids.Add);
            },
            ids.Add);

        return ids;
    }

    /// <summary>The pre-tokenizer and a model that reads one word at a time.</summary>
    public static Action<string, List<int>> WordByWord(WordSplitter splitter, Action<string, List<int>> model)
        => (part, ids) =>
        {
            var words = new List<string>();
            splitter.Split(part, words);
            foreach (var word in words)
            {
                if (word.Length > 0)
                    model(word, ids);
            }
        };
}

/// <summary>
/// How a pair of texts becomes the input of the model, as the post_processor of tokenizer.json says: the special
/// tokens, the two texts, and the token type id of each part.
/// </summary>
internal sealed class PairTemplate
{
    /// <summary>A part of the template: special token ids, or the first (A) or the second (B) text.</summary>
    internal readonly record struct Part(int[]? Ids, char Sequence, int TypeId);

    public PairTemplate(IReadOnlyList<Part> parts)
    {
        if (parts.Count(part => part.Ids == null && part.Sequence == 'A') != 1 || parts.Count(part => part.Ids == null && part.Sequence == 'B') != 1)
            throw new NotSupportedException("The pair template must have the first text ($A) and the second text ($B) once each.");

        Parts = parts;
        SpecialTokenCount = parts.Sum(part => part.Ids?.Length ?? 0);
    }

    public IReadOnlyList<Part> Parts { get; }

    public int SpecialTokenCount { get; }

    /// <summary>[CLS] A [SEP] B [SEP], with the token type id 1 for B and its [SEP], as BERT.</summary>
    public static PairTemplate Bert(int cls, int sep)
        => new([new([cls], ' ', 0), new(null, 'A', 0), new([sep], ' ', 0), new(null, 'B', 1), new([sep], ' ', 1)]);

    /// <summary>&lt;s&gt; A &lt;/s&gt; &lt;/s&gt; B &lt;/s&gt;, with the token type id 0 for all, as RoBERTa.</summary>
    public static PairTemplate Roberta(int cls, int sep)
        => new([new([cls], ' ', 0), new(null, 'A', 0), new([sep], ' ', 0), new([sep], ' ', 0), new(null, 'B', 0), new([sep], ' ', 0)]);
}
