// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

/// <summary>
/// The files a tokenizer is read from: tokenizer.json as it is, in a folder or named alone, and the other files of a
/// folder only without it.
/// </summary>
public class TokenizerSourceTests(RerankerModel model)
{
    // A cased BERT tokenizer, as Hugging Face tokenizers 0.23 writes it: "Hello" is 5, "hello" 6.
    private const string CasedTokenizerJson = """
        {
          "version": "1.0",
          "added_tokens": [],
          "normalizer": { "type": "BertNormalizer", "clean_text": true, "handle_chinese_chars": true, "strip_accents": false, "lowercase": false },
          "pre_tokenizer": { "type": "BertPreTokenizer" },
          "post_processor": { "type": "BertProcessing", "sep": ["[SEP]", 3], "cls": ["[CLS]", 2] },
          "model": { "type": "WordPiece", "unk_token": "[UNK]", "continuing_subword_prefix": "##", "max_input_chars_per_word": 100,
            "vocab": { "[PAD]": 0, "[UNK]": 1, "[CLS]": 2, "[SEP]": 3, "[MASK]": 4, "Hello": 5, "hello": 6 } }
        }
        """;

    private const string VocabTxt = "[PAD]\n[UNK]\n[CLS]\n[SEP]\n[MASK]\nHello\nhello\n";

    // A byte-level BPE with the special tokens of BERT and of RoBERTa, where "Hello" is 21 and "world" 25.
    private const string BpeVocabulary = """
        {
          "[PAD]": 0, "[CLS]": 1, "[SEP]": 2, "[UNK]": 3, "[MASK]": 4, "<s>": 5, "<pad>": 6, "</s>": 7, "<unk>": 8,
          "<mask>": 9, "H": 10, "e": 11, "l": 12, "o": 13, "w": 14, "r": 15, "d": 16, "\u0120": 17, "He": 18,
          "Hel": 19, "Hell": 20, "Hello": 21, "wo": 22, "wor": 23, "worl": 24, "world": 25, "\u0120w": 26,
          "\u0120wo": 27, "\u0120wor": 28, "\u0120worl": 29, "\u0120world": 30
        }
        """;

    private const string BpeMerges = "#version: 0.2\nH e\nHe l\nHel l\nHell o\nw o\nwo r\nwor l\nworl d\n\u0120 w\n\u0120w o\n\u0120wo r\n\u0120wor l\n\u0120worl d\n";

    // The padding of tokenizer.json with <p>, as Hugging Face tokenizers 0.23 writes it, on the right and on the left.
    private const string PaddingOfP = """{ "strategy": "BatchLongest", "direction": "Right", "pad_to_multiple_of": null, "pad_id": 4, "pad_type_id": 0, "pad_token": "<p>" }""";
    private const string PaddingOfPOnTheLeft = """{ "strategy": "BatchLongest", "direction": "Left", "pad_to_multiple_of": null, "pad_id": 4, "pad_type_id": 0, "pad_token": "<p>" }""";

    // The pair ("Hello", "hello") cased, and lower-cased.
    private static readonly long[] Cased = [2, 5, 3, 6, 3];
    private static readonly long[] LowerCased = [2, 6, 3, 6, 3];

    [Fact]
    public void ReadsAFolderWithTokenizerJsonAloneAsTokenizerJson()
    {
        InFolder([("tokenizer.json", CasedTokenizerJson)], folder =>
        {
            Assert.Equal(Cased, Pair(folder));
            Assert.Equal(Cased, Pair(Path.Combine(folder, "tokenizer.json")));
        });
    }

    [Fact]
    public void ReadsTokenizerJsonBeforeVocabTxtWithoutAConfiguration()
    {
        InFolder([("tokenizer.json", CasedTokenizerJson), ("vocab.txt", VocabTxt)], folder =>
        {
            Assert.Equal(Cased, Pair(folder));
            Assert.Equal(Cased, Pair(Path.Combine(folder, "tokenizer.json")));
        });
    }

    [Fact]
    public void ReadsAVocabTxtNamedAloneAlone()
    {
        // The defaults of BERT, lower-cased, even with a cased tokenizer.json next to it.
        InFolder([("tokenizer.json", CasedTokenizerJson), ("vocab.txt", VocabTxt)], folder =>
            Assert.Equal(LowerCased, Pair(Path.Combine(folder, "vocab.txt"))));
    }

    [Theory]
    [InlineData("""{ "tokenizer_class": "TokenizersBackend" }""")]
    [InlineData("""{ "tokenizer_class": "BertTokenizerFast", "do_lower_case": false }""")]
    [InlineData("""{ "tokenizer_class": "BertTokenizer" }""")]
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "do_lower_case": true }""")]
    [InlineData("{")]
    public void ReadsTokenizerJsonAsItIsWhateverTheConfigurationSays(string config)
    {
        // tokenizer.json has the whole tokenizer, as Hugging Face tokenizers reads it: the configuration next to it,
        // even one that is not JSON, changes nothing.
        InFolder([("tokenizer.json", CasedTokenizerJson), ("tokenizer_config.json", config)], folder =>
        {
            Assert.Equal(Cased, Pair(folder));
            Assert.Equal(Cased, Pair(Path.Combine(folder, "tokenizer.json")));
        });
    }

    [Fact]
    public void RefusesATokenizerJsonWithoutAPairTemplate()
    {
        // Without a post_processor, Hugging Face tokenizers puts no special tokens around the two texts, which is
        // not the pair that a cross-encoder reads.
        string withoutTemplate = string.Join("\n", CasedTokenizerJson.Split('\n').Where(line => !line.Contains("post_processor")));
        Assert.DoesNotContain("post_processor", withoutTemplate);

        InFolder([("tokenizer.json", withoutTemplate), ("tokenizer_config.json", """{ "tokenizer_class": "TokenizersBackend", "cls_token": "[CLS]", "sep_token": "[SEP]" }""")], folder =>
        {
            Assert.Throws<NotSupportedException>(() => Pair(folder));
            Assert.Throws<NotSupportedException>(() => Pair(Path.Combine(folder, "tokenizer.json")));
        });
    }

    [Fact]
    public void ReadsTheTokenizerJsonOfAByteLevelBpeClass()
    {
        // A RoBERTa class with a tokenizer.json and without vocab.json and merges.txt: tokenizer.json, with its pair template.
        string folder = Path.Combine(Path.GetTempPath(), "dataretrieval-tokenizer-bpe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.Copy(Path.Combine(model.TokenizerPath, "tokenizer.json"), Path.Combine(folder, "tokenizer.json"));
            File.WriteAllText(Path.Combine(folder, "tokenizer_config.json"), """{ "tokenizer_class": "RobertaTokenizer" }""");

            Assert.Equal(Pair(Path.Combine(folder, "tokenizer.json")), Pair(folder));
            Assert.Equal(50281, Pair(folder)[0]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    // The pad_token of tokenizer_config.json, or the default one of its class: [PAD] (3) for BertTokenizer.
    [InlineData("""{ "tokenizer_class": "TokenizersBackend", "pad_token": "<p>" }""", "null", 4)]
    [InlineData("""{ "tokenizer_class": "BertTokenizer" }""", "null", 3)]
    // The padding of tokenizer.json, for a generic class and without a configuration.
    [InlineData("""{ "tokenizer_class": "TokenizersBackend" }""", PaddingOfP, 4)]
    [InlineData("""{ "tokenizer_class": "PreTrainedTokenizerFast" }""", PaddingOfP, 4)]
    [InlineData(null, PaddingOfP, 4)]
    public void PadsABatchAsTransformers(string? config, string padding, long padId)
    {
        var batch = Padded(config, padding, pairs: 2);

        Assert.Equal(new long[] { 1, 6, 2, 7, 2, padId }, batch.TokenIds[0]);
        Assert.Equal(new long[] { 1, 1, 1, 1, 1, 0 }, batch.AttentionMasks[0]);
    }

    [Theory]
    // The padding_side of tokenizer_config.json, or the direction of the padding of tokenizer.json, or the side of the
    // class: the left for LlamaTokenizer.
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "padding_side": "left" }""", "null", new long[] { 3, 1, 6, 2, 7, 2 })]
    [InlineData("""{ "tokenizer_class": "TokenizersBackend" }""", PaddingOfPOnTheLeft, new long[] { 4, 1, 6, 2, 7, 2 })]
    [InlineData(null, PaddingOfPOnTheLeft, new long[] { 4, 1, 6, 2, 7, 2 })]
    [InlineData("""{ "tokenizer_class": "TokenizersBackend", "padding_side": "right" }""", PaddingOfPOnTheLeft, new long[] { 1, 6, 2, 7, 2, 4 })]
    [InlineData("""{ "tokenizer_class": "LlamaTokenizer", "pad_token": "<p>" }""", "null", new long[] { 4, 1, 6, 2, 7, 2 })]
    public void PadsABatchOnTheSideOfTransformers(string? config, string padding, long[] ids)
    {
        var batch = Padded(config, padding, pairs: 2);

        Assert.Equal(ids, batch.TokenIds[0]);
        Assert.Equal(ids.Select(id => id is 3 or 4 ? 0L : 1L), batch.AttentionMasks[0]);
    }

    [Theory]
    // No padding token anywhere; a class whose default padding token this reader does not know; a configuration
    // that transformers cannot read.
    [InlineData(null, "null")]
    [InlineData("""{ "tokenizer_class": "TokenizersBackend" }""", "null")]
    [InlineData("""{ "tokenizer_class": "GPT2Tokenizer" }""", PaddingOfP)]
    [InlineData("{", PaddingOfP)]
    // A pad_token written as null, which is no padding token for any class.
    [InlineData("""{ "tokenizer_class": "TokenizersBackend", "pad_token": null }""", PaddingOfP)]
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "pad_token": null }""", "null")]
    // A padding side that transformers refuses.
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "padding_side": "Left" }""", "null")]
    public void RefusesABatchThatTransformersCannotPad(string? config, string padding)
    {
        Assert.Throws<NotSupportedException>(() => Padded(config, padding, pairs: 2));

        // One pair has no padding.
        Assert.Equal(new long[] { 1, 6, 2, 7, 2 }, Padded(config, padding, pairs: 1).TokenIds[0]);
    }

    // The pairs ("a", "b") and ("a a", "b"), or the first one alone, from a tokenizer.json with [PAD] 3, <p> 4 and
    // <pad> 5, the given padding, and the given tokenizer_config.json.
    private static TokenizedBatch Padded(string? config, string padding, int pairs)
    {
        string tokenizerJson = """
            {
              "version": "1.0", "truncation": null, "padding": PADDING,
              "added_tokens": [],
              "normalizer": null,
              "pre_tokenizer": { "type": "WhitespaceSplit" },
              "post_processor": { "type": "BertProcessing", "sep": ["[SEP]", 2], "cls": ["[CLS]", 1] },
              "decoder": null,
              "model": { "type": "WordPiece", "unk_token": "[UNK]", "continuing_subword_prefix": "##", "max_input_chars_per_word": 100,
                "vocab": { "[UNK]": 0, "[CLS]": 1, "[SEP]": 2, "[PAD]": 3, "<p>": 4, "<pad>": 5, "a": 6, "b": 7 } }
            }
            """.Replace("PADDING", padding);
        (string, string)[] files = config is null
            ? [("tokenizer.json", tokenizerJson)]
            : [("tokenizer.json", tokenizerJson), ("tokenizer_config.json", config)];

        TokenizedBatch? batch = null;
        InFolder(files, folder => batch = TokenizerFactory.CreatePairTokenizer(folder, 64)
            .TokenizePairs([.. new[] { "a", "a a" }.Take(pairs)], [.. new[] { "b", "b" }.Take(pairs)]));
        return batch!;
    }

    [Theory]
    // transformers 5 gives DeBERTa the pair of RoBERTa, with [CLS] and [SEP]: [CLS] A [SEP] [SEP] B [SEP], and the
    // token type id 0 for all.
    [InlineData("DebertaTokenizer", new long[] { 1, 21, 2, 2, 25, 2 })]
    [InlineData("RobertaTokenizer", new long[] { 5, 21, 7, 7, 25, 7 })]
    public void PairsTheTextsOfAByteLevelBpeAsTransformers(string tokenizerClass, long[] ids)
    {
        TokenizedBatch? batch = null;
        InFolder(
            [("vocab.json", BpeVocabulary), ("merges.txt", BpeMerges), ("tokenizer_config.json", $$"""{ "tokenizer_class": "{{tokenizerClass}}" }""")],
            folder => batch = TokenizerFactory.CreatePairTokenizer(folder, 64).TokenizePairs(["Hello"], ["world"]));

        Assert.Equal(ids, batch!.TokenIds[0]);
        Assert.All(batch.TokenTypeIds[0], typeId => Assert.Equal(0, typeId));
    }

    // The pair ("Hello", "hello") as CrossEncoderReranker prepares it from the path.
    private static long[] Pair(string path)
        => TokenizerFactory.CreatePairTokenizer(path, 64).TokenizePairs(["Hello"], ["hello"]).TokenIds[0];

    private static void InFolder((string Name, string Content)[] files, Action<string> use)
    {
        string folder = Path.Combine(Path.GetTempPath(), "dataretrieval-tokenizer-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var (name, content) in files)
            {
                File.WriteAllText(Path.Combine(folder, name), content);
            }

            use(folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
