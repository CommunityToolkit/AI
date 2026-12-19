// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;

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
    public override void Split(string text, List<string> words)
    {
        int start = -1;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && !char.IsWhiteSpace(text[i]))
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
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                EndWord(i);
                continue;
            }

            if (IsPunctuation(text, i))
            {
                int width = TextNormalizer.CodePointLength(text, i);
                EndWord(i);
                words.Add(text.Substring(i, width));
                i += width - 1;
                continue;
            }

            if (start < 0)
                start = i;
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
