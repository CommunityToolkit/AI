// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

public class TextPairTokenizerTests(RerankerModel model)
{
    private const int Cls = 50281;
    private const int Sep = 50282;

    private static readonly string LongText = string.Join(" ", Enumerable.Repeat("The quick brown fox jumps over the lazy dog.", 60));

    private TextPairTokenizer Create(int maxTokenLength, bool doubleSeparator = false)
        => new(TokenizerFactory.LoadTokenizer(model.TokenizerPath), maxTokenLength, Cls, Sep, doubleSeparator);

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

        // 32 tokens: [CLS], 15 of the query, [SEP], 14 of the passage, [SEP].
        Assert.Equal(32, ids.Count);
        Assert.Equal(16, ids.IndexOf(Sep));
        Assert.Equal(Sep, ids[^1]);
    }

    [Fact]
    public void UsesOneSegmentForModelsWithADoubleSeparator()
    {
        var batch = Create(32, doubleSeparator: true).TokenizePairs(["Who jumps?"], ["The fox."]);

        Assert.All(batch.TokenTypeIds[0], typeId => Assert.Equal(0, typeId));
    }

    // The ids of the first pair, without the padding.
    private static List<long> Tokens(TokenizedBatch batch)
        => batch.TokenIds[0].Where((_, i) => batch.AttentionMasks[0][i] == 1).ToList();
}
