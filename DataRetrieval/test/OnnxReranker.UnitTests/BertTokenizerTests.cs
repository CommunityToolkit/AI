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
    private const string Vocabulary = "[PAD]\n[UNK]\n[CLS]\n[SEP]\n[MASK]\ncafe\nhello\n";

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

    [Fact]
    public void ReadsAVocabularyAloneAsUncased()
    {
        Assert.Equal("hello cafe", Tokens("Hello Café", ("vocab.txt", Vocabulary)));
    }

    private static string Tokens(string text, params (string Name, string Content)[] files)
    {
        string folder = Path.Combine(Path.GetTempPath(), "dataretrieval-bert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var (name, content) in files)
            {
                File.WriteAllText(Path.Combine(folder, name), content);
            }

            return string.Join(" ", TokenizerFactory.LoadTokenizer(folder).EncodeToTokens(text, out _).Select(t => t.Value));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
