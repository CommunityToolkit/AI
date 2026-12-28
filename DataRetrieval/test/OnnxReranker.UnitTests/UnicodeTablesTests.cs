// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

// Characters on which the Unicode data of a .NET runtime is not that of Hugging Face tokenizers. The expected results
// are those of tokenizers 0.23.3.
public class UnicodeTablesTests
{
    [Theory]
    // clean_text keeps U+0378, which is not assigned.
    [InlineData("clean_text", "a\u0378b", "a\u0378b")]
    // strip_accents keeps U+0897, a mark of Unicode 16.
    [InlineData("strip_accents", "a\u0897b", "a\u0897b")]
    // StripAccents keeps it too, and removes U+1CF2, a letter for .NET that an older Unicode had as a mark.
    [InlineData("StripAccents", "a\u0897b\u1CF2", "a\u0897b")]
    // Lowercase knows U+1C89 and U+10D50 of Unicode 16, and the Georgian capitals of Unicode 11.
    [InlineData("Lowercase", "\u1C89\U00010D50\u1C90", "\u1C8A\U00010D70\u10D0")]
    // NFKC keeps U+32FF, which came with Unicode 12.1.
    [InlineData("NFKC", "\u32FF", "\u32FF")]
    public void NormalizesAsHuggingFaceTokenizers(string normalizer, string text, string expected)
    {
        TextNormalizer instance = normalizer switch
        {
            "clean_text" => new BertNormalizer(cleanText: true, handleChineseChars: false, stripAccents: false, lowerCase: false),
            "strip_accents" => new BertNormalizer(cleanText: false, handleChineseChars: false, stripAccents: true, lowerCase: false),
            "StripAccents" => new StripAccentsNormalizer(),
            "Lowercase" => new LowercaseNormalizer(),
            _ => new UnicodeFormNormalizer(compatibility: true, compose: true),
        };

        Assert.Equal(expected, instance.Normalize(text));
    }

    [Fact]
    public void SplitsThePunctuationAsHuggingFaceTokenizers()
    {
        // U+061D is punctuation for .NET 10 and not for tokenizers, U+166D the other way round.
        var words = new List<string>();
        new BertWordSplitter().Split("a\u061Db a\u166Db", words);

        Assert.Equal(["a\u061Db", "a", "\u166D", "b"], words);
    }

    [Theory]
    // Two spaces before a word: one alone, and one with the word. Three white space characters: two, then one.
    [InlineData("Hello  world's\n\n\tok 123 \u2167!!", new[] { "Hello", " ", " world", "'s", "\n\n", "\t", "ok", " 123", " \u2167", "!!" })]
    [InlineData("they'll  'LL x'd", new[] { "they", "'ll", " ", " '", "LL", " x", "'d" })]
    // U+0560 is a letter since Unicode 11.
    [InlineData("a\u0560 b", new[] { "a\u0560", " b" })]
    public void FindsTheWordsOfTheByteLevelPreTokenizer(string text, string[] words)
    {
        Assert.Equal(words, ByteLevelWords.Find(text).Select(word => text.Substring(word.Offset, word.Length)));
    }

    [Fact]
    public void TakesACircledLetterForAWordCharacter()
    {
        // A single_word token counts only between word boundaries, and Ⓐ is a word character for tokenizers, a symbol
        // for .NET.
        var matcher = new AddedTokenMatcher([("x", new AddedToken("x", 1, SingleWord: true))]);
        var tokens = new List<int>();
        matcher.Split("\u24B6x -x", (_, _) => { }, tokens.Add);

        Assert.Equal([1], tokens);
    }
}
