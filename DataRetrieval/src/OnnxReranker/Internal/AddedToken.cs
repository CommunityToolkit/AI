// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

/// <summary>
/// A token of the added vocabulary of a Hugging Face tokenizer, such as [SEP] or a run of spaces. It is matched in
/// the text before the model reads the text: in the original text, or in the normalized text when
/// <see cref="Normalized"/> is set.
/// </summary>
internal sealed record AddedToken(string Content, int Id, bool LeftStrip = false, bool RightStrip = false, bool SingleWord = false, bool Normalized = false);

/// <summary>
/// Finds added tokens in a text as the AddedVocabulary of Hugging Face tokenizers does: the longest token at the
/// leftmost place, and the search goes on after it. A single_word token counts only between word boundaries, and
/// lstrip and rstrip take the white space next to the token.
/// </summary>
internal sealed class AddedTokenMatcher
{
    // The patterns by their first character, the longest first.
    private readonly Dictionary<char, (string Pattern, AddedToken Token)[]> _byFirstCharacter;

    public AddedTokenMatcher(IEnumerable<(string Pattern, AddedToken Token)> tokens)
    {
        _byFirstCharacter = tokens
            .Where(entry => entry.Pattern.Length > 0)
            .GroupBy(entry => entry.Pattern[0])
            .ToDictionary(group => group.Key, group => group.OrderByDescending(entry => entry.Pattern.Length).ToArray());
    }

    public bool IsEmpty => _byFirstCharacter.Count == 0;

    /// <summary>
    /// Calls <paramref name="onText"/> for each part of the text between the tokens, and <paramref name="onToken"/>
    /// for each token, in their order.
    /// </summary>
    public void Split(string text, Action<string, int> onText, Action<int> onToken)
    {
        int startOffset = 0;
        int searchFrom = 0;
        while (Find(text, searchFrom) is { } match)
        {
            var (start, token) = match;
            int stop = start + token.Pattern.Length;
            searchFrom = stop;

            if (token.Token.SingleWord && (EndsWithWord(text, start) || StartsWithWord(text, stop)))
                continue;

            if (token.Token.LeftStrip)
            {
                int newStart = start;
                while (newStart > 0 && char.IsWhiteSpace(text[newStart - 1]))
                    newStart--;
                start = Math.Max(newStart, startOffset);
            }

            if (token.Token.RightStrip)
            {
                while (stop < text.Length && char.IsWhiteSpace(text[stop]))
                    stop++;
            }

            if (startOffset < start)
                onText(text.Substring(startOffset, start - startOffset), startOffset);

            onToken(token.Token.Id);
            startOffset = stop;
        }

        if (startOffset < text.Length)
            onText(text.Substring(startOffset), startOffset);
    }

    // The leftmost place from searchFrom where a token starts, with the longest token there.
    private (int Start, (string Pattern, AddedToken Token) Token)? Find(string text, int searchFrom)
    {
        for (int index = searchFrom; index < text.Length; index++)
        {
            if (!_byFirstCharacter.TryGetValue(text[index], out var candidates))
                continue;

            foreach (var candidate in candidates)
            {
                if (index + candidate.Pattern.Length <= text.Length
                    && string.CompareOrdinal(text, index, candidate.Pattern, 0, candidate.Pattern.Length) == 0)
                    return (index, candidate);
            }
        }

        return null;
    }

    // The \w of the regex crate, which the boundaries of single_word use: letters, marks, decimal digits,
    // letter numbers, connector punctuation and the joiners.
    private static bool EndsWithWord(string text, int end)
    {
        if (end == 0)
            return false;

        int index = end - 1;
        if (char.IsLowSurrogate(text[index]) && index > 0 && char.IsHighSurrogate(text[index - 1]))
            index--;

        return IsWordCharacter(text, index);
    }

    private static bool StartsWithWord(string text, int start) => start < text.Length && IsWordCharacter(text, start);

    private static bool IsWordCharacter(string text, int index)
        => text[index] is '\u200c' or '\u200d'
            || CharUnicodeInfo.GetUnicodeCategory(text, index) is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
                or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
                or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark
                or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.ConnectorPunctuation;
}
