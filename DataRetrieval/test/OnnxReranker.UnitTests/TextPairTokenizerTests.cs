// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

public class TextPairTokenizerTests(RerankerModel model)
{
    private const int Cls = 50281;
    private const int Sep = 50282;

    private static readonly string LongText = string.Join(" ", Enumerable.Repeat("The quick brown fox jumps over the lazy dog.", 60));

    private TextPairTokenizer Create(int maxTokenLength)
        => TokenizerFactory.CreatePairTokenizer(model.TokenizerPath, maxTokenLength);

    [Fact]
    public void KeepsTheSeparatorsWhenThePassageIsTooLong()
    {
        var ids = Tokens(Create(32).TokenizePairs(["Who jumps?"], [LongText]));

        Assert.Equal(32, ids.Count);
        Assert.Equal(Cls, ids[0]);
        Assert.Equal(Sep, ids[^1]);
        Assert.Equal(2, ids.Count(id => id == Sep));
    }

    [Fact]
    public void TruncatesTheLongerTextFirst()
    {
        var ids = Tokens(Create(32).TokenizePairs([LongText], [LongText]));

        // As longest_first in Hugging Face tokenizers: [CLS], 14 of the query, [SEP], 15 of the passage, [SEP].
        Assert.Equal(32, ids.Count);
        Assert.Equal(15, ids.IndexOf(Sep));
        Assert.Equal(Sep, ids[^1]);
    }

    [Theory]
    [InlineData(true, 14)]
    [InlineData(false, 15)]
    public void GivesTheOddTokenToTheTextThatWasLonger(bool shortQuery, int queryTokens)
    {
        // 20 tokens, longer than half of the 29 that two texts share in 32.
        string medium = string.Join(" ", Enumerable.Repeat("The quick brown fox jumps over the lazy dog.", 2));

        var ids = Tokens(shortQuery
            ? Create(32).TokenizePairs([medium], [LongText])
            : Create(32).TokenizePairs([LongText], [medium]));

        Assert.Equal(32, ids.Count);
        Assert.Equal(1 + queryTokens, ids.IndexOf(Sep));
    }

    [Fact]
    public void UsesOneSegmentForModelsWithADoubleSeparator()
    {
        // <s> A </s></s> B </s>, as RoBERTa: one more separator, and the token type id 0 for all.
        var pairs = new TextPairTokenizer(TokenizerFactory.Load(model.TokenizerPath).Encoder, PairTemplate.Roberta(Cls, Sep), 32, padding: null);

        var batch = pairs.TokenizePairs(["Who jumps?"], ["The fox."]);

        Assert.Equal(3, Tokens(batch).Count(id => id == Sep));
        Assert.All(batch.TokenTypeIds[0], typeId => Assert.Equal(0, typeId));
    }

    [Fact]
    public void PadsWithThePaddingTokenOfTheTokenizer()
    {
        // As transformers pads a batch: with [PAD], 50283 in the tokenizer_config.json of this model, not with 0.
        var batch = Create(32).TokenizePairs(["Who jumps over the lazy dog?", "Who?"], ["The fox.", "The fox."]);

        Assert.Equal(50283, batch.TokenIds[1][^1]);
        Assert.Equal(0, batch.AttentionMasks[1][^1]);
    }

    // The ids of the first pair, without the padding.
    private static List<long> Tokens(TokenizedBatch batch)
        => batch.TokenIds[0].Where((_, i) => batch.AttentionMasks[0][i] == 1).ToList();
}
