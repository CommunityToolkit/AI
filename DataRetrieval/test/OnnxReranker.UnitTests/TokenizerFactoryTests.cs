// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;
using CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

public class TokenizerFactoryTests(RerankerModel model)
{
    [Fact]
    public void ReadsTheByteLevelBpeOfTokenizerJson()
    {
        var ids = TokenizerFactory.CreatePairTokenizer(model.TokenizerPath, 64).Encode("Hello world");

        // Byte-level BPE writes the space before "world" as "Ġ".
        Assert.Equal([VocabularyId("Hello"), VocabularyId("Ġworld")], ids);
    }

    [Fact]
    public void TakesThePairTemplateOfAModernBertTokenizer()
    {
        // As Hugging Face tokenizers 0.23.3 encodes ("Hello", "world"): [CLS] Hello [SEP] world [SEP], with the
        // token type id 0 for all, as the post_processor of tokenizer.json says.
        var batch = TokenizerFactory.CreatePairTokenizer(model.TokenizerPath, 64).TokenizePairs(["Hello"], ["world"]);

        Assert.Equal(new long[] { 50281, 12092, 50282, 10186, 50282 }, batch.TokenIds[0]);
        Assert.Equal(new long[] { 0, 0, 0, 0, 0 }, batch.TokenTypeIds[0]);
    }

    [Fact]
    public void AppliesTheNfcNormalizerOfTokenizerJson()
    {
        var pairs = TokenizerFactory.CreatePairTokenizer(model.TokenizerPath, 64);
        var composed = pairs.TokenizePairs(["caf\u00e9"], ["cr\u00e8me br\u00fbl\u00e9e"]);
        var decomposed = pairs.TokenizePairs(["cafe\u0301"], ["cre\u0300me bru\u0302le\u0301e"]);

        Assert.Equal(composed.TokenIds[0], decomposed.TokenIds[0]);
    }

    [Theory]
    [InlineData("a  b", "x    y", new long[] { 50281, 66, 50276, 67, 50282, 89, 50274, 90, 50282 })]
    [InlineData("[SEP] text", "tab\t\tend", new long[] { 50281, 50282, 2505, 50282, 8476, 186, 186, 423, 50282 })]
    [InlineData("one                              two", "end ", new long[] { 50281, 531, 50254, 50272, 9389, 50282, 423, 209, 50282 })]
    public void MatchesTheAddedTokensOfTokenizerJsonFirst(string query, string passage, long[] ids)
    {
        // The ids that Hugging Face tokenizers gives: ModernBERT has tokens of 2 to 24 spaces and special tokens
        // that are matched in the text before the byte-level BPE, the longest at the leftmost place.
        Assert.Equal(ids, TokenizerFactory.CreatePairTokenizer(model.TokenizerPath, 64).TokenizePairs([query], [passage]).TokenIds[0]);
    }

    private int VocabularyId(string token)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(model.TokenizerPath, "tokenizer.json")));
        return json.RootElement.GetProperty("model").GetProperty("vocab").GetProperty(token).GetInt32();
    }

    [Fact]
    public async Task WorksWithOnlyTheTokenizerJsonOfTheModel()
    {
        // A folder with only model.onnx and tokenizer.json, without tokenizer_config.json.
        string folder = Path.Combine(Path.GetTempPath(), "dataretrieval-tokenizer-json-only-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.Copy(Path.Combine(model.TokenizerPath, "tokenizer.json"), Path.Combine(folder, "tokenizer.json"));

            Assert.Equal(
                new long[] { 50281, 12092, 50282, 10186, 50282 },
                TokenizerFactory.CreatePairTokenizer(folder, 64).TokenizePairs(["Hello"], ["world"]).TokenIds[0]);

            using var reranker = new CrossEncoderReranker(new CrossEncoderRerankerOptions { ModelPath = model.ModelPath, TokenizerPath = folder });
            var reranked = await reranker.RerankAsync("How do I reset my password?", [new("The cafeteria opens at 8 am.", 0.9), new("To reset your password, open Settings.", 0.5)]);
            Assert.StartsWith("To reset your password", reranked[0].Content);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
