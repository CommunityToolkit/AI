// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

/// <summary>
/// BERT vocabularies read as the BertTokenizer of transformers reads them: lower-cased unless
/// do_lower_case is false, with the accents stripped when lower-casing unless strip_accents says otherwise.
/// </summary>
public class BertTokenizerTests
{
    private const string Vocabulary = "[PAD]\n[UNK]\n[CLS]\n[SEP]\n[MASK]\ncafe\nhello\na\nb\nc\n=\n+\nx\ny\n≤\n中\n文\n";

    [Theory]
    [InlineData("""{ "tokenizer_class": "BertTokenizer" }""", "Hello Café", "hello cafe")]
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "do_lower_case": true, "strip_accents": false }""", "Hello Café", "hello [UNK]")]
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "do_lower_case": false }""", "Hello cafe", "[UNK] cafe")]
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "do_lower_case": false, "strip_accents": true }""", "hello café", "hello cafe")]
    public void ReadsTokenizerConfigJson(string config, string text, string tokens)
    {
        Assert.Equal(tokens, Tokens(text, ("vocab.txt", Vocabulary), ("tokenizer_config.json", config)));
    }

    [Theory]
    [InlineData("null", "Hello Café", "hello cafe")]
    [InlineData("false", "Hello Café", "hello [UNK]")]
    public void ReadsTheBertNormalizerOfTokenizerJson(string stripAccents, string text, string tokens)
    {
        string tokenizerJson = $$"""
            {
              "normalizer": { "type": "BertNormalizer", "clean_text": true, "handle_chinese_chars": true, "strip_accents": {{stripAccents}}, "lowercase": true },
              "pre_tokenizer": { "type": "BertPreTokenizer" },
              "post_processor": { "type": "BertProcessing", "sep": ["[SEP]", 3], "cls": ["[CLS]", 2] },
              "model": { "type": "WordPiece", "unk_token": "[UNK]", "continuing_subword_prefix": "##", "max_input_chars_per_word": 100,
                "vocab": { "[PAD]": 0, "[UNK]": 1, "[CLS]": 2, "[SEP]": 3, "[MASK]": 4, "cafe": 5, "hello": 6 } }
            }
            """;

        Assert.Equal(tokens, Tokens(text, ("tokenizer.json", tokenizerJson)));
    }

    [Theory]
    [InlineData("a\nb\r\nc", "a b c")]
    [InlineData("hello\tcafe", "hello cafe")]
    [InlineData("a=b + c", "a = b + c")]
    [InlineData("hello 🚀 cafe", "hello [UNK] cafe")]
    [InlineData("x ≤ y", "x ≤ y")]
    [InlineData("x≤y", "[UNK]")]
    [InlineData("中文cafe", "中 文 cafe")]
    [InlineData("zero\u200bwidth", "[UNK]")]
    [InlineData("a\u00a0b", "a b")]
    public void SplitsTheWordsAsHuggingFaceTokenizers(string text, string tokens)
    {
        // As the BertNormalizer and the BertPreTokenizer of Hugging Face: white space separates words and control
        // characters go, ASCII and Unicode punctuation stand alone, other symbols stay in their words, and
        // Chinese characters stand alone.
        Assert.Equal(tokens, Tokens(text, ("vocab.txt", Vocabulary), ("tokenizer_config.json", """{ "tokenizer_class": "BertTokenizer" }""")));
    }

    [Fact]
    public void MatchesTheSpecialTokensWrittenInTheText()
    {
        // [SEP] in a text is the special token, not "[", "sep" and "]", as in transformers.
        var ids = InFolder([("vocab.txt", Vocabulary)], folder =>
            TokenizerFactory.CreatePairTokenizer(folder, 64).TokenizePairs(["hello [SEP] cafe"], ["a"]).TokenIds[0]);

        Assert.Equal(new long[] { 2, 6, 3, 5, 3, 7, 3 }, ids);
    }

    [Fact]
    public void ReadsAVocabularyAloneAsUncased()
    {
        Assert.Equal("hello cafe", Tokens("Hello Café", ("vocab.txt", Vocabulary)));
    }

    [Fact]
    public void ReadsTokenizerJsonAlsoWithAVocabTxtNextToIt()
    {
        // The cased normalizer of tokenizer.json, not the uncased default of a vocab.txt alone.
        const string TokenizerJson = """
            {
              "normalizer": { "type": "BertNormalizer", "lowercase": false, "strip_accents": false },
              "pre_tokenizer": { "type": "BertPreTokenizer" },
              "post_processor": { "type": "BertProcessing", "sep": ["[SEP]", 3], "cls": ["[CLS]", 2] },
              "model": { "type": "WordPiece", "unk_token": "[UNK]",
                "vocab": { "[PAD]": 0, "[UNK]": 1, "[CLS]": 2, "[SEP]": 3, "[MASK]": 4, "Hello": 5, "hello": 6 } }
            }
            """;

        var ids = InFolder(
            [("tokenizer.json", TokenizerJson), ("vocab.txt", "[PAD]\n[UNK]\n[CLS]\n[SEP]\n[MASK]\nHello\nhello\n")],
            folder => TokenizerFactory.CreatePairTokenizer(Path.Combine(folder, "tokenizer.json"), 64).Encode("Hello"));

        Assert.Equal([5], ids);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void FindsTheSeparatorsInTheVocabulary(bool folder, bool withConfig)
    {
        // [CLS] and [SEP] are 2 and 3 here, not 101 and 102 as in the vocabulary of bert-base-uncased.
        (string, string)[] files = withConfig
            ? [("vocab.txt", Vocabulary), ("tokenizer_config.json", """{ "tokenizer_class": "BertTokenizer" }""")]
            : [("vocab.txt", Vocabulary)];

        var specialTokens = InFolder(files, f => TokenizerFactory.Load(folder ? f : Path.Combine(f, "vocab.txt")).Template.Parts
            .Where(part => part.Ids != null)
            .SelectMany(part => part.Ids!)
            .ToArray());

        Assert.Equal([2, 3, 3], specialTokens);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreparesAPairFromTheVocabularyAlone(bool folder)
    {
        // As CrossEncoderReranker prepares it, with TokenizerPath naming the folder or vocab.txt itself: the second
        // text and its [SEP] have the token type id 1, as in BERT.
        var batch = InFolder([("vocab.txt", Vocabulary)], f =>
            TokenizerFactory.CreatePairTokenizer(folder ? f : Path.Combine(f, "vocab.txt"), 64).TokenizePairs(["Hello"], ["cafe"]));

        Assert.Equal(new long[] { 2, 6, 3, 5, 3 }, batch.TokenIds[0]);
        Assert.Equal(new long[] { 0, 0, 0, 1, 1 }, batch.TokenTypeIds[0]);
    }

    [Theory]
    // additional_special_tokens, and the extra_special_tokens of transformers 5, as a list or as a dictionary.
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "additional_special_tokens": ["[X]"] }""", "a[X]b", new[] { 7, 6, 8 })]
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "extra_special_tokens": ["[X]"] }""", "a[X]b", new[] { 7, 6, 8 })]
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "extra_special_tokens": { "x_token": "[X]" } }""", "a[X]b", new[] { 7, 6, 8 })]
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "additional_special_tokens": ["[X]"], "extra_special_tokens": {} }""", "a[X]b", new[] { 7, 6, 8 })]
    // A list of extra_special_tokens takes the place of additional_special_tokens: "[X]" is text.
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "additional_special_tokens": ["[X]"], "extra_special_tokens": ["<cls>"] }""", "a[X]b<cls>", new[] { 7, 9, 11, 10, 8, 5 })]
    // With a cls_token of its own, [CLS] is text: "[", [UNK] and "]".
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "cls_token": "<cls>" }""", "a[CLS]b", new[] { 7, 9, 1, 10, 8 })]
    // A special token that the vocabulary does not have takes the next id after it.
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "mask_token": "[M]" }""", "a[M]b[MASK]", new[] { 7, 12, 8, 9, 1, 10 })]
    [InlineData("""{ "tokenizer_class": "BertTokenizer" }""", "a[X]b[CLS]", new[] { 7, 9, 11, 10, 8, 2 })]
    // bos_token and eos_token, which BertTokenizer has only when the configuration names them.
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "bos_token": "[X]", "eos_token": "<cls>" }""", "a[X]b<cls>", new[] { 7, 6, 8, 5 })]
    // A named token written as null is no token: "[MASK]" is text.
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "mask_token": null }""", "a[MASK]b", new[] { 7, 9, 1, 10, 8 })]
    // The tokens of added_tokens_decoder come first, with the next ids, whatever ids it writes.
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "added_tokens_decoder": { "12": { "content": "[T]", "lstrip": false, "normalized": false, "rstrip": false, "single_word": false, "special": true } }, "additional_special_tokens": ["[U]"] }""", "[T][U]", new[] { 12, 13 })]
    [InlineData("""{ "tokenizer_class": "BertTokenizer", "added_tokens_decoder": { "20": { "content": "[T]", "lstrip": false, "normalized": false, "rstrip": false, "single_word": false, "special": true } }, "additional_special_tokens": ["[U]"] }""", "[T][U]", new[] { 12, 13 })]
    public void MatchesTheSpecialTokensOfTheConfigurationAsTransformers(string config, string text, int[] ids)
    {
        // The ids are those of transformers 5.27.1 for the same files.
        const string SpecialVocabulary = "[PAD]\n[UNK]\n[CLS]\n[SEP]\n[MASK]\n<cls>\n[X]\na\nb\n[\n]\nx\n";
        var encoded = InFolder([("vocab.txt", SpecialVocabulary), ("tokenizer_config.json", config)], folder =>
            TokenizerFactory.CreatePairTokenizer(folder, 64).Encode(text));

        Assert.Equal(ids, encoded);
    }

    [Fact]
    public void AddsNoSpecialTokenWrittenAsNull()
    {
        // Without [MASK], which the vocabulary does not have, [Q] takes the first id after the vocabulary, 5.
        const string Config = """{ "tokenizer_class": "BertTokenizer", "mask_token": null, "additional_special_tokens": ["[Q]"] }""";
        var batch = InFolder([("vocab.txt", "[PAD]\n[UNK]\n[CLS]\n[SEP]\nhello\n"), ("tokenizer_config.json", Config)], folder =>
            TokenizerFactory.CreatePairTokenizer(folder, 64).TokenizePairs(["[Q]"], ["hello"]));

        Assert.Equal(new long[] { 2, 5, 3, 4, 3 }, batch.TokenIds[0]);
    }

    [Theory]
    [InlineData("unk_token")]
    [InlineData("cls_token")]
    [InlineData("sep_token")]
    public void RefusesATokenOfThePairWrittenAsNull(string name)
    {
        // transformers cannot read a BERT tokenizer without [UNK], and puts the ids 2 and 3 in the pair without [CLS]
        // or [SEP], whatever tokens they are.
        Assert.Throws<NotSupportedException>(() => InFolder(
            [("vocab.txt", Vocabulary), ("tokenizer_config.json", $$"""{ "tokenizer_class": "BertTokenizer", "{{name}}": null }""")],
            folder => TokenizerFactory.CreatePairTokenizer(folder, 64)));
    }

    // The tokens of a text, named by the lines of Vocabulary.
    private static string Tokens(string text, params (string Name, string Content)[] files)
    {
        string[] lines = Vocabulary.Split('\n');
        return InFolder(files, folder => string.Join(" ", TokenizerFactory.CreatePairTokenizer(folder, 64).Encode(text).Select(id => lines[id])));
    }

    private static T InFolder<T>((string Name, string Content)[] files, Func<string, T> use)
    {
        string folder = Path.Combine(Path.GetTempPath(), "dataretrieval-bert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var (name, content) in files)
            {
                File.WriteAllText(Path.Combine(folder, name), content);
            }

            return use(folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
