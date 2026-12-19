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
