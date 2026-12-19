// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

/// <summary>
/// A normalizer of Hugging Face tokenizers: it changes a text before the pre-tokenizer splits it into words.
/// </summary>
internal abstract class TextNormalizer
{
    public abstract string Normalize(string text);

    // The lower case of each character, as char::to_lowercase of Rust: U+0130 (capital I with a dot) becomes "i" and
    // the combining dot U+0307.
    internal static string LowerCase(string text)
        => (text.IndexOf('\u0130') < 0 ? text : text.Replace("\u0130", "i\u0307")).ToLowerInvariant();

    // The text without its non-spacing marks, or without all its marks.
    internal static string WithoutMarks(string text, bool spacingAndEnclosingToo)
    {
        var builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i += CodePointLength(text, i))
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(text, i);
            bool mark = category == UnicodeCategory.NonSpacingMark
                || (spacingAndEnclosingToo && category is UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark);
            if (!mark)
                builder.Append(text, i, CodePointLength(text, i));
        }

        return builder.ToString();
    }

    internal static int CodePointLength(string text, int index)
        => char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]) ? 2 : 1;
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
        for (int i = 0; i < text.Length; i += CodePointLength(text, i))
        {
            int width = CodePointLength(text, i);
            int codePoint = width == 2 ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];

            if (cleanText && (codePoint is 0 or 0xFFFD || IsControl(codePoint, CharUnicodeInfo.GetUnicodeCategory(text, i))))
            {
                // removed
            }
            else if (cleanText && IsWhiteSpace(codePoint))
            {
                builder.Append(' ');
            }
            else if (handleChineseChars && IsChinese(codePoint))
            {
                builder.Append(' ').Append(text, i, width).Append(' ');
            }
            else
            {
                builder.Append(text, i, width);
            }
        }

        string result = builder.ToString();
        if (stripAccents)
            result = WithoutMarks(result.Normalize(NormalizationForm.FormD), spacingAndEnclosingToo: false);

        return lowerCase ? LowerCase(result) : result;
    }

    // \t, \n and \r are control characters that count as white space.
    private static bool IsWhiteSpace(int codePoint)
        => codePoint is '\t' or '\n' or '\r' || (codePoint <= char.MaxValue && char.IsWhiteSpace((char)codePoint));

    // The "other" categories: control, format, surrogate, private use and unassigned.
    private static bool IsControl(int codePoint, UnicodeCategory category)
        => codePoint is not ('\t' or '\n' or '\r')
            && category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
                or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse;

    // The CJK Unified Ideographs blocks, as in BERT.
    private static bool IsChinese(int codePoint)
        => codePoint is (>= 0x4E00 and <= 0x9FFF) or (>= 0x3400 and <= 0x4DBF) or (>= 0x20000 and <= 0x2A6DF)
            or (>= 0x2A700 and <= 0x2B73F) or (>= 0x2B740 and <= 0x2B81F) or (>= 0x2B920 and <= 0x2CEAF)
            or (>= 0xF900 and <= 0xFAFF) or (>= 0x2F800 and <= 0x2FA1F);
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
    public override string Normalize(string text) => WithoutMarks(text, spacingAndEnclosingToo: true);
}

/// <summary>The NFC, NFD, NFKC and NFKD normalizers.</summary>
internal sealed class UnicodeFormNormalizer(NormalizationForm form) : TextNormalizer
{
    public override string Normalize(string text) => text.Normalize(form);
}

/// <summary>The Strip normalizer: the white space at the start, at the end, or at both.</summary>
internal sealed class StripNormalizer(bool left, bool right) : TextNormalizer
{
    public override string Normalize(string text) => left && right ? text.Trim() : left ? text.TrimStart() : right ? text.TrimEnd() : text;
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
        => _regex != null ? _regex.Replace(text, _content) : text.Replace(_pattern!, _content);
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
            int length = Graphemes.Length(text, index);
            string grapheme = text.Substring(index, length);
            if (Encoding.UTF8.GetByteCount(grapheme) < 6 && Transform(grapheme) is { } whole)
            {
                (builder ??= new StringBuilder(text, 0, index, text.Length)).Append(whole);
            }
            else
            {
                for (int i = 0; i < grapheme.Length; i += CodePointLength(grapheme, i))
                {
                    string part = grapheme.Substring(i, CodePointLength(grapheme, i));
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

/// <summary>
/// The extended grapheme clusters of Unicode, which the Precompiled normalizer looks up. Only the clusters shorter
/// than 6 bytes in UTF-8 change the result: a carriage return with its line feed, or a character with the marks and
/// joiners that follow it.
/// </summary>
internal static class Graphemes
{
    public static int Length(string text, int index)
    {
#if NET
        return StringInfo.GetNextTextElementLength(text, index);
#else
        if (text[index] == '\r')
            return index + 1 < text.Length && text[index + 1] == '\n' ? 2 : 1;

        int length = TextNormalizer.CodePointLength(text, index);
        if (IsControl(text, index))
            return length;

        while (index + length < text.Length && Extends(text, index + length))
            length += TextNormalizer.CodePointLength(text, index + length);

        return length;
#endif
    }

#if !NET
    private static bool IsControl(string text, int index)
        => text[index] is not ('\u200c' or '\u200d')
            && CharUnicodeInfo.GetUnicodeCategory(text, index) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    private static bool Extends(string text, int index)
    {
        if (text[index] is '\u200c' or '\u200d')
            return true;

        int codePoint = char.ConvertToUtf32(text, index);
        return codePoint is (>= 0x1F3FB and <= 0x1F3FF) or (>= 0xE0020 and <= 0xE007F)
            || CharUnicodeInfo.GetUnicodeCategory(text, index) is UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
    }
#endif
}
