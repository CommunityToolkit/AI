// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;
using System.Text.RegularExpressions;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

/// <summary>
/// A normalizer of Hugging Face tokenizers: it changes a text before the pre-tokenizer splits it into words.
/// </summary>
internal abstract class TextNormalizer
{
    public abstract string Normalize(string text);

    // The lower case of each character, as char::to_lowercase of Rust gives it.
    internal static string LowerCase(string text)
    {
        var builder = new StringBuilder(text.Length);
        for (int index = 0; index < text.Length;)
        {
            UnicodeTables.AppendLowerCase(builder, UnicodeTables.CodePointAt(text, index, out int length));
            index += length;
        }

        return builder.ToString();
    }

    // The text without the characters that have one of the given properties.
    internal static string Without(string text, CharacterProperties properties)
    {
        var builder = new StringBuilder(text.Length);
        for (int index = 0; index < text.Length;)
        {
            if (!UnicodeTables.Has(UnicodeTables.CodePointAt(text, index, out int length), properties))
                builder.Append(text, index, length);

            index += length;
        }

        return builder.ToString();
    }
}

/// <summary>A Sequence normalizer: each normalizer in its order.</summary>
internal sealed class SequenceNormalizer(IReadOnlyList<TextNormalizer> normalizers) : TextNormalizer
{
    public override string Normalize(string text)
    {
        foreach (var normalizer in normalizers)
            text = normalizer.Normalize(text);

        return text;
    }
}

/// <summary>
/// The BertNormalizer: control characters go, white space becomes a space, Chinese characters get a space on each
/// side, then the accents go and the text is lower-cased, as configured. strip_accents null follows lowercase.
/// </summary>
internal sealed class BertNormalizer(bool cleanText, bool handleChineseChars, bool stripAccents, bool lowerCase) : TextNormalizer
{
    public override string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        for (int index = 0; index < text.Length;)
        {
            int codePoint = UnicodeTables.CodePointAt(text, index, out int length);
            if (cleanText && UnicodeTables.Has(codePoint, CharacterProperties.BertControl))
            {
                // removed
            }
            else if (cleanText && UnicodeTables.Has(codePoint, CharacterProperties.BertWhiteSpace))
            {
                builder.Append(' ');
            }
            else if (handleChineseChars && UnicodeTables.Has(codePoint, CharacterProperties.Chinese))
            {
                builder.Append(' ').Append(text, index, length).Append(' ');
            }
            else
            {
                builder.Append(text, index, length);
            }

            index += length;
        }

        string result = builder.ToString();
        if (stripAccents)
            result = Without(UnicodeTables.Normalize(result, compatibility: false, compose: false), CharacterProperties.NonSpacingMark);

        return lowerCase ? LowerCase(result) : result;
    }
}

/// <summary>The Lowercase normalizer.</summary>
internal sealed class LowercaseNormalizer : TextNormalizer
{
    public override string Normalize(string text) => LowerCase(text);
}

/// <summary>
/// The StripAccents normalizer: it removes the combining marks, spacing ones too, without decomposing the text first.
/// </summary>
internal sealed class StripAccentsNormalizer : TextNormalizer
{
    public override string Normalize(string text) => Without(text, CharacterProperties.CombiningMark);
}

/// <summary>The NFD and NFKD normalizers, and the NFC and NFKC ones when <paramref name="compose"/> is set.</summary>
internal sealed class UnicodeFormNormalizer(bool compatibility, bool compose) : TextNormalizer
{
    public override string Normalize(string text) => UnicodeTables.Normalize(text, compatibility, compose);
}

/// <summary>The Strip normalizer: the white space at the start, at the end, or at both.</summary>
internal sealed class StripNormalizer(bool left, bool right) : TextNormalizer
{
    // White space is in the Basic Multilingual Plane, so each character is a code point here.
    public override string Normalize(string text)
    {
        int start = 0;
        int end = text.Length;
        while (left && start < end && UnicodeTables.Has(text[start], CharacterProperties.WhiteSpace))
            start++;

        while (right && end > start && UnicodeTables.Has(text[end - 1], CharacterProperties.WhiteSpace))
            end--;

        return text.Substring(start, end - start);
    }
}

/// <summary>The Prepend normalizer: a string before a text that is not empty.</summary>
internal sealed class PrependNormalizer(string prepend) : TextNormalizer
{
    public override string Normalize(string text) => text.Length > 0 ? prepend + text : text;
}

/// <summary>
/// The Replace normalizer with a string, or with the regular expression " {2,}" of the SentencePiece models, which
/// reads the same in Oniguruma and in .NET.
/// </summary>
internal sealed class ReplaceNormalizer : TextNormalizer
{
    internal const string RunsOfSpaces = " {2,}";

    private readonly string? _pattern;
    private readonly Regex? _regex;
    private readonly string _content;

    public ReplaceNormalizer(string? pattern, bool runsOfSpaces, string content)
    {
        _pattern = pattern;
        _regex = runsOfSpaces ? new Regex(RunsOfSpaces, RegexOptions.CultureInvariant) : null;
        _content = content;
    }

    public override string Normalize(string text)
        => _regex != null ? _regex.Replace(text, _ => _content) : text.Replace(_pattern!, _content);
}

/// <summary>
/// The Nmt normalizer of SentencePiece: ASCII control characters go, and some other characters become a space.
/// </summary>
internal sealed class NmtNormalizer : TextNormalizer
{
    public override string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is (>= '\u0001' and <= '\u0008') or '\u000B' or (>= '\u000E' and <= '\u001F') or '\u007F' or '\u008F' or '\u009F')
                continue;

            builder.Append(c is '\t' or '\n' or '\u000C' or '\r' or '\u1680' or (>= '\u200B' and <= '\u200F') or '\u2028' or '\u2029'
                or '\u2581' or '\uFEFF' or '\uFFFD' ? ' ' : c);
        }

        return builder.ToString();
    }
}

/// <summary>
/// The Precompiled normalizer of SentencePiece models: the character map of the model, a double-array trie of
/// darts-clone, read as Hugging Face tokenizers reads it. A grapheme shorter than 6 bytes in UTF-8 is looked up as a
/// whole, and the first prefix found replaces it all; the other graphemes are looked up one character at a time.
/// </summary>
internal sealed class PrecompiledNormalizer : TextNormalizer
{
    private readonly uint[] _units;
    private readonly byte[] _normalized;

    public PrecompiledNormalizer(byte[] charsMap)
    {
        int trieSize = charsMap[0] | (charsMap[1] << 8) | (charsMap[2] << 16) | (charsMap[3] << 24);
        if (trieSize < 0 || trieSize % 4 != 0 || 4 + trieSize > charsMap.Length)
            throw new InvalidDataException("The precompiled_charsmap of the Precompiled normalizer is not valid.");

        _units = new uint[trieSize / 4];
        Buffer.BlockCopy(charsMap, 4, _units, 0, trieSize);
        if (!BitConverter.IsLittleEndian)
        {
            for (int i = 0; i < _units.Length; i++)
            {
                uint unit = _units[i];
                _units[i] = (unit >> 24) | ((unit >> 8) & 0xFF00) | ((unit << 8) & 0xFF0000) | (unit << 24);
            }
        }

        _normalized = new byte[charsMap.Length - 4 - trieSize];
        Buffer.BlockCopy(charsMap, 4 + trieSize, _normalized, 0, _normalized.Length);
    }

    public override string Normalize(string text)
    {
        StringBuilder? builder = null;
        int index = 0;
        while (index < text.Length)
        {
            int length = UnicodeTables.GraphemeLength(text, index);
            string grapheme = text.Substring(index, length);
            if (Encoding.UTF8.GetByteCount(grapheme) < 6 && Transform(grapheme) is { } whole)
            {
                (builder ??= new StringBuilder(text, 0, index, text.Length)).Append(whole);
            }
            else
            {
                for (int i = 0; i < grapheme.Length; i += UnicodeTables.CodePointLength(grapheme, i))
                {
                    string part = grapheme.Substring(i, UnicodeTables.CodePointLength(grapheme, i));
                    if (Transform(part) is { } normalized)
                        (builder ??= new StringBuilder(text, 0, index + i, text.Length)).Append(normalized);
                    else
                        builder?.Append(part);
                }
            }

            index += length;
        }

        return builder?.ToString() ?? text;
    }

    // The normalized form of the first key of the trie that is a prefix of the chunk, as spm_precompiled reads it.
    private string? Transform(string chunk)
    {
        byte[] key = Encoding.UTF8.GetBytes(chunk);
        int nodePosition = 0;
        uint unit = Unit(nodePosition);
        nodePosition ^= Offset(unit);
        foreach (byte c in key)
        {
            if (c == 0)
                break;

            nodePosition ^= c;
            unit = Unit(nodePosition);
            if ((unit & ((1u << 31) | 0xFF)) != c)
                return null;

            nodePosition ^= Offset(unit);
            if (((unit >> 8) & 1) == 1)
                return NormalizedAt((int)(Unit(nodePosition) & ((1u << 31) - 1)));
        }

        return null;
    }

    private uint Unit(int position)
        => position >= 0 && position < _units.Length
            ? _units[position]
            : throw new InvalidDataException("The precompiled_charsmap of the Precompiled normalizer is not valid.");

    private static int Offset(uint unit) => (int)((unit >> 10) << (int)((unit & (1u << 9)) >> 6));

    private string NormalizedAt(int index)
    {
        int end = index;
        while (end < _normalized.Length && _normalized[end] != 0)
            end++;

        return Encoding.UTF8.GetString(_normalized, index, end - index);
    }
}
