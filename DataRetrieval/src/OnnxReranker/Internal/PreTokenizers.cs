// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

/// <summary>
/// A pre-tokenizer of Hugging Face tokenizers: it splits a normalized text into the words that the model reads.
/// Empty words are dropped, as Hugging Face tokenizers drops them.
/// </summary>
internal abstract class WordSplitter
{
    public abstract void Split(string text, List<string> words);
}

/// <summary>A Sequence pre-tokenizer: each pre-tokenizer splits the words of the one before it.</summary>
internal sealed class SequenceSplitter(IReadOnlyList<WordSplitter> splitters) : WordSplitter
{
    public override void Split(string text, List<string> words)
    {
        var current = new List<string> { text };
        foreach (var splitter in splitters)
        {
            var next = new List<string>();
            foreach (var word in current)
                splitter.Split(word, next);
            current = next;
        }

        words.AddRange(current);
    }
}

/// <summary>The WhitespaceSplit pre-tokenizer: words end at white space, which goes.</summary>
internal sealed class WhitespaceSplitter : WordSplitter
{
    // White space is in the Basic Multilingual Plane, so each character is a code point here.
    public override void Split(string text, List<string> words)
    {
        int start = -1;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && !UnicodeTables.Has(text[i], CharacterProperties.WhiteSpace))
            {
                if (start < 0)
                    start = i;
            }
            else if (start >= 0)
            {
                words.Add(text.Substring(start, i - start));
                start = -1;
            }
        }
    }
}

/// <summary>
/// The BertPreTokenizer: words end at white space, and each punctuation character, an ASCII one such as "=" or
/// "+" or one of the Unicode punctuation categories, is a word of its own. Other symbols, such as "≤" or emoji, stay
/// in their words.
/// </summary>
internal sealed class BertWordSplitter : WordSplitter
{
    public override void Split(string text, List<string> words)
    {
        int start = -1;
        for (int index = 0; index < text.Length;)
        {
            int codePoint = UnicodeTables.CodePointAt(text, index, out int length);
            if (UnicodeTables.Has(codePoint, CharacterProperties.WhiteSpace))
            {
                EndWord(index);
            }
            else if (UnicodeTables.Has(codePoint, CharacterProperties.Punctuation))
            {
                EndWord(index);
                words.Add(text.Substring(index, length));
            }
            else if (start < 0)
            {
                start = index;
            }

            index += length;
        }

        EndWord(text.Length);

        void EndWord(int end)
        {
            if (start >= 0)
            {
                words.Add(text.Substring(start, end - start));
                start = -1;
            }
        }
    }
}

/// <summary>
/// The Metaspace pre-tokenizer of SentencePiece models: a space becomes "▁", a "▁" goes before a text that does not
/// start with one (prepend_scheme "always"), and each "▁" starts a new word when split is set.
/// </summary>
internal sealed class MetaspaceSplitter(char replacement, bool prepend, bool split) : WordSplitter
{
    public override void Split(string text, List<string> words)
    {
        string replaced = text.Replace(' ', replacement);
        if (prepend && (replaced.Length == 0 || replaced[0] != replacement))
            replaced = replacement + replaced;

        if (!split)
        {
            words.Add(replaced);
            return;
        }

        int start = 0;
        for (int i = 1; i <= replaced.Length; i++)
        {
            if (i == replaced.Length || replaced[i] == replacement)
            {
                words.Add(replaced.Substring(start, i - start));
                start = i;
            }
        }
    }
}

/// <summary>
/// The words of the ByteLevel pre-tokenizer, which the regular expression of GPT-2 finds:
/// 's|'t|'re|'ve|'m|'ll|'d| ?\p{L}+| ?\p{N}+| ?[^\s\p{L}\p{N}]+|\s+(?!\S)|\s+, with the letters, the numbers
/// and the white space of Hugging Face tokenizers.
/// </summary>
internal static class ByteLevelWords
{
    public static IEnumerable<(int Offset, int Length)> Find(string text)
    {
        for (int start = 0; start < text.Length;)
        {
            int length = WordLength(text, start);
            yield return (start, length);
            start += length;
        }
    }

    private static int WordLength(string text, int start)
    {
        if (text[start] == '\'' && start + 1 < text.Length)
        {
            if (text[start + 1] is 's' or 't' or 'm' or 'd')
                return 2;

            if (start + 2 < text.Length && (text[start + 1], text[start + 2]) is ('r', 'e') or ('v', 'e') or ('l', 'l'))
                return 3;
        }

        // A space, if a letter, a number or another character but white space follows it, then a run of the same kind.
        int index = text[start] == ' ' && start + 1 < text.Length ? start + 1 : start;
        var kind = KindAt(text, index, out int length);
        if (kind != CharacterProperties.WhiteSpace)
        {
            do
            {
                index += length;
            }
            while (index < text.Length && KindAt(text, index, out length) == kind);

            return index - start;
        }

        // White space: all of it at the end of the text; before a word, all but its last character, which goes with
        // the word when it is a space, or is a word of its own.
        int end = start;
        while (end < text.Length && UnicodeTables.Has(text[end], CharacterProperties.WhiteSpace))
            end++;

        return end == text.Length || end - start == 1 ? end - start : end - start - 1;
    }

    // A letter, a number, white space, or another character (None): a character is one of them only.
    private static CharacterProperties KindAt(string text, int index, out int length)
        => UnicodeTables.PropertiesOf(UnicodeTables.CodePointAt(text, index, out length))
            & (CharacterProperties.Letter | CharacterProperties.Number | CharacterProperties.WhiteSpace);
}
