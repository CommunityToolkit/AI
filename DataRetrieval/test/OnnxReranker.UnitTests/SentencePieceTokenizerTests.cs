// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

/// <summary>
/// Re-rankers with a SentencePiece vocabulary, read from their tokenizer.json. The ids in the comments are those that
/// Hugging Face tokenizers 0.23.3 gives.
/// </summary>
public class SentencePieceTokenizerTests(TokenizerFiles files)
{
    // BAAI/bge-reranker-base, as its tokenizer.json numbers the vocabulary: <s> 0, </s> 2, ▁Hello 35378,
    // ▁world 8999. Its sentencepiece.bpe.model numbers the same pieces one lower, as fairseq did.
    [Fact]
    public void GivesAnXlmRobertaModelTheIdsOfItsVocabulary()
    {
        Assert.Equal([35378, 8999], TokenizerFactory.CreatePairTokenizer(files.XlmRoberta, 64).Encode("Hello world"));
    }

    [Fact]
    public void EncodesAPairForAnXlmRobertaModel()
    {
        Assert.Equal(new long[] { 0, 35378, 8999, 2, 2, 35378, 2 }, Pair(files.XlmRoberta, "Hello world", "Hello"));
    }

    [Fact]
    public void TakesThePairTemplateOfTokenizerJsonNextToAConfigurationOfAnotherClass()
    {
        // Newer configurations name the generic class TokenizersBackend: the two separators of XLM-RoBERTa are in
        // the post_processor of tokenizer.json.
        string folder = TokenizerFiles.CopyOf(files.XlmRoberta, "tokenizer.json");
        try
        {
            File.WriteAllText(
                Path.Combine(folder, "tokenizer_config.json"),
                """{ "tokenizer_class": "TokenizersBackend", "cls_token": "<s>", "sep_token": "</s>" }""");

            Assert.Equal(new long[] { 0, 35378, 8999, 2, 2, 35378, 2 }, Pair(folder, "Hello world", "Hello"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("sentencepiece.bpe.model", """{ "tokenizer_class": "XLMRobertaTokenizer" }""")]
    [InlineData("spm.model", """{ "tokenizer_class": "DebertaV2Tokenizer" }""")]
    [InlineData("spm.model", null)]
    public void RefusesASentencePieceModelWithoutTokenizerJson(string model, string? config)
    {
        // transformers converts the model with the settings of its tokenizer class, which the model does not say, so
        // only tokenizer.json tells the ids. The model is not read: an empty file stands for it.
        string folder = Path.Combine(Path.GetTempPath(), "dataretrieval-sentencepiece-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, model), string.Empty);
            if (config != null)
            {
                File.WriteAllText(Path.Combine(folder, "tokenizer_config.json"), config);
            }

            foreach (string path in new[] { folder, Path.Combine(folder, model) })
            {
                var error = Assert.Throws<NotSupportedException>(() => TokenizerFactory.CreatePairTokenizer(path, 64));
                Assert.Contains("save_pretrained", error.Message);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // mixedbread-ai/mxbai-rerank-xsmall-v1: [CLS] 1, [SEP] 2, ▁Hello 5365, ▁world 447.
    [Fact]
    public void GivesADebertaModelTheIdsOfItsVocabulary()
    {
        Assert.Equal([5365, 447], TokenizerFactory.CreatePairTokenizer(files.Deberta, 64).Encode("Hello world"));
    }

    [Fact]
    public void EncodesAPairForADebertaModel()
    {
        Assert.Equal(new long[] { 1, 5365, 447, 2, 5365, 2 }, Pair(files.Deberta, "Hello world", "Hello"));
    }

    [Theory]
    [InlineData("and tabs ", "a\n", new long[] { 0, 136, 20928, 7, 6, 2, 2, 10, 6, 2 })]
    [InlineData("a <s> b ", " ", new long[] { 0, 10, 6, 0, 876, 6, 2, 2, 6, 2 })]
    public void KeepsTheSpaceAtTheEndOfAnXlmRobertaText(string query, string passage, long[] ids)
    {
        // As Hugging Face tokenizers: the Metaspace pre-tokenizer gives a text, or a part of it before an added
        // token, that ends with white space a last "▁" (6).
        Assert.Equal(ids, Pair(files.XlmRoberta, query, passage));
    }

    [Fact]
    public void DropsTheSpaceAtTheEndOfADebertaText()
    {
        // The normalizer of DeBERTa-v3 strips the white space at both ends: a space at the end gives no token.
        Assert.Equal(new long[] { 1, 5365, 447, 2, 5365, 2 }, Pair(files.Deberta, "Hello world ", "Hello\n"));
    }

    [Theory]
    // <mask> is matched in the normalized text, where the full-width ＜mask＞ is <mask>.
    [InlineData("\uFF1Cmask\uFF1E", new[] { 250001 })]
    // The character map of the model drops \u0001 and \u007F; \u0000 is <unk> (3), and \u0085 is a piece.
    [InlineData("control\u0000\u0001\u007F\u0085chars", new[] { 6226, 3, 97636, 9254, 7 })]
    // A grapheme of six UTF-8 bytes or more goes through the character map one character at a time: these
    // conjoining jamo stay apart, and ᆨ is <unk>.
    [InlineData("\u1100\u1161\u11A8 jamo", new[] { 6, 244134, 246073, 3, 79, 432 })]
    // The character map makes ">" and the combining U+0338 one "≯" (<unk>): there is no <mask> left to match.
    [InlineData("a<mask>\u0338b", new[] { 10, 16093, 1510, 92, 3, 275 })]
    public void EncodesAnXlmRobertaTextAsHuggingFaceTokenizers(string text, int[] ids)
    {
        Assert.Equal(ids, TokenizerFactory.CreatePairTokenizer(files.XlmRoberta, 512).Encode(text));
    }

    [Theory]
    // \u0000 and \u0085, which the vocabulary does not have, are one [UNK] (3).
    [InlineData("control\u0000\u0001\u007F\u0085chars", new[] { 719, 3, 18384, 268 })]
    // ᅡ and ᆨ, two unknown characters in a row, are one [UNK].
    [InlineData("\u1100\u1161\u11A8 jamo", new[] { 507, 127449, 3, 8627, 795 })]
    // A grapheme shorter than six UTF-8 bytes becomes what the character map gives its shortest prefix: "e" and the
    // first accent are "é", and the second accent goes.
    [InlineData("e\u0301\u0301 double combining", new[] { 14287, 1664, 8208 })]
    // With U+1DF6, a mark of Unicode 10, the grapheme is six bytes long and looked up one character at a time: "e" and
    // the accent stay.
    [InlineData("e\u0301\u1DF6 kavyka", new[] { 865, 79139, 3, 7478, 19124, 4254 })]
    // [UNK] is matched in the normalized text, where the full-width ［UNK］ is [UNK].
    [InlineData("[UNK] and [unk] and \uFF3BUNK\uFF3D", new[] { 3, 263, 647, 38838, 592, 263, 507, 3 })]
    public void EncodesADebertaTextAsHuggingFaceTokenizers(string text, int[] ids)
    {
        Assert.Equal(ids, TokenizerFactory.CreatePairTokenizer(files.Deberta, 512).Encode(text));
    }

    [Fact]
    public void PadsAnXlmRobertaBatchWithPad()
    {
        // As transformers pads a batch: with <pad>, 1 in the tokenizer_config.json of BGE, not with 0, which is <s>.
        var batch = TokenizerFactory.CreatePairTokenizer(files.XlmRoberta, 64)
            .TokenizePairs(["Capital of France", "Capital of France"], ["Paris is the French capital.", "Paris."]);

        Assert.Equal(1, batch.TokenIds[1][^1]);
        Assert.Equal(0, batch.AttentionMasks[1][^1]);
    }

    // The pair as CrossEncoderReranker prepares it.
    private static long[] Pair(string folder, string query, string passage)
        => TokenizerFactory.CreatePairTokenizer(folder, 64).TokenizePairs([query], [passage]).TokenIds[0];
}
