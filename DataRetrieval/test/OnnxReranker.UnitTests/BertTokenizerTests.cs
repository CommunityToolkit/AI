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
        var ids = InFolder([("vocab.txt", Vocabulary)], folder => new TextPairTokenizer(
            TokenizerFactory.LoadTokenizer(folder), 64, 2, 3, addedTokens: TokenizerFactory.DiscoverAddedTokens(folder))
            .TokenizePairs(["hello [SEP] cafe"], ["a"]).TokenIds[0]);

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
              "model": { "type": "WordPiece", "unk_token": "[UNK]",
                "vocab": { "[PAD]": 0, "[UNK]": 1, "[CLS]": 2, "[SEP]": 3, "[MASK]": 4, "Hello": 5, "hello": 6 } }
            }
            """;

        var ids = InFolder(
            [("tokenizer.json", TokenizerJson), ("vocab.txt", "[PAD]\n[UNK]\n[CLS]\n[SEP]\n[MASK]\nHello\nhello\n")],
            folder => TokenizerFactory.LoadTokenizer(Path.Combine(folder, "tokenizer.json")).EncodeToIds("Hello"));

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

        var found = InFolder(files, f => TokenizerFactory.DiscoverSpecialTokens(folder ? f : Path.Combine(f, "vocab.txt")));

        Assert.Equal(((int?)2, (int?)3, false), found);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreparesAPairFromTheVocabularyAlone(bool folder)
    {
        // As CrossEncoderReranker prepares it, with TokenizerPath naming the folder or vocab.txt itself.
        var ids = InFolder([("vocab.txt", Vocabulary)], f =>
        {
            string path = folder ? f : Path.Combine(f, "vocab.txt");
            var (bos, sep, doubleSeparator) = TokenizerFactory.DiscoverSpecialTokens(path);
            return new TextPairTokenizer(
                TokenizerFactory.LoadTokenizer(path), 64, bos!.Value, sep!.Value, doubleSeparator,
                TokenizerFactory.DiscoverNormalization(path),
                TokenizerFactory.DiscoverAddedTokens(path),
                TokenizerFactory.DiscoverTrailingSpaceToken(path)).TokenizePairs(["Hello"], ["cafe"]).TokenIds[0];
        });

        Assert.Equal(new long[] { 2, 6, 3, 5, 3 }, ids);
    }

    private static string Tokens(string text, params (string Name, string Content)[] files)
        => InFolder(files, folder => string.Join(" ", TokenizerFactory.LoadTokenizer(folder).EncodeToTokens(text, out _).Select(t => t.Value)));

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
