// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

public class SentencePieceTokenizerTests(TokenizerFiles files)
{
    // BAAI/bge-reranker-base, as its tokenizer.json numbers the vocabulary: <s> 0, </s> 2, ▁Hello 35378,
    // ▁world 8999. Its sentencepiece.bpe.model numbers the same pieces one lower, as fairseq did.
    [Fact]
    public void GivesAnXlmRobertaModelTheIdsOfItsVocabulary()
    {
        var tokenizer = TokenizerFactory.LoadTokenizer(files.XlmRoberta);

        Assert.Equal([35378, 8999], tokenizer.EncodeToIds("Hello world"));
    }

    [Fact]
    public void EncodesAPairForAnXlmRobertaModel()
    {
        var batch = PairTokenizer(files.XlmRoberta).TokenizePairs(["Hello world"], ["Hello"]);

        Assert.Equal(new long[] { 0, 35378, 8999, 2, 2, 35378, 2 }, batch.TokenIds[0]);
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

            Assert.Equal(((int?)0, (int?)2, true), TokenizerFactory.DiscoverSpecialTokens(folder));
            Assert.Equal(new long[] { 0, 35378, 8999, 2, 2, 35378, 2 }, PairTokenizer(folder).TokenizePairs(["Hello world"], ["Hello"]).TokenIds[0]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void RefusesTheSentencePieceModelOfXlmRobertaWithoutTokenizerJson()
    {
        string folder = TokenizerFiles.CopyOf(files.XlmRoberta, "tokenizer_config.json", "sentencepiece.bpe.model");
        try
        {
            Assert.Throws<NotSupportedException>(() => TokenizerFactory.LoadTokenizer(folder));

            File.Delete(Path.Combine(folder, "tokenizer_config.json"));
            Assert.Throws<NotSupportedException>(() => TokenizerFactory.LoadTokenizer(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // mixedbread-ai/mxbai-rerank-xsmall-v1: [CLS] 1, [SEP] 2, ▁Hello 5365, ▁world 447, both in tokenizer.json
    // and in spm.model.
    [Fact]
    public void GivesADebertaModelTheIdsOfItsVocabulary()
    {
        var tokenizer = TokenizerFactory.LoadTokenizer(files.Deberta);

        Assert.Equal([5365, 447], tokenizer.EncodeToIds("Hello world"));
    }

    [Fact]
    public void ReadsASentencePieceModelWithoutItsBeginningOfSentenceToken()
    {
        // The pair tokenizer adds the special tokens itself.
        string folder = TokenizerFiles.CopyOf(files.Deberta, "tokenizer_config.json", "spm.model");
        try
        {
            Assert.Equal([5365, 447], TokenizerFactory.LoadTokenizer(folder).EncodeToIds("Hello world"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void EncodesAPairForADebertaModel()
    {
        var batch = PairTokenizer(files.Deberta).TokenizePairs(["Hello world"], ["Hello"]);

        Assert.Equal(new long[] { 1, 5365, 447, 2, 5365, 2 }, batch.TokenIds[0]);
    }

    [Theory]
    [InlineData("and tabs ", "a\n", new long[] { 0, 136, 20928, 7, 6, 2, 2, 10, 6, 2 })]
    [InlineData("a <s> b ", " ", new long[] { 0, 10, 6, 0, 876, 6, 2, 2, 6, 2 })]
    public void KeepsTheSpaceAtTheEndOfAnXlmRobertaText(string query, string passage, long[] ids)
    {
        // As Hugging Face tokenizers: the Metaspace pre-tokenizer gives a text, or a part of it before an added
        // token, that ends with white space a last "▁" (6).
        Assert.Equal(ids, PairTokenizer(files.XlmRoberta).TokenizePairs([query], [passage]).TokenIds[0]);
    }

    [Fact]
    public void DropsTheSpaceAtTheEndOfADebertaText()
    {
        // DeBERTa-v3 splits on white space before Metaspace: a space at the end gives no token.
        var batch = PairTokenizer(files.Deberta).TokenizePairs(["Hello world "], ["Hello\n"]);

        Assert.Equal(new long[] { 1, 5365, 447, 2, 5365, 2 }, batch.TokenIds[0]);
    }

    // The pair tokenizer as CrossEncoderReranker makes it.
    private static TextPairTokenizer PairTokenizer(string folder)
    {
        var (bos, sep, doubleSeparator) = TokenizerFactory.DiscoverSpecialTokens(folder);
        return new TextPairTokenizer(
            TokenizerFactory.LoadTokenizer(folder), 64, bos!.Value, sep!.Value, doubleSeparator,
            TokenizerFactory.DiscoverNormalization(folder),
            TokenizerFactory.DiscoverAddedTokens(folder),
            TokenizerFactory.DiscoverTrailingSpaceToken(folder));
    }
}
