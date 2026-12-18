// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.Tokenizers;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

/// <summary>
/// Loads a HuggingFace-compatible tokenizer from a directory or file path.
/// Supports BERT/WordPiece, SentencePiece, and BPE tokenizer formats.
/// </summary>
internal static class TokenizerFactory
{
    /// <summary>
    /// Loads a tokenizer from the given path. Accepts a directory (with tokenizer_config.json
    /// or known vocab files) or a direct path to a config/vocab file.
    /// </summary>
    public static Tokenizer LoadTokenizer(string path)
    {
        if (Directory.Exists(path))
            return LoadFromDirectory(path);

        var fileName = Path.GetFileName(path).ToLowerInvariant();
        if (fileName == "tokenizer_config.json")
            return LoadFromConfig(path);

        if (fileName == "tokenizer.json")
            return LoadFromHuggingFaceTokenizerJson(path);

        return LoadFromVocabFile(path);
    }

    /// <summary>
    /// Returns the BOS (CLS) and SEP token IDs of the tokenizer that <see cref="LoadTokenizer"/> loads from the same path,
    /// and whether the model puts two separators between the texts (RoBERTa family).
    /// </summary>
    public static (int? BosTokenId, int? SepTokenId, bool DoubleSeparator) DiscoverSpecialTokens(string tokenizerPath)
    {
        string? configPath = null;
        string? vocabTxtPath = null;

        if (Directory.Exists(tokenizerPath))
        {
            var candidate = Path.Combine(tokenizerPath, "tokenizer_config.json");
            if (File.Exists(candidate))
                configPath = candidate;
            else if (File.Exists(Path.Combine(tokenizerPath, "vocab.txt")))
                vocabTxtPath = Path.Combine(tokenizerPath, "vocab.txt");
        }
        else if (Path.GetFileName(tokenizerPath).Equals("tokenizer_config.json", StringComparison.OrdinalIgnoreCase))
        {
            configPath = tokenizerPath;
        }
        else if (Path.GetExtension(tokenizerPath).Equals(".txt", StringComparison.OrdinalIgnoreCase))
        {
            vocabTxtPath = tokenizerPath;
        }

        // A BERT vocabulary alone, which LoadTokenizer reads before a tokenizer.json: one separator between the texts.
        if (vocabTxtPath != null)
            return (VocabTxtId(vocabTxtPath, "[CLS]"), VocabTxtId(vocabTxtPath, "[SEP]"), false);

        if (configPath == null)
            return DiscoverSpecialTokensFromTokenizerJson(tokenizerPath);

        var json = File.ReadAllText(configPath);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var directory = Path.GetDirectoryName(configPath) ?? string.Empty;

        var tokenizerClass = root.TryGetProperty("tokenizer_class", out var tc) ? tc.GetString() ?? "" : "";
        if (tokenizerClass.EndsWith("Fast", StringComparison.Ordinal))
            tokenizerClass = tokenizerClass[..^4];

        // The tokens of the class, when the configuration doesn't name them, and their ids in the vocabularies the
        // class was trained with, when the files of the tokenizer don't have them either.
        (string? defaultCls, string? defaultSep, int? defaultBos, int? defaultSepId) = tokenizerClass switch
        {
            "BertTokenizer" or "DistilBertTokenizer" => ("[CLS]", "[SEP]", (int?)101, (int?)102),
            "RobertaTokenizer" or "GPT2Tokenizer" or "XLMRobertaTokenizer" => ("<s>", "</s>", (int?)0, (int?)2),
            "DebertaTokenizer" or "DebertaV2Tokenizer" => ("[CLS]", "[SEP]", (int?)1, (int?)2),
            _ => ((string?)null, (string?)null, (int?)null, (int?)null)
        };
        var clsText = TokenText(root, "cls_token") ?? defaultCls;
        var sepText = TokenText(root, "sep_token") ?? defaultSep;

        // The ids of the configuration, then those of the files of the tokenizer: the BERT classes read vocab.txt.
        bool readsVocabTxt = tokenizerClass is "BertTokenizer" or "DistilBertTokenizer";
        int? bosId = DecoderId(root, clsText) ?? FileTokenId(directory, clsText, readsVocabTxt) ?? defaultBos;
        int? sepId = DecoderId(root, sepText) ?? FileTokenId(directory, sepText, readsVocabTxt) ?? defaultSepId;

        // The pair template of a tokenizer.json next to the configuration says how many separators go between the
        // texts, also for classes this factory doesn't know, such as TokenizersBackend; the class says it otherwise.
        var tokenizerJsonPair = DiscoverSpecialTokensFromTokenizerJson(Path.Combine(directory, "tokenizer.json"));
        bool doubleSep = tokenizerJsonPair.BosTokenId != null && tokenizerJsonPair.SepTokenId != null
            ? tokenizerJsonPair.DoubleSeparator
            : tokenizerClass is "RobertaTokenizer" or "GPT2Tokenizer" or "XLMRobertaTokenizer";

        return (bosId, sepId, doubleSep);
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

    // The id of a token in the files of the tokenizer in a directory: tokenizer.json (its added tokens, then its
    // vocabulary) and vocab.txt, in the order the tokenizer reads them.
    private static int? FileTokenId(string directory, string? token, bool vocabTxtFirst)
    {
        if (token == null)
            return null;

        var vocabTxt = Path.Combine(directory, "vocab.txt");
        if (vocabTxtFirst && File.Exists(vocabTxt) && VocabTxtId(vocabTxt, token) is int vocabTxtId)
            return vocabTxtId;

        var tokenizerJsonPath = Path.Combine(directory, "tokenizer.json");
        if (File.Exists(tokenizerJsonPath))
        {
            using var tokenizerJson = JsonDocument.Parse(File.ReadAllText(tokenizerJsonPath));
            if ((FindAddedTokenId(tokenizerJson.RootElement, token) ?? VocabularyId(tokenizerJson.RootElement, token)) is int id)
                return id;
        }

        return !vocabTxtFirst && File.Exists(vocabTxt) ? VocabTxtId(vocabTxt, token) : null;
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

    // Without a tokenizer_config.json, the separators come from the post_processor of tokenizer.json,
    // which is where Hugging Face tokenizers declare how a pair of texts is encoded.
    private static (int? BosTokenId, int? SepTokenId, bool DoubleSeparator) DiscoverSpecialTokensFromTokenizerJson(string tokenizerPath)
    {
        var path = Directory.Exists(tokenizerPath) ? Path.Combine(tokenizerPath, "tokenizer.json") : tokenizerPath;
        if (!File.Exists(path) || !Path.GetFileName(path).Equals("tokenizer.json", StringComparison.OrdinalIgnoreCase))
            return (null, null, false);

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (!doc.RootElement.TryGetProperty("post_processor", out var processor))
            return (null, null, false);

        return FromPostProcessor(processor);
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
        var path = Directory.Exists(tokenizerPath) ? Path.Combine(tokenizerPath, "tokenizer.json") : tokenizerPath;
        if (!File.Exists(path) || !Path.GetFileName(path).Equals("tokenizer.json", StringComparison.OrdinalIgnoreCase))
            return null;

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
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
    /// The added tokens of tokenizer.json, special or not (ModernBERT has runs of spaces among them), or those of
    /// the added_tokens_decoder of tokenizer_config.json when there is no tokenizer.json.
    /// </summary>
    public static IReadOnlyList<AddedToken> DiscoverAddedTokens(string tokenizerPath)
    {
        var directory = Directory.Exists(tokenizerPath) ? tokenizerPath : Path.GetDirectoryName(tokenizerPath) ?? string.Empty;

        var tokenizerJson = Path.Combine(directory, "tokenizer.json");
        if (File.Exists(tokenizerJson))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(tokenizerJson));
            return doc.RootElement.TryGetProperty("added_tokens", out var added) && added.ValueKind == JsonValueKind.Array
                ? [.. added.EnumerateArray()
                    .Where(token => token.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number)
                    .Select(token => ReadAddedToken(token, token.GetProperty("id").GetInt32()))
                    .OfType<AddedToken>()]
                : [];
        }

        var config = Path.Combine(directory, "tokenizer_config.json");
        if (File.Exists(config))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(config));
            if (doc.RootElement.TryGetProperty("added_tokens_decoder", out var decoder) && decoder.ValueKind == JsonValueKind.Object)
            {
                return [.. decoder.EnumerateObject()
                    .Where(entry => int.TryParse(entry.Name, out _))
                    .Select(entry => ReadAddedToken(entry.Value, int.Parse(entry.Name)))
                    .OfType<AddedToken>()];
            }
        }

        // A BERT vocabulary without added tokens in the files: its special tokens, as transformers has them.
        var vocabTxt = Path.Combine(directory, "vocab.txt");
        if (File.Exists(vocabTxt))
        {
            var ids = new Dictionary<string, int>();
            int id = 0;
            foreach (var line in File.ReadLines(vocabTxt))
            {
                if (!ids.ContainsKey(line))
                    ids[line] = id;
                id++;
            }

            return [.. new[] { "[PAD]", "[UNK]", "[CLS]", "[SEP]", "[MASK]" }.Where(ids.ContainsKey).Select(token => new AddedToken(token, ids[token]))];
        }

        return [];
    }

    /// <summary>
    /// The id of the token that the Metaspace pre-tokenizer of tokenizer.json gives a text that ends with white
    /// space, "▁" for XLM-RoBERTa: Hugging Face tokenizers keeps it, the SentencePiece tokenizer of
    /// Microsoft.ML.Tokenizers 3.0.0 does not (https://github.com/dotnet/machinelearning/pull/8053). Null without
    /// Metaspace, when white space is split off before it, or when the normalizer strips the end of the text, as the
    /// one of DeBERTa-v3.
    /// </summary>
    public static int? DiscoverTrailingSpaceToken(string tokenizerPath)
    {
        var directory = Directory.Exists(tokenizerPath) ? tokenizerPath : Path.GetDirectoryName(tokenizerPath) ?? string.Empty;
        var path = Path.Combine(directory, "tokenizer.json");
        if (!File.Exists(path))
            return null;

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        if (!root.TryGetProperty("pre_tokenizer", out var preTokenizer) || FindMetaspace(preTokenizer) is not { } metaspace)
            return null;

        if (root.TryGetProperty("normalizer", out var normalizer) && StripsTheEnd(normalizer))
            return null;

        var replacement = metaspace.TryGetProperty("replacement", out var r) && r.GetString() is { Length: > 0 } text ? text : "\u2581";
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

    private static Tokenizer LoadFromDirectory(string directory)
    {
        var configPath = Path.Combine(directory, "tokenizer_config.json");
        if (File.Exists(configPath))
            return LoadFromConfig(configPath);

        var vocabTxt = Path.Combine(directory, "vocab.txt");
        if (File.Exists(vocabTxt))
            return LoadFromVocabFile(vocabTxt);

        // tokenizer.json before the SentencePiece models: it has the ids of the vocabulary of the model.
        var tokenizerJson = Path.Combine(directory, "tokenizer.json");
        if (File.Exists(tokenizerJson) && ReadableModelType(tokenizerJson) != null)
            return LoadFromHuggingFaceTokenizerJson(tokenizerJson);

        var spModel = Path.Combine(directory, "tokenizer.model");
        if (File.Exists(spModel))
            return LoadFromVocabFile(spModel);

        var spBpeModel = Path.Combine(directory, "sentencepiece.bpe.model");
        if (File.Exists(spBpeModel))
            return LoadFromVocabFile(spBpeModel);

        var spmModel = Path.Combine(directory, "spm.model");
        if (File.Exists(spmModel))
            return LoadFromVocabFile(spmModel);

        if (File.Exists(tokenizerJson))
            return LoadFromHuggingFaceTokenizerJson(tokenizerJson);

        throw new FileNotFoundException(
            $"No tokenizer_config.json or known vocab file found in '{directory}'. " +
            $"Expected one of: tokenizer_config.json, vocab.txt, tokenizer.model, sentencepiece.bpe.model, spm.model, tokenizer.json.");
    }

    private static Tokenizer LoadFromConfig(string configPath)
    {
        var directory = Path.GetDirectoryName(configPath)
            ?? throw new ArgumentException($"Cannot determine directory for config: {configPath}");

        var json = File.ReadAllText(configPath);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var tokenizerClass = root.TryGetProperty("tokenizer_class", out var tcls)
            ? tcls.GetString() ?? ""
            : "";

        if (tokenizerClass.EndsWith("Fast", StringComparison.Ordinal))
            tokenizerClass = tokenizerClass[..^4];

        return tokenizerClass switch
        {
            "BertTokenizer" => LoadBertFromConfig(directory, root),
            "DistilBertTokenizer" => LoadBertFromConfig(directory, root),
            "XLMRobertaTokenizer" => LoadSentencePieceFromDirectory(directory, tokenizerClass),
            "LlamaTokenizer" => LoadSentencePieceFromDirectory(directory, tokenizerClass),
            "CamembertTokenizer" => LoadSentencePieceFromDirectory(directory, tokenizerClass),
            "T5Tokenizer" => LoadSentencePieceFromDirectory(directory, tokenizerClass),
            "AlbertTokenizer" => LoadSentencePieceFromDirectory(directory, tokenizerClass),
            "DebertaTokenizer" => LoadSentencePieceFromDirectory(directory, tokenizerClass),
            "DebertaV2Tokenizer" => LoadSentencePieceFromDirectory(directory, tokenizerClass),
            "GPT2Tokenizer" => LoadBpeFromDirectory(directory),
            "RobertaTokenizer" => LoadBpeFromDirectory(directory),
            _ when File.Exists(Path.Combine(directory, "tokenizer.json")) =>
                LoadFromHuggingFaceTokenizerJson(Path.Combine(directory, "tokenizer.json")),
            _ when !string.IsNullOrEmpty(tokenizerClass) => throw new NotSupportedException(
                $"Unsupported tokenizer_class '{tokenizerClass}' in {configPath}. " +
                $"Supported: BertTokenizer, DebertaV2Tokenizer, XLMRobertaTokenizer, LlamaTokenizer, GPT2Tokenizer, RobertaTokenizer. " +
                $"Use a tokenizer_config.json with a supported tokenizer_class."),
            _ => throw new InvalidOperationException(
                $"No tokenizer_class found in {configPath}. Cannot auto-detect tokenizer type.")
        };
    }

    private static Tokenizer LoadBertFromConfig(string directory, JsonElement config)
    {
        var vocabPath = Path.Combine(directory, "vocab.txt");
        if (!File.Exists(vocabPath))
            throw new FileNotFoundException(
                $"BERT tokenizer requires vocab.txt in '{directory}'.");

        // As the BertTokenizer of transformers: lower-cased unless do_lower_case is false, and the accents
        // stripped when lower-casing unless strip_accents says otherwise.
        bool lowerCase = OptionalBoolean(config, "do_lower_case") ?? true;
        bool stripAccents = OptionalBoolean(config, "strip_accents") ?? lowerCase;
        bool chineseCharacters = OptionalBoolean(config, "tokenize_chinese_chars") ?? true;

        using var stream = File.OpenRead(vocabPath);
        return CreateWordPiece(
            stream, new BertTextNormalizer(cleanText: true, chineseCharacters, stripAccents, lowerCase), TokenText(config, "unk_token") ?? "[UNK]");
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

    private static Tokenizer LoadSentencePieceFromDirectory(string directory, string tokenizerClass)
    {
        // tokenizer.json has the ids of the vocabulary of the model. The SentencePiece model of XLM-RoBERTa and
        // CamemBERT numbers its pieces differently (fairseq shifted them), so they need tokenizer.json.
        var tokenizerJson = Path.Combine(directory, "tokenizer.json");
        if (File.Exists(tokenizerJson) && ReadableModelType(tokenizerJson) == "Unigram")
            return LoadUnigram(tokenizerJson);

        if (tokenizerClass is "XLMRobertaTokenizer" or "CamembertTokenizer")
            throw ShiftedIds(directory);

        var candidates = new[] { "sentencepiece.bpe.model", "tokenizer.model", "spiece.model", "spm.model" };
        foreach (var candidate in candidates)
        {
            var spPath = Path.Combine(directory, candidate);
            if (File.Exists(spPath))
                return LoadFromVocabFile(spPath);
        }

        throw new FileNotFoundException(
            $"SentencePiece tokenizer requires one of [{string.Join(", ", candidates)}] in '{directory}'.");
    }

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

    // A vocab.txt next to tokenizer.json is not read: it has neither the normalizer nor the added tokens.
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

    private static Tokenizer LoadWordPiece(JsonElement root, JsonElement model)
    {
        var vocab = new StringBuilder();
        foreach (var entry in model.GetProperty("vocab").EnumerateObject().OrderBy(e => e.Value.GetInt32()))
            vocab.Append(entry.Name).Append('\n');

        // As the BertNormalizer of tokenizers: strip_accents null strips them when lower-casing.
        var normalizer = root.TryGetProperty("normalizer", out var n) ? n : default;
        bool lowerCase = OptionalBoolean(normalizer, "lowercase") ?? true;
        bool stripAccents = OptionalBoolean(normalizer, "strip_accents") ?? lowerCase;
        bool cleanText = OptionalBoolean(normalizer, "clean_text") ?? true;
        bool chineseCharacters = OptionalBoolean(normalizer, "handle_chinese_chars") ?? true;

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(vocab.ToString()));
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
