// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

/// <summary>
/// Small tokenizer.json files, read as Hugging Face tokenizers reads them: the ids are those that Hugging Face
/// tokenizers 0.23.3 gives for the same files.
/// </summary>
public class TokenizerJsonTests
{
    private const string CasedBert = """{ "type": "BertNormalizer", "clean_text": true, "handle_chinese_chars": true, "strip_accents": false, "lowercase": false }""";
    private const string UncasedBert = """{ "type": "BertNormalizer", "clean_text": true, "handle_chinese_chars": true, "strip_accents": true, "lowercase": true }""";
    private const string Lowercase = """{ "type": "Lowercase" }""";
    private const string BertWords = """{ "type": "BertPreTokenizer" }""";
    private const string BertPair = """{ "type": "BertProcessing", "sep": ["[SEP]", 3], "cls": ["[CLS]", 2] }""";

    // "café" and its other cases, written with JSON escapes.
    private const string Vocabulary = """
        { "[PAD]": 0, "[UNK]": 1, "[CLS]": 2, "[SEP]": 3, "[MASK]": 4, "Hello": 5, "hello": 6, "HELLO": 7,
          "CAF\u00c9": 8, "cafe": 9, "caf\u00e9": 10, "Caf\u00e9": 11 }
        """;

    private const string OpenAi = """[{ "id": 12, "content": "openai", "single_word": false, "lstrip": false, "rstrip": false, "normalized": true, "special": false }]""";

    [Theory]
    // Without a normalizer, the texts stay as they are.
    [InlineData("null", "[]", "Hello", new long[] { 2, 5, 3, 11, 3 })]
    [InlineData(CasedBert, "[]", "Hello", new long[] { 2, 5, 3, 11, 3 })]
    // Lowercase does not strip the accents: "Café" is "café" (10).
    [InlineData(Lowercase, "[]", "Hello", new long[] { 2, 6, 3, 10, 3 })]
    // A normalized added token is matched in the normalized text: "OpenAI" is "openai", which takes the id after
    // the vocabulary (12).
    [InlineData(UncasedBert, OpenAi, "OpenAI", new long[] { 2, 12, 3, 9, 3 })]
    public void AppliesTheNormalizerOfTokenizerJson(string normalizer, string addedTokens, string query, long[] ids)
    {
        Assert.Equal(ids, Pair(WordPiece(normalizer, Vocabulary, addedTokens), query, "Caf\u00e9"));
    }

    [Fact]
    public void StripsEveryCombiningMarkWithoutDecomposingTheText()
    {
        // The StripAccents normalizer drops the nonspacing (U+0301), spacing (U+0903) and enclosing (U+20DD) marks,
        // and leaves the precomposed "é" as it is.
        const string Marks = """{ "[PAD]": 0, "[UNK]": 1, "[CLS]": 2, "[SEP]": 3, "caf\u00e9": 4, "cafe": 5, "a": 6 }""";

        var ids = Pair(WordPiece("""{ "type": "StripAccents" }""", Marks, "[]"), "caf\u00e9 cafe\u0301", "a\u20DD a\u0903");

        Assert.Equal(new long[] { 2, 4, 5, 3, 6, 6, 3 }, ids);
    }

    [Fact]
    public void LowerCasesTheDottedCapitalIAsHuggingFaceTokenizers()
    {
        // "İ" becomes "i" and the combining dot U+0307, as Rust lower-cases it; .NET gives "i" alone.
        const string DottedI = """{ "[PAD]": 0, "[UNK]": 1, "[CLS]": 2, "[SEP]": 3, "i": 4, "##\u0307": 5, "##stanbul": 6, "istanbul": 7 }""";

        var ids = Pair(WordPiece(Lowercase, DottedI, "[]"), "\u0130stanbul", "istanbul");

        Assert.Equal(new long[] { 2, 4, 5, 6, 3, 7, 3 }, ids);
    }

    [Fact]
    public void GivesTheAddedTokensTheIdsOfHuggingFaceTokenizers()
    {
        // The ids written in added_tokens are not read: a token of the vocabulary keeps its id (hello, 4), and a new
        // one takes the next id after the vocabulary and the other added tokens (new1 5, new2 6).
        const string Added = """
            [{ "id": 0, "content": "hello", "single_word": false, "lstrip": false, "rstrip": false, "normalized": false, "special": false },
             { "id": 0, "content": "new1", "single_word": false, "lstrip": false, "rstrip": false, "normalized": false, "special": false },
             { "id": 0, "content": "new2", "single_word": false, "lstrip": false, "rstrip": false, "normalized": false, "special": false }]
            """;

        var ids = Pair(WordPiece("null", """{ "[PAD]": 0, "[UNK]": 1, "[CLS]": 2, "[SEP]": 3, "hello": 4 }""", Added), "new2 hello", "new1");

        Assert.Equal(new long[] { 2, 6, 4, 3, 5, 3 }, ids);
    }

    [Theory]
    // Hugging Face tokenizers writes the content as it is: "$$" and "$0" are not the substitutions of .NET.
    [InlineData("$$")]
    [InlineData("$0")]
    public void ReplacesTheRunsOfSpacesWithTheContentAsItIs(string content)
    {
        Assert.Equal($"x{content}y", new ReplaceNormalizer(null, runsOfSpaces: true, content).Normalize("x  y"));
    }

    [Theory]
    [InlineData("""{ "type": "ByteLevel" }""", BertWords)]
    [InlineData("null", """{ "type": "Digits", "individual_digits": true }""")]
    public void RefusesAPartThatItDoesNotReproduce(string normalizer, string preTokenizer)
    {
        // A part that could give other ids than Hugging Face tokenizers throws, instead of being skipped.
        Assert.Throws<NotSupportedException>(() => Pair(WordPiece(normalizer, Vocabulary, "[]", preTokenizer), "Hello", "Caf\u00e9"));
    }

    private static string WordPiece(string normalizer, string vocabulary, string addedTokens, string preTokenizer = BertWords)
        => $$"""
            {
              "version": "1.0", "truncation": null, "padding": null, "decoder": null,
              "added_tokens": {{addedTokens}},
              "normalizer": {{normalizer}},
              "pre_tokenizer": {{preTokenizer}},
              "post_processor": {{BertPair}},
              "model": { "type": "WordPiece", "unk_token": "[UNK]", "continuing_subword_prefix": "##", "max_input_chars_per_word": 100,
                "vocab": {{vocabulary}} }
            }
            """;

    // The pair as CrossEncoderReranker prepares it from tokenizer.json named alone.
    private static long[] Pair(string tokenizerJson, string query, string passage)
    {
        string folder = Path.Combine(Path.GetTempPath(), "dataretrieval-tokenizer-json-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "tokenizer.json");
            File.WriteAllText(path, tokenizerJson);
            return TokenizerFactory.CreatePairTokenizer(path, 64).TokenizePairs([query], [passage]).TokenIds[0];
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
