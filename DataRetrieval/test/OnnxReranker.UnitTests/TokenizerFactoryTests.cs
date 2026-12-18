// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;
using System.Text.Json;
using CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

public class TokenizerFactoryTests(RerankerModel model)
{
    [Fact]
    public void ReadsTheByteLevelBpeOfTokenizerJson()
    {
        var tokenizer = TokenizerFactory.LoadTokenizer(model.TokenizerPath);

        var ids = tokenizer.EncodeToIds("Hello world");

        // Byte-level BPE writes the space before "world" as "Ġ".
        Assert.Equal([VocabularyId("Hello"), VocabularyId("Ġworld")], ids);
    }

    [Fact]
    public void FindsTheSeparatorsOfAModernBertTokenizer()
    {
        var (bos, sep, doubleSeparator) = TokenizerFactory.DiscoverSpecialTokens(model.TokenizerPath);

        Assert.Equal(50281, bos);
        Assert.Equal(50282, sep);
        Assert.False(doubleSeparator);
    }

    [Fact]
    public void AppliesTheNfcNormalizerOfTokenizerJson()
    {
        Assert.Equal(NormalizationForm.FormC, TokenizerFactory.DiscoverNormalization(model.TokenizerPath));

        var pairs = new TextPairTokenizer(
            TokenizerFactory.LoadTokenizer(model.TokenizerPath), 64, 50281, 50282, normalization: NormalizationForm.FormC);
        var composed = pairs.TokenizePairs(["caf\u00e9"], ["cr\u00e8me br\u00fbl\u00e9e"]);
        var decomposed = pairs.TokenizePairs(["cafe\u0301"], ["cre\u0300me bru\u0302le\u0301e"]);

        Assert.Equal(composed.TokenIds[0], decomposed.TokenIds[0]);
    }

    private int VocabularyId(string token)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(model.TokenizerPath, "tokenizer.json")));
        return json.RootElement.GetProperty("model").GetProperty("vocab").GetProperty(token).GetInt32();
    }
}
