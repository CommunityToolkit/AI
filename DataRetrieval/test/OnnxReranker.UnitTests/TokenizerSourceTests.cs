// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

/// <summary>
/// The files a tokenizer is read from: a folder as transformers 5 reads it, a file named alone as itself.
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

    [Fact]
    public void ReadsTokenizerJsonAsItIsForAGenericClass()
    {
        // TokenizersBackend names no separators: they come from the pair template of tokenizer.json.
        InFolder([("tokenizer.json", CasedTokenizerJson), ("tokenizer_config.json", """{ "tokenizer_class": "TokenizersBackend" }""")], folder =>
        {
            Assert.Equal(((int?)2, (int?)3, false), TokenizerFactory.DiscoverSpecialTokens(folder));
            Assert.Equal(Cased, Pair(folder));
        });
    }

    [Fact]
    public void ReadsTheVocabularyOfTokenizerJsonForABertClass()
    {
        // As BertTokenizer of transformers 5: no vocab.txt is needed, and the configuration says whether to lower-case.
        InFolder([("tokenizer.json", CasedTokenizerJson), ("tokenizer_config.json", """{ "tokenizer_class": "BertTokenizerFast", "do_lower_case": false }""")], folder =>
        {
            Assert.Equal(Cased, Pair(folder));
            Assert.Equal(Cased, Pair(Path.Combine(folder, "tokenizer_config.json")));
        });
    }

    [Fact]
    public void LowerCasesForABertClassWithoutDoLowerCase()
    {
        // transformers 5 lower-cases by default for a BERT class, whatever the normalizer of tokenizer.json says;
        // tokenizer.json named alone is read as it is.
        InFolder([("tokenizer.json", CasedTokenizerJson), ("tokenizer_config.json", """{ "tokenizer_class": "BertTokenizer" }""")], folder =>
        {
            Assert.Equal(LowerCased, Pair(folder));
            Assert.Equal(Cased, Pair(Path.Combine(folder, "tokenizer.json")));
        });
    }

    [Fact]
    public void TakesTheSeparatorsOfTheConfigurationWithoutAPairTemplate()
    {
        string withoutTemplate = string.Join("\n", CasedTokenizerJson.Split('\n').Where(line => !line.Contains("post_processor")));
        Assert.DoesNotContain("post_processor", withoutTemplate);

        InFolder([("tokenizer.json", withoutTemplate), ("tokenizer_config.json", """{ "tokenizer_class": "TokenizersBackend", "cls_token": "[CLS]", "sep_token": "[SEP]" }""")], folder =>
        {
            Assert.Equal(((int?)2, (int?)3, false), TokenizerFactory.DiscoverSpecialTokens(folder));
            Assert.Equal(((int?)2, (int?)3, false), TokenizerFactory.DiscoverSpecialTokens(Path.Combine(folder, "tokenizer.json")));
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

            Assert.Equal(
                TokenizerFactory.LoadTokenizer(Path.Combine(folder, "tokenizer.json")).EncodeToIds("Hello world"),
                TokenizerFactory.LoadTokenizer(folder).EncodeToIds("Hello world"));
            Assert.Equal(((int?)50281, (int?)50282, false), TokenizerFactory.DiscoverSpecialTokens(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // The pair ("Hello", "hello") as CrossEncoderReranker prepares it from the path.
    private static long[] Pair(string path)
    {
        var (bos, sep, doubleSeparator) = TokenizerFactory.DiscoverSpecialTokens(path);
        return new TextPairTokenizer(
            TokenizerFactory.LoadTokenizer(path), 64, bos!.Value, sep!.Value, doubleSeparator,
            TokenizerFactory.DiscoverNormalization(path),
            TokenizerFactory.DiscoverAddedTokens(path),
            TokenizerFactory.DiscoverTrailingSpaceToken(path)).TokenizePairs(["Hello"], ["hello"]).TokenIds[0];
    }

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
