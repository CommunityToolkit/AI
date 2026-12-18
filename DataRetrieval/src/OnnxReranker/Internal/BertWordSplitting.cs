// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using System.Text;
using Microsoft.ML.Tokenizers;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

/// <summary>
/// The BertNormalizer of Hugging Face tokenizers: control characters go, white space becomes a space, Chinese
/// characters get a space on each side, then the accents go and the text is lower-cased, as configured.
/// </summary>
internal sealed class BertTextNormalizer(bool cleanText, bool handleChineseChars, bool stripAccents, bool lowerCase) : Normalizer
{
    public override string Normalize(string original)
    {
        var builder = new StringBuilder(original.Length);
        for (int i = 0; i < original.Length; i++)
        {
            int width = char.IsHighSurrogate(original[i]) && i + 1 < original.Length && char.IsLowSurrogate(original[i + 1]) ? 2 : 1;
            int codePoint = width == 2 ? char.ConvertToUtf32(original[i], original[i + 1]) : original[i];

            if (cleanText && (codePoint is 0 or 0xFFFD || IsControl(codePoint, CharUnicodeInfo.GetUnicodeCategory(original, i))))
            {
                // removed
            }
            else if (cleanText && IsWhiteSpace(codePoint))
            {
                builder.Append(' ');
            }
            else if (handleChineseChars && IsChinese(codePoint))
            {
                builder.Append(' ').Append(original, i, width).Append(' ');
            }
            else
            {
                builder.Append(original, i, width);
            }

            i += width - 1;
        }

        string text = builder.ToString();
        if (stripAccents)
        {
            var stripped = new StringBuilder(text.Length);
            foreach (char c in text.Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    stripped.Append(c);
            }

            text = stripped.ToString();
        }

        return lowerCase ? text.ToLowerInvariant() : text;
    }

    public override string Normalize(ReadOnlySpan<char> original) => Normalize(original.ToString());

    // \t, \n and \r are control characters that count as white space.
    private static bool IsWhiteSpace(int codePoint)
        => codePoint is '\t' or '\n' or '\r' || (codePoint <= char.MaxValue && char.IsWhiteSpace((char)codePoint));

    private static bool IsControl(int codePoint, UnicodeCategory category)
        => codePoint is not ('\t' or '\n' or '\r')
            && category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse;

    // The CJK Unified Ideographs blocks, as in BERT.
    private static bool IsChinese(int codePoint)
        => codePoint is (>= 0x4E00 and <= 0x9FFF) or (>= 0x3400 and <= 0x4DBF) or (>= 0x20000 and <= 0x2A6DF)
            or (>= 0x2A700 and <= 0x2B73F) or (>= 0x2B740 and <= 0x2B81F) or (>= 0x2B920 and <= 0x2CEAF)
            or (>= 0xF900 and <= 0xFAFF) or (>= 0x2F800 and <= 0x2FA1F);
}

/// <summary>
/// The BertPreTokenizer of Hugging Face tokenizers: words end at white space, and each punctuation character, an
/// ASCII one such as "=" or "+" or one of the Unicode punctuation categories, is a word of its own. Other symbols,
/// such as "≤" or emoji, stay in their words.
/// </summary>
internal sealed class BertWordSplitter : PreTokenizer
{
    public override IEnumerable<(int Offset, int Length)> PreTokenize(string text) => Split(text);

    public override IEnumerable<(int Offset, int Length)> PreTokenize(ReadOnlySpan<char> text) => Split(text.ToString());

    private static List<(int Offset, int Length)> Split(string text)
    {
        var words = new List<(int Offset, int Length)>();
        int start = -1;
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                EndWord(i);
                continue;
            }

            if (IsPunctuation(text, i))
            {
                int width = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
                EndWord(i);
                words.Add((i, width));
                i += width - 1;
                continue;
            }

            if (start < 0)
                start = i;
        }

        EndWord(text.Length);
        return words;

        void EndWord(int end)
        {
            if (start >= 0)
            {
                words.Add((start, end - start));
                start = -1;
            }
        }
    }

    private static bool IsPunctuation(string text, int index)
    {
        char c = text[index];
        if (c < 128)
            return c is (>= '!' and <= '/') or (>= ':' and <= '@') or (>= '[' and <= '`') or (>= '{' and <= '~');

        return CharUnicodeInfo.GetUnicodeCategory(text, index) is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation
            or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation
            or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;
    }
}
