// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.Tokenizers;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

/// <summary>
/// Loads a Hugging Face tokenizer from a folder or a file, with the special tokens, the added tokens and the other
/// settings that go with it. Supports BERT/WordPiece, SentencePiece, and byte-level BPE tokenizers.
/// </summary>
/// <remarks>
/// A folder is read as transformers 5 reads it. With a tokenizer_config.json, its class decides: a BERT class takes
/// the vocabulary of tokenizer.json, or of vocab.txt without it, and its own settings; the other classes take
/// tokenizer.json as it is, or their vocabulary files without it. Without a tokenizer_config.json, tokenizer.json
/// decides, then vocab.txt, then a SentencePiece model. A file named alone is read alone, as Hugging Face tokenizers
/// reads a tokenizer.json. Every setting comes from the files the tokenizer is read from.
/// </remarks>
internal static class TokenizerFactory
{
    private const string TokenizerJsonName = "tokenizer.json";
    private const string ConfigName = "tokenizer_config.json";
    private const string VocabTxtName = "vocab.txt";

    // How a tokenizer is read: tokenizer.json as it is; a BERT class of tokenizer_config.json, with the vocabulary of
    // tokenizer.json or of vocab.txt; vocab.txt alone; a SentencePiece model; the vocab.json and merges.txt of a
    // byte-level BPE.
    private enum SourceKind
    {
        TokenizerJson,
        Bert,
        VocabTxt,
        SentencePieceModel,
        BpeFiles,
    }

    // The file a tokenizer is read from, and the tokenizer_config.json and the class that go with it, if any.
    private sealed record Source(SourceKind Kind, string File, string? ConfigPath, string TokenizerClass);

    /// <summary>
    /// Loads a tokenizer from the given path: a folder, or a tokenizer.json, tokenizer_config.json, vocab.txt or
    /// SentencePiece model.
    /// </summary>
    public static Tokenizer LoadTokenizer(string path)
    {
        var source = Resolve(path);
        return source.Kind switch
        {
            SourceKind.TokenizerJson => LoadFromHuggingFaceTokenizerJson(source.File),
            SourceKind.Bert => LoadBert(source),
            SourceKind.BpeFiles => LoadBpeFromDirectory(Path.GetDirectoryName(source.File) ?? string.Empty),
            _ => LoadFromVocabFile(source.File),
        };
    }

    /// <summary>
    /// Returns the BOS (CLS) and SEP token IDs of the tokenizer that <see cref="LoadTokenizer"/> loads from the same path,
    /// and whether the model puts two separators between the texts (RoBERTa family).
    /// </summary>
    public static (int? BosTokenId, int? SepTokenId, bool DoubleSeparator) DiscoverSpecialTokens(string tokenizerPath)
    {
        var source = Resolve(tokenizerPath);
        switch (source.Kind)
        {
            case SourceKind.VocabTxt:
                return (VocabTxtId(source.File, "[CLS]"), VocabTxtId(source.File, "[SEP]"), false);

            case SourceKind.TokenizerJson:
                // The pair template of tokenizer.json, as Hugging Face tokenizers encodes a pair; the configuration
                // without it.
                var pair = PairOf(source.File);
                if (pair.BosTokenId != null && pair.SepTokenId != null)
                    return pair;

                return source.ConfigPath != null ? PairOfClass(source) : (null, null, false);

            default:
                return source.ConfigPath != null ? PairOfClass(source) : (null, null, false);
        }
    }

    // The separators of a class of tokenizer_config.json: the tokens the configuration names, or those of the class,
    // with their ids in the configuration, then in the files the tokenizer is read from, then in the vocabularies
    // the class was trained with.
    private static (int? BosTokenId, int? SepTokenId, bool DoubleSeparator) PairOfClass(Source source)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(source.ConfigPath!));
        var config = doc.RootElement;

        (string? defaultCls, string? defaultSep, int? defaultBos, int? defaultSepId) = source.TokenizerClass switch
        {
            "BertTokenizer" or "DistilBertTokenizer" => ("[CLS]", "[SEP]", (int?)101, (int?)102),
            "RobertaTokenizer" or "GPT2Tokenizer" or "XLMRobertaTokenizer" or "CamembertTokenizer" => ("<s>", "</s>", (int?)0, (int?)2),
            "DebertaTokenizer" or "DebertaV2Tokenizer" => ("[CLS]", "[SEP]", (int?)1, (int?)2),
            _ => ((string?)null, (string?)null, (int?)null, (int?)null)
        };
        var clsText = TokenText(config, "cls_token") ?? defaultCls;
        var sepText = TokenText(config, "sep_token") ?? defaultSep;

        int? bosId = DecoderId(config, clsText) ?? SourceTokenId(source, clsText) ?? defaultBos;
        int? sepId = DecoderId(config, sepText) ?? SourceTokenId(source, sepText) ?? defaultSepId;
        bool doubleSep = source.TokenizerClass is "RobertaTokenizer" or "GPT2Tokenizer" or "XLMRobertaTokenizer" or "CamembertTokenizer";

        return (bosId, sepId, doubleSep);
    }

    // The id of a token in the file a tokenizer is read from: the added tokens and the vocabulary of tokenizer.json,
    // a line of vocab.txt, or an entry of vocab.json.
    private static int? SourceTokenId(Source source, string? token)
    {
        if (token == null)
            return null;

        if (source.Kind is SourceKind.TokenizerJson || IsTokenizerJson(source.File))
        {
            using var tokenizerJson = JsonDocument.Parse(File.ReadAllText(source.File));
            return FindAddedTokenId(tokenizerJson.RootElement, token) ?? VocabularyId(tokenizerJson.RootElement, token);
        }

        if (source.Kind is SourceKind.Bert or SourceKind.VocabTxt)
            return VocabTxtId(source.File, token);

        if (source.Kind is SourceKind.BpeFiles)
        {
            using var vocab = JsonDocument.Parse(File.ReadAllText(source.File));
            return vocab.RootElement.TryGetProperty(token, out var id) && id.ValueKind == JsonValueKind.Number ? id.GetInt32() : null;
        }

        return null;
    }

    // The id of a token in the added_tokens_decoder of tokenizer_config.json.
    private static int? DecoderId(JsonElement config, string? token)
    {
        if (token == null || !config.TryGetProperty("added_tokens_decoder", out var decoder) || decoder.ValueKind != JsonValueKind.Object)
            return null;

        foreach (var entry in decoder.EnumerateObject())
        {
            if (int.TryParse(entry.Name, out int id) && entry.Value.TryGetProperty("content", out var content) && content.GetString() == token)
                return id;
        }

        return null;
    }

    // The id of a token of a vocab.txt: its line, counted from 0.
    private static int? VocabTxtId(string vocabTxtPath, string token)
    {
        int id = 0;
        foreach (var line in File.ReadLines(vocabTxtPath))
        {
            if (line.TrimEnd('\r') == token)
                return id;
            id++;
        }

        return null;
    }

    // The separators of the post_processor of a tokenizer.json, which is where Hugging Face tokenizers declare how
    // a pair of texts is encoded.
    private static (int? BosTokenId, int? SepTokenId, bool DoubleSeparator) PairOf(string tokenizerJsonPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(tokenizerJsonPath));
        return doc.RootElement.TryGetProperty("post_processor", out var processor) ? FromPostProcessor(processor) : (null, null, false);
    }

    private static (int? BosTokenId, int? SepTokenId, bool DoubleSeparator) FromPostProcessor(JsonElement processor)
    {
        if (processor.ValueKind != JsonValueKind.Object)
            return (null, null, false);

        var type = processor.TryGetProperty("type", out var t) ? t.GetString() : null;
        switch (type)
        {
            case "Sequence" when processor.TryGetProperty("processors", out var items):
                foreach (var item in items.EnumerateArray())
                {
                    var found = FromPostProcessor(item);
                    if (found.BosTokenId != null && found.SepTokenId != null)
                        return found;
                }

                return (null, null, false);

            // "cls": ["<s>", 0], "sep": ["</s>", 2]; RoBERTa puts two separators between the texts.
            case "BertProcessing" or "RobertaProcessing":
                return (processor.GetProperty("cls")[1].GetInt32(), processor.GetProperty("sep")[1].GetInt32(), type == "RobertaProcessing");

            // The pair template: [CLS] $A [SEP] $B [SEP], or <s> $A </s> </s> $B </s>.
            case "TemplateProcessing" when processor.TryGetProperty("pair", out var pair) && processor.TryGetProperty("special_tokens", out var specials):
                int? Id(JsonElement item) =>
                    item.TryGetProperty("SpecialToken", out var special)
                    && specials.TryGetProperty(special.GetProperty("id").GetString()!, out var token)
                        ? token.GetProperty("ids")[0].GetInt32()
                        : null;
                bool IsSequence(JsonElement item, string id) =>
                    item.TryGetProperty("Sequence", out var sequence) && sequence.GetProperty("id").GetString() == id;

                var items2 = pair.EnumerateArray().ToList();
                int a = items2.FindIndex(i => IsSequence(i, "A"));
                int b = items2.FindIndex(i => IsSequence(i, "B"));
                if (a <= 0 || b <= a + 1)
                    return (null, null, false);

                return (Id(items2[a - 1]), Id(items2[a + 1]), b - a - 1 >= 2);

            default:
                return (null, null, false);
        }
    }

    /// <summary>
    /// Returns the Unicode normalization that the "normalizer" of a tokenizer.json applies, when the
    /// tokenizer created from it does not apply it by itself (byte-level BPE).
    /// </summary>
    public static NormalizationForm? DiscoverNormalization(string tokenizerPath)
    {
        var source = Resolve(tokenizerPath);
        if (source.Kind != SourceKind.TokenizerJson)
            return null;

        using var doc = JsonDocument.Parse(File.ReadAllText(source.File));
        if (!IsByteLevelBpe(doc.RootElement) || !doc.RootElement.TryGetProperty("normalizer", out var normalizer))
            return null;

        return FindNormalization(normalizer);
    }

    private static NormalizationForm? FindNormalization(JsonElement normalizer)
    {
        if (normalizer.ValueKind != JsonValueKind.Object)
            return null;

        var type = normalizer.TryGetProperty("type", out var t) ? t.GetString() : null;
        if (type == "Sequence" && normalizer.TryGetProperty("normalizers", out var items))
        {
            foreach (var item in items.EnumerateArray())
            {
                if (FindNormalization(item) is { } form)
                    return form;
            }

            return null;
        }

        return type switch
        {
            "NFC" => NormalizationForm.FormC,
            "NFD" => NormalizationForm.FormD,
            "NFKC" => NormalizationForm.FormKC,
            "NFKD" => NormalizationForm.FormKD,
            _ => null
        };
    }

    /// <summary>
    /// The tokens matched in a text before the model: the added tokens of tokenizer.json, special or not (ModernBERT
    /// has runs of spaces among them); for a BERT class, also those of tokenizer_config.json and the special tokens
    /// of BERT; for a vocab.txt alone, the special tokens of BERT; otherwise those of tokenizer_config.json.
    /// </summary>
    public static IReadOnlyList<AddedToken> DiscoverAddedTokens(string tokenizerPath)
    {
        var source = Resolve(tokenizerPath);
        switch (source.Kind)
        {
            case SourceKind.TokenizerJson:
                return TokenizerJsonAddedTokens(source.File);

            case SourceKind.VocabTxt:
                return BertSpecialTokens(token => VocabTxtId(source.File, token));

            case SourceKind.Bert:
                // As the BERT tokenizer of transformers, which matches the special tokens of the class in any case.
                var listed = IsTokenizerJson(source.File) ? TokenizerJsonAddedTokens(source.File) : ConfigAddedTokens(source.ConfigPath!);
                return listed.Count > 0 ? listed : BertSpecialTokens(token => SourceTokenId(source, token));

            default:
                return source.ConfigPath != null ? ConfigAddedTokens(source.ConfigPath) : [];
        }
    }

    private static IReadOnlyList<AddedToken> TokenizerJsonAddedTokens(string tokenizerJsonPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(tokenizerJsonPath));
        return doc.RootElement.TryGetProperty("added_tokens", out var added) && added.ValueKind == JsonValueKind.Array
            ? [.. added.EnumerateArray()
                .Where(token => token.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number)
                .Select(token => ReadAddedToken(token, token.GetProperty("id").GetInt32()))
                .OfType<AddedToken>()]
            : [];
    }

    private static IReadOnlyList<AddedToken> ConfigAddedTokens(string configPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
        return doc.RootElement.TryGetProperty("added_tokens_decoder", out var decoder) && decoder.ValueKind == JsonValueKind.Object
            ? [.. decoder.EnumerateObject()
                .Where(entry => int.TryParse(entry.Name, out _))
                .Select(entry => ReadAddedToken(entry.Value, int.Parse(entry.Name)))
                .OfType<AddedToken>()]
            : [];
    }

    // The special tokens of BERT found in a vocabulary, as transformers has them.
    private static IReadOnlyList<AddedToken> BertSpecialTokens(Func<string, int?> idOf)
        => [.. new[] { "[PAD]", "[UNK]", "[CLS]", "[SEP]", "[MASK]" }
            .Select(token => (Token: token, Id: idOf(token)))
            .Where(found => found.Id != null)
            .Select(found => new AddedToken(found.Token, found.Id!.Value))];

    /// <summary>
    /// The id of the token that the Metaspace pre-tokenizer of tokenizer.json gives a text that ends with white
    /// space, "▁" for XLM-RoBERTa: Hugging Face tokenizers keeps it, the SentencePiece tokenizer of
    /// Microsoft.ML.Tokenizers 3.0.0 does not (https://github.com/dotnet/machinelearning/pull/8053). Null without
    /// Metaspace, when white space is split off before it, or when the normalizer strips the end of the text, as the
    /// one of DeBERTa-v3.
    /// </summary>
    public static int? DiscoverTrailingSpaceToken(string tokenizerPath)
    {
        var source = Resolve(tokenizerPath);
        if (source.Kind != SourceKind.TokenizerJson)
            return null;

        using var doc = JsonDocument.Parse(File.ReadAllText(source.File));
        var root = doc.RootElement;
        if (!root.TryGetProperty("pre_tokenizer", out var preTokenizer) || FindMetaspace(preTokenizer) is not { } metaspace)
            return null;

        if (root.TryGetProperty("normalizer", out var normalizer) && StripsTheEnd(normalizer))
            return null;

        var replacement = metaspace.TryGetProperty("replacement", out var r) && r.GetString() is { Length: > 0 } text ? text : "▁";
        return VocabularyId(root, replacement);
    }

    // Metaspace alone, or in a Sequence without a white space split before it.
    private static JsonElement? FindMetaspace(JsonElement preTokenizer)
    {
        var type = preTokenizer.ValueKind == JsonValueKind.Object && preTokenizer.TryGetProperty("type", out var t) ? t.GetString() : null;
        if (type == "Metaspace")
            return preTokenizer;

        if (type == "Sequence" && preTokenizer.TryGetProperty("pretokenizers", out var items))
        {
            foreach (var item in items.EnumerateArray())
            {
                var itemType = item.TryGetProperty("type", out var it) ? it.GetString() : null;
                if (itemType is "WhitespaceSplit" or "Whitespace")
                    return null;
                if (itemType == "Metaspace")
                    return item;
            }
        }

        return null;
    }

    // A Strip normalizer that removes the white space at the end, alone or in a Sequence.
    private static bool StripsTheEnd(JsonElement normalizer)
    {
        var type = normalizer.ValueKind == JsonValueKind.Object && normalizer.TryGetProperty("type", out var t) ? t.GetString() : null;
        if (type == "Strip")
            return OptionalBoolean(normalizer, "strip_right") ?? true;

        return type == "Sequence" && normalizer.TryGetProperty("normalizers", out var items)
            && items.EnumerateArray().Any(StripsTheEnd);
    }

    // The id of a token of the vocabulary of the model: its place in a Unigram vocabulary, or its value in a map.
    private static int? VocabularyId(JsonElement tokenizerJson, string token)
    {
        if (!tokenizerJson.TryGetProperty("model", out var model) || !model.TryGetProperty("vocab", out var vocab))
            return null;

        if (vocab.ValueKind == JsonValueKind.Object)
            return vocab.TryGetProperty(token, out var id) ? id.GetInt32() : null;

        if (vocab.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (var entry in vocab.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Array && entry[0].GetString() == token)
                    return index;
                index++;
            }
        }

        return null;
    }

    private static AddedToken? ReadAddedToken(JsonElement token, int id)
        => token.ValueKind == JsonValueKind.Object && token.TryGetProperty("content", out var content) && content.GetString() is { Length: > 0 } text
            ? new AddedToken(text, id, OptionalBoolean(token, "lstrip") ?? false, OptionalBoolean(token, "rstrip") ?? false, OptionalBoolean(token, "single_word") ?? false)
            : null;

    private static int? FindAddedTokenId(JsonElement tokenizerJson, string? content)
    {
        if (content == null || !tokenizerJson.TryGetProperty("added_tokens", out var addedTokens))
            return null;

        foreach (var token in addedTokens.EnumerateArray())
        {
            if (token.TryGetProperty("content", out var c) && c.GetString() == content
                && token.TryGetProperty("id", out var id))
                return id.GetInt32();
        }

        return null;
    }

    // The file a tokenizer is read from, for a folder or a file.
    private static Source Resolve(string path)
    {
        if (Directory.Exists(path))
        {
            var configPath = Path.Combine(path, ConfigName);
            return File.Exists(configPath) ? ResolveConfig(configPath) : ResolveFolderWithoutConfig(path);
        }

        var fileName = Path.GetFileName(path);
        if (fileName.Equals(ConfigName, StringComparison.OrdinalIgnoreCase))
            return ResolveConfig(path);

        // A tokenizer.json named alone is read alone; the configuration next to it only names its separators when
        // it has no pair template.
        if (fileName.Equals(TokenizerJsonName, StringComparison.OrdinalIgnoreCase))
        {
            var configPath = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, ConfigName);
            return File.Exists(configPath)
                ? new Source(SourceKind.TokenizerJson, path, configPath, ReadTokenizerClass(configPath))
                : new Source(SourceKind.TokenizerJson, path, null, string.Empty);
        }

        return Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase)
            ? new Source(SourceKind.VocabTxt, path, null, string.Empty)
            : new Source(SourceKind.SentencePieceModel, path, null, string.Empty);
    }

    // A folder with a tokenizer_config.json, as transformers 5 reads it: the class decides.
    private static Source ResolveConfig(string configPath)
    {
        var directory = Path.GetDirectoryName(configPath)
            ?? throw new ArgumentException($"Cannot determine directory for config: {configPath}");
        var tokenizerClass = ReadTokenizerClass(configPath);
        var tokenizerJson = Path.Combine(directory, TokenizerJsonName);
        var readableType = File.Exists(tokenizerJson) ? ReadableModelType(tokenizerJson) : null;

        switch (tokenizerClass)
        {
            // The vocabulary of tokenizer.json, or of vocab.txt without it, with the settings of the configuration.
            case "BertTokenizer" or "DistilBertTokenizer":
                if (readableType == "WordPiece")
                    return new Source(SourceKind.Bert, tokenizerJson, configPath, tokenizerClass);

                var vocabTxt = Path.Combine(directory, VocabTxtName);
                return File.Exists(vocabTxt)
                    ? new Source(SourceKind.Bert, vocabTxt, configPath, tokenizerClass)
                    : throw new FileNotFoundException($"BERT tokenizer requires vocab.txt, or a tokenizer.json with a WordPiece model, in '{directory}'.");

            // tokenizer.json has the ids of the vocabulary of the model. The SentencePiece model of XLM-RoBERTa and
            // CamemBERT numbers its pieces differently (fairseq shifted them), so they need tokenizer.json.
            case "XLMRobertaTokenizer" or "CamembertTokenizer" or "LlamaTokenizer" or "T5Tokenizer" or "AlbertTokenizer"
                or "DebertaTokenizer" or "DebertaV2Tokenizer":
                if (readableType == "Unigram")
                    return new Source(SourceKind.TokenizerJson, tokenizerJson, configPath, tokenizerClass);

                if (tokenizerClass is "XLMRobertaTokenizer" or "CamembertTokenizer")
                    throw ShiftedIds(directory);

                var candidates = new[] { "sentencepiece.bpe.model", "tokenizer.model", "spiece.model", "spm.model" };
                var model = candidates.Select(candidate => Path.Combine(directory, candidate)).FirstOrDefault(File.Exists);
                return model != null
                    ? new Source(SourceKind.SentencePieceModel, model, configPath, tokenizerClass)
                    : throw new FileNotFoundException($"SentencePiece tokenizer requires one of [{string.Join(", ", candidates)}] in '{directory}'.");

            case "GPT2Tokenizer" or "RobertaTokenizer":
                return readableType == "BPE"
                    ? new Source(SourceKind.TokenizerJson, tokenizerJson, configPath, tokenizerClass)
                    : new Source(SourceKind.BpeFiles, Path.Combine(directory, "vocab.json"), configPath, tokenizerClass);

            // A generic class, such as TokenizersBackend or PreTrainedTokenizerFast, reads tokenizer.json as it is.
            default:
                if (File.Exists(tokenizerJson))
                    return new Source(SourceKind.TokenizerJson, tokenizerJson, configPath, tokenizerClass);

                throw string.IsNullOrEmpty(tokenizerClass)
                    ? new InvalidOperationException($"No tokenizer_class found in {configPath}. Cannot auto-detect tokenizer type.")
                    : new NotSupportedException(
                        $"Unsupported tokenizer_class '{tokenizerClass}' in {configPath}. " +
                        $"Supported: BertTokenizer, DebertaV2Tokenizer, XLMRobertaTokenizer, LlamaTokenizer, GPT2Tokenizer, RobertaTokenizer, " +
                        $"and any class with a tokenizer.json.");
        }
    }

    // A folder without a tokenizer_config.json: tokenizer.json, then vocab.txt, then a SentencePiece model.
    private static Source ResolveFolderWithoutConfig(string directory)
    {
        var tokenizerJson = Path.Combine(directory, TokenizerJsonName);
        if (File.Exists(tokenizerJson) && ReadableModelType(tokenizerJson) != null)
            return new Source(SourceKind.TokenizerJson, tokenizerJson, null, string.Empty);

        var vocabTxt = Path.Combine(directory, VocabTxtName);
        if (File.Exists(vocabTxt))
            return new Source(SourceKind.VocabTxt, vocabTxt, null, string.Empty);

        foreach (var candidate in new[] { "tokenizer.model", "sentencepiece.bpe.model", "spm.model" })
        {
            var model = Path.Combine(directory, candidate);
            if (File.Exists(model))
                return new Source(SourceKind.SentencePieceModel, model, null, string.Empty);
        }

        if (File.Exists(tokenizerJson))
            return new Source(SourceKind.TokenizerJson, tokenizerJson, null, string.Empty);

        throw new FileNotFoundException(
            $"No tokenizer_config.json or known vocab file found in '{directory}'. " +
            $"Expected one of: tokenizer_config.json, tokenizer.json, vocab.txt, tokenizer.model, sentencepiece.bpe.model, spm.model.");
    }

    // The tokenizer_class of a tokenizer_config.json, without the "Fast" of the fast tokenizers of transformers 4.
    private static string ReadTokenizerClass(string configPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
        var tokenizerClass = doc.RootElement.TryGetProperty("tokenizer_class", out var tc) ? tc.GetString() ?? "" : "";
        return tokenizerClass.EndsWith("Fast", StringComparison.Ordinal) ? tokenizerClass[..^4] : tokenizerClass;
    }

    private static bool IsTokenizerJson(string path)
        => Path.GetFileName(path).Equals(TokenizerJsonName, StringComparison.OrdinalIgnoreCase);

    // As the BertTokenizer of transformers 5: the vocabulary of tokenizer.json, or of vocab.txt without it, lower-cased
    // unless do_lower_case is false, and the accents stripped when lower-casing unless strip_accents says otherwise.
    private static Tokenizer LoadBert(Source source)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(source.ConfigPath!));
        var config = doc.RootElement;
        bool lowerCase = OptionalBoolean(config, "do_lower_case") ?? true;
        bool stripAccents = OptionalBoolean(config, "strip_accents") ?? lowerCase;
        bool chineseCharacters = OptionalBoolean(config, "tokenize_chinese_chars") ?? true;
        var normalizer = new BertTextNormalizer(cleanText: true, chineseCharacters, stripAccents, lowerCase);
        var unknownToken = TokenText(config, "unk_token") ?? "[UNK]";

        if (!IsTokenizerJson(source.File))
        {
            using var vocabTxt = File.OpenRead(source.File);
            return CreateWordPiece(vocabTxt, normalizer, unknownToken);
        }

        using var tokenizerJson = JsonDocument.Parse(File.ReadAllText(source.File));
        using var vocab = WordPieceVocabulary(tokenizerJson.RootElement.GetProperty("model"));
        return CreateWordPiece(vocab, normalizer, unknownToken);
    }

    // A BERT tokenizer with the BertNormalizer and the BertPreTokenizer of Hugging Face tokenizers. BertTokenizer of
    // Microsoft.ML.Tokenizers 3.0.0 is not used: it drops symbols such as "=", "+" and emoji, and it joins the words
    // around a tab or a new line. https://github.com/dotnet/machinelearning/pull/7820 fixes it after 3.0.0.
    private static Tokenizer CreateWordPiece(Stream vocab, BertTextNormalizer normalizer, string unknownToken, string prefix = "##", int maxInputCharsPerWord = 100)
        => WordPieceTokenizer.Create(vocab, new WordPieceOptions
        {
            Normalizer = normalizer,
            PreTokenizer = new BertWordSplitter(),
            UnknownToken = unknownToken,
            ContinuingSubwordPrefix = prefix,
            MaxInputCharsPerWord = maxInputCharsPerWord,
        });

    // The vocabulary of the WordPiece model of a tokenizer.json, as the lines of a vocab.txt.
    private static MemoryStream WordPieceVocabulary(JsonElement model)
    {
        var vocab = new StringBuilder();
        foreach (var entry in model.GetProperty("vocab").EnumerateObject().OrderBy(e => e.Value.GetInt32()))
            vocab.Append(entry.Name).Append('\n');

        return new MemoryStream(Encoding.UTF8.GetBytes(vocab.ToString()));
    }

    // A token of tokenizer_config.json, written as a string or as an added token with its content.
    private static string? TokenText(JsonElement config, string name)
        => !config.TryGetProperty(name, out var token) ? null
            : token.ValueKind == JsonValueKind.String ? token.GetString()
            : token.ValueKind == JsonValueKind.Object && token.TryGetProperty("content", out var content) ? content.GetString()
            : null;

    // A JSON true or false; null when the property is missing or null.
    private static bool? OptionalBoolean(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? value.ValueKind == JsonValueKind.True
                : null;

    // The type of the model of a tokenizer.json that this factory reads: Unigram, WordPiece or BPE (byte-level only).
    private static string? ReadableModelType(string tokenizerJson)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(tokenizerJson));
        var root = doc.RootElement;
        var type = root.TryGetProperty("model", out var model) && model.TryGetProperty("type", out var t) ? t.GetString() : null;
        return type is "Unigram" or "WordPiece" || (type == "BPE" && IsByteLevelBpe(root)) ? type : null;
    }

    private static NotSupportedException ShiftedIds(string directory)
        => new($"The SentencePiece model in '{directory}' numbers its pieces differently from the vocabulary of the model " +
            "(XLM-RoBERTa and CamemBERT, from fairseq). Add the tokenizer.json of the model.");

    private static Tokenizer LoadBpeFromDirectory(string directory)
    {
        var vocabJson = Path.Combine(directory, "vocab.json");
        var mergesPath = Path.Combine(directory, "merges.txt");

        if (!File.Exists(vocabJson))
            throw new FileNotFoundException($"BPE tokenizer requires vocab.json in '{directory}'.");
        if (!File.Exists(mergesPath))
            throw new FileNotFoundException($"BPE tokenizer requires merges.txt in '{directory}'.");

        using var vocab = JsonDocument.Parse(File.ReadAllText(vocabJson));
        var merges = File.ReadAllLines(mergesPath).Where(line => line.Length > 0 && !line.StartsWith("#version", StringComparison.Ordinal));
        return CreateByteLevelBpe(vocab.RootElement, merges, addPrefixSpace: false);
    }

    private static Tokenizer LoadFromHuggingFaceTokenizerJson(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        var model = root.GetProperty("model");
        var type = model.TryGetProperty("type", out var t) ? t.GetString() : null;

        return type switch
        {
            "BPE" when IsByteLevelBpe(root) => LoadByteLevelBpe(root, model),
            "Unigram" => LoadUnigram(path),
            "WordPiece" => LoadWordPiece(root, model),
            _ => throw new NotSupportedException(
                $"The tokenizer.json in '{path}' has a '{type}' model, which is not supported for cross-encoder reranking. " +
                "Supported: byte-level BPE, Unigram and WordPiece.")
        };
    }

    private static bool IsByteLevelBpe(JsonElement tokenizerJson)
        => tokenizerJson.TryGetProperty("model", out var model)
            && model.TryGetProperty("type", out var type) && type.GetString() == "BPE"
            && tokenizerJson.TryGetProperty("pre_tokenizer", out var preTokenizer)
            && FindByteLevel(preTokenizer) is not null;

    private static JsonElement? FindByteLevel(JsonElement preTokenizer)
    {
        if (preTokenizer.ValueKind != JsonValueKind.Object)
            return null;

        var type = preTokenizer.TryGetProperty("type", out var t) ? t.GetString() : null;
        if (type == "ByteLevel")
            return preTokenizer;

        if (type == "Sequence" && preTokenizer.TryGetProperty("pretokenizers", out var items))
        {
            foreach (var item in items.EnumerateArray())
            {
                if (FindByteLevel(item) is { } byteLevel)
                    return byteLevel;
            }
        }

        return null;
    }

    // Byte-level BPE (GPT-2, RoBERTa, ModernBERT): the vocabulary and the merges of tokenizer.json.
    private static Tokenizer LoadByteLevelBpe(JsonElement root, JsonElement model)
    {
        var byteLevel = FindByteLevel(root.GetProperty("pre_tokenizer"))!.Value;
        var addPrefixSpace = byteLevel.TryGetProperty("add_prefix_space", out var aps) && aps.GetBoolean();

        // Older files write a merge as "a b", newer ones as ["a", "b"].
        var merges = model.GetProperty("merges").EnumerateArray()
            .Select(merge => merge.ValueKind == JsonValueKind.Array ? $"{merge[0].GetString()} {merge[1].GetString()}" : merge.GetString()!);
        return CreateByteLevelBpe(model.GetProperty("vocab"), merges, addPrefixSpace);
    }

    // The words of the ByteLevel pre-tokenizer of Hugging Face, the regular expression of GPT-2.
    private static readonly Regex ByteLevelWords = new(
        @"'s|'t|'re|'ve|'m|'ll|'d| ?\p{L}+| ?\p{N}+| ?[^\s\p{L}\p{N}]+|\s+(?!\S)|\s+", RegexOptions.Compiled);

    // A plain byte-level BPE. CodeGenTokenizer is not used: it gives runs of spaces and tabs ids of its own,
    // which are other tokens for these models.
    private static Tokenizer CreateByteLevelBpe(JsonElement vocab, IEnumerable<string> merges, bool addPrefixSpace)
        => BpeTokenizer.Create(new BpeOptions(vocab.EnumerateObject().Select(entry => new KeyValuePair<string, int>(entry.Name, entry.Value.GetInt32())).ToList())
        {
            Merges = merges.ToList(),
            ByteLevel = true,
            PreTokenizer = new RegexPreTokenizer(ByteLevelWords, null),
            Normalizer = addPrefixSpace ? new PrefixSpaceNormalizer() : null,
        });

    // The add_prefix_space of the ByteLevel pre-tokenizer: a space before a text that does not start with one.
    private sealed class PrefixSpaceNormalizer : Normalizer
    {
        public override string Normalize(string original)
            => original.Length > 0 && original[0] != ' ' ? " " + original : original;

        public override string Normalize(ReadOnlySpan<char> original) => Normalize(original.ToString());
    }

    private static Tokenizer LoadUnigram(string path)
    {
        using var stream = File.OpenRead(path);
        return SentencePieceTokenizer.CreateFromTokenizerJson(stream, addBeginningOfSentence: false, addEndOfSentence: false);
    }

    // The WordPiece model of a tokenizer.json, with its own BertNormalizer.
    private static Tokenizer LoadWordPiece(JsonElement root, JsonElement model)
    {
        // As the BertNormalizer of tokenizers: strip_accents null strips them when lower-casing.
        var normalizer = root.TryGetProperty("normalizer", out var n) ? n : default;
        bool lowerCase = OptionalBoolean(normalizer, "lowercase") ?? true;
        bool stripAccents = OptionalBoolean(normalizer, "strip_accents") ?? lowerCase;
        bool cleanText = OptionalBoolean(normalizer, "clean_text") ?? true;
        bool chineseCharacters = OptionalBoolean(normalizer, "handle_chinese_chars") ?? true;

        using var stream = WordPieceVocabulary(model);
        return CreateWordPiece(
            stream,
            new BertTextNormalizer(cleanText, chineseCharacters, stripAccents, lowerCase),
            model.TryGetProperty("unk_token", out var unknown) && unknown.GetString() is { Length: > 0 } unknownToken ? unknownToken : "[UNK]",
            model.TryGetProperty("continuing_subword_prefix", out var prefix) && prefix.GetString() is { } prefixText ? prefixText : "##",
            model.TryGetProperty("max_input_chars_per_word", out var max) && max.ValueKind == JsonValueKind.Number ? max.GetInt32() : 100);
    }

    private static Tokenizer LoadFromVocabFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (Path.GetFileName(path).Equals("sentencepiece.bpe.model", StringComparison.OrdinalIgnoreCase))
            throw ShiftedIds(Path.GetDirectoryName(path) ?? path);

        using var stream = File.OpenRead(path);
        return ext switch
        {
            // The defaults of the BertTokenizer of transformers: lower-cased, with the accents stripped.
            ".txt" => CreateWordPiece(stream, new BertTextNormalizer(cleanText: true, handleChineseChars: true, stripAccents: true, lowerCase: true), "[UNK]"),
            // Without the beginning-of-sentence token: the pair tokenizer adds the special tokens itself.
            ".model" => SentencePieceTokenizer.Create(stream, addBeginningOfSentence: false, addEndOfSentence: false),
            _ => throw new NotSupportedException(
                $"Unsupported vocab file extension '{ext}'. " +
                $"Use .txt for BERT/WordPiece, .model for SentencePiece, " +
                $"or point to a directory with tokenizer_config.json.")
        };
    }
}
