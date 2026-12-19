// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;
using Microsoft.ML.Tokenizers;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

/// <summary>
/// Reads the tokenizer of a cross-encoder from a folder or a file, and prepares the pairs of texts as the model
/// expects them.
/// </summary>
/// <remarks>
/// tokenizer.json is read as Hugging Face tokenizers reads it, in a folder or named alone, whatever is next to it.
/// Every part of it that this reader does not reproduce exactly, such as a normalizer or a pre-tokenizer of another
/// kind, is refused with a <see cref="NotSupportedException"/>, so that no pair gets other ids than in Hugging Face
/// tokenizers. Without tokenizer.json, a folder is read from vocab.txt as BERT, or from the vocab.json and merges.txt
/// of a byte-level BPE, with the settings and the special tokens of its tokenizer_config.json. A vocab.txt named
/// alone is read alone. A SentencePiece model needs tokenizer.json: transformers converts it with the settings of
/// its tokenizer class, so the model alone does not tell the ids.
/// </remarks>
internal static class TokenizerFactory
{
    private const string TokenizerJsonName = "tokenizer.json";
    private const string ConfigName = "tokenizer_config.json";
    private const string VocabTxtName = "vocab.txt";

    // The tokenizer classes of transformers 5 that pad on the left, unless the configuration or tokenizer.json says otherwise.
    private static readonly HashSet<string> LeftPaddingClasses =
        ["CodeLlamaTokenizer", "CohereTokenizer", "ErgoTokenizer", "GemmaTokenizer", "LlamaTokenizer", "Siglip2Tokenizer", "XLNetTokenizer"];

    // The SentencePiece models of transformers, in the order of the names it tries.
    private static readonly string[] SentencePieceNames = ["tokenizer.model", "spiece.model", "spm.model", "sentencepiece.bpe.model"];

    /// <summary>Reads the tokenizer at the given path and returns the tokenizer of pairs of texts.</summary>
    public static TextPairTokenizer CreatePairTokenizer(string path, int maxTokenLength)
    {
        var (encoder, template, padding) = Load(path);
        return new TextPairTokenizer(encoder, template, maxTokenLength, padding);
    }

    internal static (TextEncoder Encoder, PairTemplate Template, Padding? Padding) Load(string path)
    {
        if (Directory.Exists(path))
            return LoadFolder(path);

        string fileName = Path.GetFileName(path);
        if (fileName.Equals(TokenizerJsonName, StringComparison.OrdinalIgnoreCase))
            return FromTokenizerJson(path, configPath: null);

        if (fileName.Equals(ConfigName, StringComparison.OrdinalIgnoreCase))
            return LoadFolder(Path.GetDirectoryName(Path.GetFullPath(path))!);

        if (!File.Exists(path))
            throw new FileNotFoundException($"No tokenizer at '{path}'.", path);

        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".txt" => FromVocabTxt(path, config: null),
            ".model" => throw SentencePieceWithoutTokenizerJson(path),
            _ => throw new NotSupportedException(
                $"'{path}' is not a tokenizer file. Use a folder, tokenizer.json or vocab.txt."),
        };
    }

    // A folder: tokenizer.json if it is there, otherwise the files that the class of tokenizer_config.json reads.
    private static (TextEncoder, PairTemplate, Padding?) LoadFolder(string folder)
    {
        string tokenizerJson = Path.Combine(folder, TokenizerJsonName);
        if (File.Exists(tokenizerJson))
            return FromTokenizerJson(tokenizerJson, Path.Combine(folder, ConfigName));

        var config = Config.Read(Path.Combine(folder, ConfigName));
        string vocabTxt = Path.Combine(folder, VocabTxtName);
        string? sentencePiece = SentencePieceNames.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
        string vocabJson = Path.Combine(folder, "vocab.json");

        switch (config?.TokenizerClass)
        {
            case "BertTokenizer" or "DistilBertTokenizer" or "ElectraTokenizer":
                return File.Exists(vocabTxt) ? FromVocabTxt(vocabTxt, config) : throw Missing(folder, "vocab.txt");
            case "DebertaV2Tokenizer" or "AlbertTokenizer" or "XLMRobertaTokenizer" or "CamembertTokenizer":
                throw SentencePieceWithoutTokenizerJson(folder);
            case "RobertaTokenizer" or "DebertaTokenizer":
                return File.Exists(vocabJson) ? FromBpeFiles(folder, config) : throw Missing(folder, "vocab.json and merges.txt");
            case { Length: > 0 } tokenizerClass:
                throw new NotSupportedException(
                    $"The folder '{folder}' has no tokenizer.json, which its tokenizer_class '{tokenizerClass}' needs here. Add the tokenizer.json of the model.");
        }

        if (File.Exists(vocabTxt))
            return FromVocabTxt(vocabTxt, config);

        if (sentencePiece != null)
            throw SentencePieceWithoutTokenizerJson(folder);

        throw new FileNotFoundException($"No tokenizer found in '{folder}'. Expected tokenizer.json or vocab.txt.");
    }

    private static FileNotFoundException Missing(string folder, string files)
        => new($"The folder '{folder}' has neither tokenizer.json nor {files}, which its tokenizer_class reads.");

    // transformers converts a SentencePiece model with the settings of its tokenizer class, which the model does not
    // say, and tokenizer.json is the result of that conversion.
    private static NotSupportedException SentencePieceWithoutTokenizerJson(string path)
        => new($"'{path}' is a SentencePiece tokenizer without tokenizer.json, which is not supported: transformers converts " +
            "the model with the settings of its tokenizer class, so the model alone does not tell the ids. Create tokenizer.json " +
            "in Python with AutoTokenizer.from_pretrained(folder).save_pretrained(folder), or with the class of the model, " +
            "such as DebertaV2Tokenizer, if the folder has no tokenizer_config.json.");

    // ---------------------------------------------------------------------------------------------------------------
    // tokenizer.json
    // ---------------------------------------------------------------------------------------------------------------

    private static (TextEncoder, PairTemplate, Padding?) FromTokenizerJson(string path, string? configPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        if (!root.TryGetProperty("model", out var model) || model.ValueKind != JsonValueKind.Object)
            throw new NotSupportedException($"The tokenizer.json '{path}' has no model.");

        var template = ReadPostProcessor(Property(root, "post_processor"), path);
        var normalizer = ReadNormalizer(Property(root, "normalizer"), path);
        var preTokenizers = Flatten(Property(root, "pre_tokenizer"), "pretokenizers");

        var (encodePart, vocabulary, size) = ModelType(model) switch
        {
            "WordPiece" => WordPiece(model, preTokenizers, path),
            "BPE" => ByteLevelBpe(model, preTokenizers, path),
            "Unigram" => Unigram(model, preTokenizers, path),
            var type => throw Unsupported(path, $"the {type ?? "unknown"} model"),
        };

        var addedTokens = ReadAddedTokens(root, vocabulary, size);
        return (new TextEncoder(addedTokens, normalizer, encodePart), template, ReadPadding(root, configPath, addedTokens, vocabulary));
    }

    // How transformers pads a batch. The token: the pad_token of tokenizer_config.json, or the default one of its
    // tokenizer class, or, for a generic class and without a configuration, the padding of tokenizer.json. The side:
    // the padding_side of the configuration, or the direction of that padding, or the side of the class. None for
    // another class, whose default padding token this reader does not know, and for a configuration that cannot be read.
    private static Padding? ReadPadding(JsonElement root, string? configPath, IReadOnlyList<AddedToken> addedTokens, IReadOnlyDictionary<string, int> vocabulary)
    {
        var padding = Property(root, "padding");
        Config? config = null;
        if (configPath is not null && File.Exists(configPath))
        {
            try
            {
                config = Config.Read(configPath);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        string tokenizerClass = config?.TokenizerClass ?? string.Empty;
        string? token = config is not null && config.Writes("pad_token") ? config.Token("pad_token") : tokenizerClass switch
        {
            "BertTokenizer" or "DistilBertTokenizer" or "ElectraTokenizer" or "DebertaTokenizer" or "DebertaV2Tokenizer" => "[PAD]",
            "RobertaTokenizer" or "XLMRobertaTokenizer" or "CamembertTokenizer" or "AlbertTokenizer" or "MPNetTokenizer" => "<pad>",
            "" or "PreTrainedTokenizer" or "TokenizersBackend" => padding is { } value ? OptionalString(value, "pad_token") : null,
            _ => null,
        };

        // tokenizer.json writes "Left" and "Right", which transformers reads as "left" and "right".
        string? side = config?.String("padding_side") ?? (padding is { } json ? OptionalString(json, "direction")?.ToLowerInvariant() : null);
        return PaddingOf(IdOfToken(token, addedTokens, vocabulary), side, tokenizerClass);
    }

    // The padding with a token, on the given side, or on the side of the tokenizer class: the left for the classes of
    // transformers 5 that pad there, the right for the others. None without a token, or with another side, which
    // transformers refuses.
    private static Padding? PaddingOf(int? id, string? side, string tokenizerClass)
        => id is null ? null
            : (side ?? (LeftPaddingClasses.Contains(tokenizerClass) ? "left" : "right")) switch
            {
                "left" => new Padding(id.Value, Left: true),
                "right" => new Padding(id.Value, Left: false),
                _ => null,
            };

    // The id of a token: as an added token, or in the vocabulary of the model. Null when the tokenizer does not have it.
    private static int? IdOfToken(string? token, IReadOnlyList<AddedToken> addedTokens, IReadOnlyDictionary<string, int> vocabulary)
        => token is null ? null
            : addedTokens.FirstOrDefault(added => added.Content == token) is { } added ? added.Id
            : vocabulary.TryGetValue(token, out int id) ? id
            : null;

    // The type of the model; older files write no type.
    private static string? ModelType(JsonElement model)
    {
        if (model.TryGetProperty("type", out var type))
            return type.GetString();

        if (model.TryGetProperty("vocab", out var vocab) && vocab.ValueKind == JsonValueKind.Array)
            return "Unigram";

        return model.TryGetProperty("merges", out _) ? "BPE" : model.TryGetProperty("max_input_chars_per_word", out _) ? "WordPiece" : null;
    }

    private static (Action<string, List<int>>, IReadOnlyDictionary<string, int>, int) WordPiece(JsonElement model, List<JsonElement> preTokenizers, string path)
    {
        if (preTokenizers.Count == 0)
            throw Unsupported(path, "a WordPiece model without a pre-tokenizer");

        var splitters = preTokenizers.Select(item => TypeOf(item) switch
        {
            "BertPreTokenizer" => (WordSplitter)new BertWordSplitter(),
            "WhitespaceSplit" => new WhitespaceSplitter(),
            var type => throw Unsupported(path, $"the {type} pre-tokenizer with a WordPiece model"),
        }).ToList();

        var vocabulary = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in model.GetProperty("vocab").EnumerateObject())
            vocabulary[entry.Name] = entry.Value.GetInt32();

        var wordPiece = new WordPieceModel(
            vocabulary,
            OptionalString(model, "unk_token") ?? "[UNK]",
            OptionalString(model, "continuing_subword_prefix") ?? "##",
            model.TryGetProperty("max_input_chars_per_word", out var max) && max.ValueKind == JsonValueKind.Number ? max.GetInt32() : 100);

        return (TextEncoder.WordByWord(Splitter(splitters), wordPiece.Encode), vocabulary, vocabulary.Count);
    }

    // Byte-level BPE (GPT-2, RoBERTa, ModernBERT): the ByteLevel pre-tokenizer, and a BPE model without options.
    private static (Action<string, List<int>>, IReadOnlyDictionary<string, int>, int) ByteLevelBpe(JsonElement model, List<JsonElement> preTokenizers, string path)
    {
        if (preTokenizers.Count != 1 || TypeOf(preTokenizers[0]) != "ByteLevel")
            throw Unsupported(path, "a BPE model without the ByteLevel pre-tokenizer alone");

        foreach (var (option, isDefault) in new (string, Func<JsonElement, bool>)[]
        {
            ("dropout", value => value.ValueKind == JsonValueKind.Null || (value.ValueKind == JsonValueKind.Number && value.GetDouble() == 0)),
            ("unk_token", value => value.ValueKind == JsonValueKind.Null),
            ("continuing_subword_prefix", value => value.ValueKind == JsonValueKind.Null || value.GetString() == string.Empty),
            ("end_of_word_suffix", value => value.ValueKind == JsonValueKind.Null || value.GetString() == string.Empty),
            ("fuse_unk", value => value.ValueKind == JsonValueKind.False),
            ("byte_fallback", value => value.ValueKind == JsonValueKind.False),
            ("ignore_merges", value => value.ValueKind == JsonValueKind.False),
        })
        {
            if (model.TryGetProperty(option, out var value) && !isDefault(value))
                throw Unsupported(path, $"the {option} option of the BPE model");
        }

        var byteLevel = preTokenizers[0];

        // Older files write a merge as "a b", newer ones as ["a", "b"].
        var merges = model.GetProperty("merges").EnumerateArray()
            .Select(merge => merge.ValueKind == JsonValueKind.Array ? $"{merge[0].GetString()} {merge[1].GetString()}" : merge.GetString()!);
        var vocabulary = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in model.GetProperty("vocab").EnumerateObject())
            vocabulary[entry.Name] = entry.Value.GetInt32();

        var tokenizer = CreateByteLevelBpe(
            vocabulary,
            merges,
            OptionalBoolean(byteLevel, "add_prefix_space") ?? true,
            OptionalBoolean(byteLevel, "use_regex") ?? true);

        return ((part, ids) => ids.AddRange(tokenizer.EncodeToIds(part)), vocabulary, vocabulary.Count);
    }

    private static (Action<string, List<int>>, IReadOnlyDictionary<string, int>, int) Unigram(JsonElement model, List<JsonElement> preTokenizers, string path)
    {
        if (OptionalBoolean(model, "byte_fallback") == true)
            throw Unsupported(path, "the byte_fallback option of the Unigram model");

        if (!model.TryGetProperty("unk_id", out var unknown) || unknown.ValueKind != JsonValueKind.Number)
            throw Unsupported(path, "a Unigram model without unk_id");

        var splitters = new List<WordSplitter>();
        for (int i = 0; i < preTokenizers.Count; i++)
        {
            var item = preTokenizers[i];
            switch (TypeOf(item))
            {
                case "WhitespaceSplit" when i < preTokenizers.Count - 1:
                    splitters.Add(new WhitespaceSplitter());
                    break;
                case "Metaspace" when i == preTokenizers.Count - 1:
                    splitters.Add(Metaspace(item, path));
                    break;
                case var type:
                    throw Unsupported(path, $"the {type} pre-tokenizer with a Unigram model");
            }
        }

        if (splitters.Count == 0)
            throw Unsupported(path, "a Unigram model without the Metaspace pre-tokenizer");

        var vocabulary = model.GetProperty("vocab").EnumerateArray()
            .Select(entry => (entry[0].GetString()!, entry[1].GetDouble()))
            .ToList();
        var unigram = new UnigramModel(vocabulary, unknown.GetInt32());

        return (TextEncoder.WordByWord(Splitter(splitters), unigram.Encode), unigram.Ids, unigram.Size);
    }

    // Metaspace with "▁" before each text ("always") or before none ("never"). An older file writes add_prefix_space.
    private static MetaspaceSplitter Metaspace(JsonElement metaspace, string path)
    {
        string replacement = OptionalString(metaspace, "replacement") ?? "\u2581";
        if (replacement.Length != 1)
            throw Unsupported(path, $"the Metaspace replacement '{replacement}'");

        string scheme = OptionalString(metaspace, "prepend_scheme") ?? "always";
        if (OptionalBoolean(metaspace, "add_prefix_space") == false)
            scheme = "never";

        if (scheme is not ("always" or "never"))
            throw Unsupported(path, $"the Metaspace prepend_scheme '{scheme}'");

        return new MetaspaceSplitter(replacement[0], scheme == "always", OptionalBoolean(metaspace, "split") ?? true);
    }

    private static WordSplitter Splitter(List<WordSplitter> splitters) => splitters.Count == 1 ? splitters[0] : new SequenceSplitter(splitters);

    private static TextNormalizer? ReadNormalizer(JsonElement? element, string path)
    {
        if (element is not { ValueKind: JsonValueKind.Object } normalizer)
            return null;

        switch (TypeOf(normalizer))
        {
            case "Sequence":
                return new SequenceNormalizer(normalizer.GetProperty("normalizers").EnumerateArray()
                    .Select(item => ReadNormalizer(item, path))
                    .OfType<TextNormalizer>()
                    .ToList());
            case "BertNormalizer":
                bool lowerCase = OptionalBoolean(normalizer, "lowercase") ?? true;
                return new BertNormalizer(
                    OptionalBoolean(normalizer, "clean_text") ?? true,
                    OptionalBoolean(normalizer, "handle_chinese_chars") ?? true,
                    OptionalBoolean(normalizer, "strip_accents") ?? lowerCase,
                    lowerCase);
            case "Lowercase":
                return new LowercaseNormalizer();
            case "StripAccents":
                return new StripAccentsNormalizer();
            case "NFC":
                return new UnicodeFormNormalizer(compatibility: false, compose: true);
            case "NFD":
                return new UnicodeFormNormalizer(compatibility: false, compose: false);
            case "NFKC":
                return new UnicodeFormNormalizer(compatibility: true, compose: true);
            case "NFKD":
                return new UnicodeFormNormalizer(compatibility: true, compose: false);
            case "Nmt":
                return new NmtNormalizer();
            case "Strip":
                return new StripNormalizer(
                    OptionalBoolean(normalizer, "strip_left") ?? throw Unsupported(path, "the Strip normalizer without strip_left"),
                    OptionalBoolean(normalizer, "strip_right") ?? throw Unsupported(path, "the Strip normalizer without strip_right"));
            case "Prepend":
                return new PrependNormalizer(OptionalString(normalizer, "prepend") ?? throw Unsupported(path, "the Prepend normalizer without prepend"));
            case "Replace":
                string content = OptionalString(normalizer, "content") ?? throw Unsupported(path, "the Replace normalizer without content");
                var pattern = normalizer.GetProperty("pattern");
                if (OptionalString(pattern, "String") is { Length: > 0 } text)
                    return new ReplaceNormalizer(text, runsOfSpaces: false, content);
                if (OptionalString(pattern, "Regex") == ReplaceNormalizer.RunsOfSpaces)
                    return new ReplaceNormalizer(null, runsOfSpaces: true, content);
                throw Unsupported(path, "the Replace normalizer with this pattern");
            case "Precompiled":
                return OptionalString(normalizer, "precompiled_charsmap") is { Length: > 0 } charsMap
                    ? new PrecompiledNormalizer(Convert.FromBase64String(charsMap))
                    : throw Unsupported(path, "the Precompiled normalizer without precompiled_charsmap");
            case var type:
                throw Unsupported(path, $"the {type} normalizer");
        }
    }

    private static PairTemplate ReadPostProcessor(JsonElement? element, string path)
    {
        var processors = Flatten(element, "processors").Where(item => TypeOf(item) != "ByteLevel").ToList();
        if (processors.Count == 0)
            throw new NotSupportedException(
                $"The tokenizer.json '{path}' has no post_processor: Hugging Face tokenizers puts no special tokens around the texts of a pair.");

        if (processors.Count > 1)
            throw Unsupported(path, "a post_processor with more than one template");

        var processor = processors[0];
        switch (TypeOf(processor))
        {
            // "cls": ["[CLS]", 101], "sep": ["[SEP]", 102].
            case "BertProcessing":
                return PairTemplate.Bert(processor.GetProperty("cls")[1].GetInt32(), processor.GetProperty("sep")[1].GetInt32());
            case "RobertaProcessing":
                return PairTemplate.Roberta(processor.GetProperty("cls")[1].GetInt32(), processor.GetProperty("sep")[1].GetInt32());
            case "TemplateProcessing":
                var specials = processor.GetProperty("special_tokens");
                var parts = new List<PairTemplate.Part>();
                foreach (var item in processor.GetProperty("pair").EnumerateArray())
                {
                    if (item.TryGetProperty("SpecialToken", out var special))
                    {
                        string name = special.GetProperty("id").GetString()!;
                        if (!specials.TryGetProperty(name, out var token))
                            throw Unsupported(path, $"a pair template with the undefined special token '{name}'");

                        parts.Add(new([.. token.GetProperty("ids").EnumerateArray().Select(id => id.GetInt32())], ' ', special.GetProperty("type_id").GetInt32()));
                    }
                    else if (item.TryGetProperty("Sequence", out var sequence))
                    {
                        string id = sequence.GetProperty("id").GetString()!;
                        parts.Add(new(null, id == "A" ? 'A' : id == "B" ? 'B' : throw Unsupported(path, $"the sequence '{id}' of the pair template"), sequence.GetProperty("type_id").GetInt32()));
                    }
                    else
                    {
                        throw Unsupported(path, "a pair template with a part of an unknown kind");
                    }
                }

                return new PairTemplate(parts);
            case var type:
                throw Unsupported(path, $"the {type} post_processor");
        }
    }

    // The added tokens with the ids that Hugging Face tokenizers gives them, not those written in the file: the id
    // of the token in the vocabulary of the model, or the next one after the vocabulary and the other added tokens.
    private static List<AddedToken> ReadAddedTokens(JsonElement root, IReadOnlyDictionary<string, int> vocabulary, int vocabularySize)
    {
        var tokens = new Dictionary<string, AddedToken>(StringComparer.Ordinal);
        if (!root.TryGetProperty("added_tokens", out var added) || added.ValueKind != JsonValueKind.Array)
            return [];

        int? maximum = null;
        foreach (var entry in added.EnumerateArray())
        {
            if (ReadAddedToken(entry, -1, normalizedByDefault: true) is not { } token)
                continue;

            int id = tokens.TryGetValue(token.Content, out var existing) ? existing.Id
                : vocabulary.TryGetValue(token.Content, out int inVocabulary) ? inVocabulary
                : maximum is { } max && (max >= vocabularySize || vocabularySize == 0) ? max + 1
                : vocabularySize;
            tokens[token.Content] = token with { Id = id };
            maximum = Math.Max(maximum ?? id, id);
        }

        return [.. tokens.Values];
    }

    private static AddedToken? ReadAddedToken(JsonElement token, int id, bool normalizedByDefault)
        => token.ValueKind == JsonValueKind.Object && OptionalString(token, "content") is { Length: > 0 } content
            ? new AddedToken(content, id,
                OptionalBoolean(token, "lstrip") ?? false,
                OptionalBoolean(token, "rstrip") ?? false,
                OptionalBoolean(token, "single_word") ?? false,
                OptionalBoolean(token, "normalized") ?? normalizedByDefault)
            : null;

    // ---------------------------------------------------------------------------------------------------------------
    // Folders and files without tokenizer.json
    // ---------------------------------------------------------------------------------------------------------------

    // vocab.txt as the BertTokenizer of transformers reads it: lower-cased unless do_lower_case is false, with the
    // accents stripped when lower-casing unless strip_accents says otherwise, and [CLS] A [SEP] B [SEP].
    private static (TextEncoder, PairTemplate, Padding?) FromVocabTxt(string path, Config? config)
    {
        var vocabulary = new Dictionary<string, int>(StringComparer.Ordinal);
        int line = 0;
        foreach (string token in File.ReadLines(path))
            vocabulary[token.TrimEnd('\r')] = line++;

        bool lowerCase = config?.Boolean("do_lower_case") ?? true;
        var normalizer = new BertNormalizer(
            cleanText: true,
            config?.Boolean("tokenize_chinese_chars") ?? true,
            config?.Boolean("strip_accents") ?? lowerCase,
            lowerCase);

        string unknown = RequiredToken(config, "unk_token", "[UNK]", path);
        var wordPiece = new WordPieceModel(vocabulary, unknown, "##", 100);
        var template = PairTemplate.Bert(
            IdOf(vocabulary, RequiredToken(config, "cls_token", "[CLS]", path), path),
            IdOf(vocabulary, RequiredToken(config, "sep_token", "[SEP]", path), path));
        var addedTokens = SpecialTokens(config, vocabulary, ("bos_token", null), ("eos_token", null),
            ("unk_token", "[UNK]"), ("sep_token", "[SEP]"), ("pad_token", "[PAD]"), ("cls_token", "[CLS]"), ("mask_token", "[MASK]"));

        return (new TextEncoder(addedTokens, normalizer, TextEncoder.WordByWord(new BertWordSplitter(), wordPiece.Encode)), template,
            PaddingOf(IdOfToken(NamedToken(config, "pad_token", "[PAD]")?.Content, addedTokens, vocabulary), config?.String("padding_side"), config?.TokenizerClass ?? string.Empty));
    }

    // The vocab.json and merges.txt of a byte-level BPE: RoBERTa (<s> A </s></s> B </s>) or DeBERTa, which transformers 5
    // gives the same pair with its own tokens ([CLS] A [SEP][SEP] B [SEP]), with the token type id 0 for all.
    private static (TextEncoder, PairTemplate, Padding?) FromBpeFiles(string folder, Config config)
    {
        string mergesPath = Path.Combine(folder, "merges.txt");
        if (!File.Exists(mergesPath))
            throw new FileNotFoundException($"BPE tokenizer requires merges.txt in '{folder}'.", mergesPath);

        using var vocabJson = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "vocab.json")));
        var vocabulary = vocabJson.RootElement.EnumerateObject().ToDictionary(entry => entry.Name, entry => entry.Value.GetInt32(), StringComparer.Ordinal);
        var merges = File.ReadAllLines(mergesPath).Where(line => line.Length > 0 && !line.StartsWith("#version", StringComparison.Ordinal));
        var tokenizer = CreateByteLevelBpe(vocabulary, merges, config.Boolean("add_prefix_space") ?? false, useRegex: true);

        bool roberta = config.TokenizerClass == "RobertaTokenizer";
        string cls = RequiredToken(config, "cls_token", roberta ? "<s>" : "[CLS]", folder);
        string sep = RequiredToken(config, "sep_token", roberta ? "</s>" : "[SEP]", folder);
        var template = PairTemplate.Roberta(IdOf(vocabulary, cls, folder), IdOf(vocabulary, sep, folder));
        var addedTokens = roberta
            ? SpecialTokens(config, vocabulary, ("bos_token", "<s>"), ("eos_token", "</s>"), ("unk_token", "<unk>"), ("sep_token", "</s>"),
                ("pad_token", "<pad>"), ("cls_token", "<s>"), ("mask_token", "<mask>"))
            : SpecialTokens(config, vocabulary, ("bos_token", "[CLS]"), ("eos_token", "[SEP]"), ("unk_token", "[UNK]"), ("sep_token", "[SEP]"),
                ("pad_token", "[PAD]"), ("cls_token", "[CLS]"), ("mask_token", "[MASK]"));

        return (new TextEncoder(addedTokens, normalizer: null, (part, ids) => ids.AddRange(tokenizer.EncodeToIds(part))), template,
            PaddingOf(IdOfToken(NamedToken(config, "pad_token", roberta ? "<pad>" : "[PAD]")?.Content, addedTokens, vocabulary), config.String("padding_side"), config.TokenizerClass));
    }

    // The special tokens that transformers matches in a text, in the order in which it adds them: the tokens of
    // added_tokens_decoder, each named token of tokenizer_config.json or the default one of the tokenizer class, if
    // any, then the extra special tokens. A token has its id in the vocabulary, or the next one after the vocabulary
    // and the tokens added before it, as Hugging Face tokenizers gives it: the ids written in added_tokens_decoder do
    // not count.
    private static List<AddedToken> SpecialTokens(Config? config, IReadOnlyDictionary<string, int> vocabulary, params (string Name, string? Default)[] named)
    {
        var special = (config?.DecoderTokens() ?? [])
            .Concat(named
                .Select(token => NamedToken(config, token.Name, token.Default))
                .OfType<AddedToken>())
            .Concat(config?.ExtraSpecialTokens() ?? []);
        var tokens = new Dictionary<string, AddedToken>(StringComparer.Ordinal);
        int? maximum = null;
        foreach (var token in special)
        {
            if (tokens.ContainsKey(token.Content))
                continue;

            int id = vocabulary.TryGetValue(token.Content, out int inVocabulary) ? inVocabulary
                : maximum is { } max && max >= vocabulary.Count ? max + 1
                : vocabulary.Count;
            tokens[token.Content] = token with { Id = id };
            maximum = Math.Max(maximum ?? id, id);
        }

        return [.. tokens.Values];
    }

    // A named special token: the one that tokenizer_config.json writes, or the default one of the tokenizer class when
    // it writes none. Written as null, there is no such token, as in transformers.
    private static AddedToken? NamedToken(Config? config, string name, string? defaultContent)
        => config is not null && config.Writes(name) ? config.AddedToken(name)
            : defaultContent is null ? null
            : new AddedToken(defaultContent, -1);

    // A named token that the pair or the model needs. Written as null, transformers cannot read the tokenizer, or, for
    // the separators of BERT, puts the ids 2 and 3 in the pair whatever tokens they are: it is refused.
    private static string RequiredToken(Config? config, string name, string defaultContent, string path)
        => NamedToken(config, name, defaultContent)?.Content ?? throw Unsupported(path, $"a {name} written as null");

    private static int IdOf(IReadOnlyDictionary<string, int> vocabulary, string token, string path)
        => vocabulary.TryGetValue(token, out int id)
            ? id
            : throw new NotSupportedException($"The vocabulary of '{path}' has no '{token}' for the pairs of texts.");

    // A plain byte-level BPE. CodeGenTokenizer is not used: it gives runs of spaces and tabs ids of its own,
    // which are other tokens for these models.
    private static Tokenizer CreateByteLevelBpe(IEnumerable<KeyValuePair<string, int>> vocabulary, IEnumerable<string> merges, bool addPrefixSpace, bool useRegex)
        => BpeTokenizer.Create(new BpeOptions(vocabulary.ToList())
        {
            Merges = merges.ToList(),
            ByteLevel = true,
            PreTokenizer = useRegex ? new ByteLevelPreTokenizer() : new WholeText(),
            Normalizer = addPrefixSpace ? new PrefixSpaceNormalizer() : null,
        });

    // The ByteLevel pre-tokenizer with use_regex: the words of the regular expression of GPT-2.
    private sealed class ByteLevelPreTokenizer : PreTokenizer
    {
        public override IEnumerable<(int Offset, int Length)> PreTokenize(string text) => ByteLevelWords.Find(text);

        public override IEnumerable<(int Offset, int Length)> PreTokenize(ReadOnlySpan<char> text) => ByteLevelWords.Find(text.ToString());
    }

    // The ByteLevel pre-tokenizer without use_regex: the text is one word.
    private sealed class WholeText : PreTokenizer
    {
        public override IEnumerable<(int Offset, int Length)> PreTokenize(string text) => text.Length > 0 ? [(0, text.Length)] : [];

        public override IEnumerable<(int Offset, int Length)> PreTokenize(ReadOnlySpan<char> text) => text.Length > 0 ? [(0, text.Length)] : [];
    }

    // The add_prefix_space of the ByteLevel pre-tokenizer: a space before a text that does not start with one.
    private sealed class PrefixSpaceNormalizer : Normalizer
    {
        public override string Normalize(string original)
            => original.Length > 0 && original[0] != ' ' ? " " + original : original;

        public override string Normalize(ReadOnlySpan<char> original) => Normalize(original.ToString());
    }

    // ---------------------------------------------------------------------------------------------------------------
    // JSON
    // ---------------------------------------------------------------------------------------------------------------

    private static JsonElement? Property(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    // The items of a Sequence, or the element alone.
    private static List<JsonElement> Flatten(JsonElement? element, string itemsName)
    {
        var items = new List<JsonElement>();
        if (element is { ValueKind: JsonValueKind.Object } value)
        {
            if (TypeOf(value) == "Sequence" && value.TryGetProperty(itemsName, out var nested))
            {
                foreach (var item in nested.EnumerateArray())
                    items.AddRange(Flatten(item, itemsName));
            }
            else
            {
                items.Add(value);
            }
        }

        return items;
    }

    private static string? TypeOf(JsonElement element) => OptionalString(element, "type");

    private static string? OptionalString(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    // A JSON true or false; null when the property is missing or null.
    private static bool? OptionalBoolean(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? value.ValueKind == JsonValueKind.True
                : null;

    private static NotSupportedException Unsupported(string path, string what)
        => new($"The tokenizer '{path}' has {what}, which is not supported: it could give other ids than Hugging Face tokenizers.");

    /// <summary>The tokenizer_config.json of a folder without tokenizer.json.</summary>
    private sealed class Config
    {
        private readonly JsonElement _root;

        private Config(JsonElement root, string tokenizerClass)
        {
            _root = root;
            TokenizerClass = tokenizerClass;
        }

        // The class without the "Fast" of the fast tokenizers of transformers 4.
        public string TokenizerClass { get; }

        public static Config? Read(string path)
        {
            if (!File.Exists(path))
                return null;

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement.Clone();
            string tokenizerClass = OptionalString(root, "tokenizer_class") ?? string.Empty;
            return new Config(root, tokenizerClass.EndsWith("Fast", StringComparison.Ordinal) ? tokenizerClass[..^4] : tokenizerClass);
        }

        public bool? Boolean(string name) => OptionalBoolean(_root, name);

        // Whether the configuration writes a property, also as null.
        public bool Writes(string name) => _root.TryGetProperty(name, out _);

        public string? String(string name) => OptionalString(_root, name);

        // A token of the configuration, written as a string or as an added token with its content.
        public string? Token(string name) => AddedToken(name)?.Content;

        public AddedToken? AddedToken(string name)
        {
            if (!_root.TryGetProperty(name, out var token))
                return null;

            return token.ValueKind == JsonValueKind.String && token.GetString() is { Length: > 0 } text
                ? new AddedToken(text, -1)
                : ReadAddedToken(token, -1, normalizedByDefault: false);
        }

        // The extra special tokens of transformers 5: extra_special_tokens when it is a list that is not empty, which
        // takes the place of additional_special_tokens; otherwise the values of extra_special_tokens, when it is a
        // dictionary, and additional_special_tokens.
        public IEnumerable<AddedToken> ExtraSpecialTokens()
        {
            var extra = _root.TryGetProperty("extra_special_tokens", out var value) ? value : default;
            IEnumerable<JsonElement> additional = _root.TryGetProperty("additional_special_tokens", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray()
                : [];
            IEnumerable<JsonElement> items = extra.ValueKind == JsonValueKind.Array && extra.GetArrayLength() > 0
                ? extra.EnumerateArray()
                : (extra.ValueKind == JsonValueKind.Object ? extra.EnumerateObject().Select(entry => entry.Value) : []).Concat(additional);

            return items
                .Select(item => item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } text
                    ? new AddedToken(text, -1)
                    : ReadAddedToken(item, -1, normalizedByDefault: false))
                .OfType<AddedToken>()
                .ToList();
        }

        // The tokens of added_tokens_decoder, by their ids.
        public IEnumerable<AddedToken> DecoderTokens()
            => _root.TryGetProperty("added_tokens_decoder", out var decoder) && decoder.ValueKind == JsonValueKind.Object
                ? decoder.EnumerateObject()
                    .Where(entry => int.TryParse(entry.Name, out _))
                    .OrderBy(entry => int.Parse(entry.Name))
                    .Select(entry => ReadAddedToken(entry.Value, int.Parse(entry.Name), normalizedByDefault: false))
                    .OfType<AddedToken>()
                : [];
    }
}
