// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

/// <summary>
/// The character data of Hugging Face tokenizers, from the tables that UnicodeTables.py asks of it. Hugging Face
/// tokenizers takes its character data from several versions of Unicode, none of them the version of .NET, which
/// differs between runtimes and is missing in the invariant globalization mode: the normalizers and the pre-tokenizers
/// read these tables instead, so that the ids are those of Hugging Face tokenizers on every runtime.
/// </summary>
internal static partial class UnicodeTables
{
    private const int HangulFirst = 0xAC00;
    private const int HangulLast = 0xD7A3;
    private const int LeadFirst = 0x1100;
    private const int LeadCount = 19;
    private const int VowelFirst = 0x1161;
    private const int VowelCount = 21;
    private const int TrailBefore = 0x11A7;
    private const int TrailCount = 28;

    public static CharacterProperties PropertiesOf(int codePoint) => (CharacterProperties)PropertyValues[RangeOf(PropertyStarts, codePoint)];

    /// <summary>Whether a code point has one of the given properties.</summary>
    public static bool Has(int codePoint, CharacterProperties properties) => (PropertiesOf(codePoint) & properties) != 0;

    /// <summary>The code point at an index of a text, and its length there. A lone surrogate is a code point of its own.</summary>
    public static int CodePointAt(string text, int index, out int length)
    {
        char c = text[index];
        if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
        {
            length = 2;
            return char.ConvertToUtf32(c, text[index + 1]);
        }

        length = 1;
        return c;
    }

    public static int CodePointLength(string text, int index)
    {
        CodePointAt(text, index, out int length);
        return length;
    }

    public static void AppendCodePoint(StringBuilder builder, int codePoint)
    {
        if (codePoint < 0x10000)
        {
            builder.Append((char)codePoint);
        }
        else
        {
            builder.Append((char)(0xD800 + ((codePoint - 0x10000) >> 10)));
            builder.Append((char)(0xDC00 + ((codePoint - 0x10000) & 0x3FF)));
        }
    }

    /// <summary>Appends the lower case of a code point, as char::to_lowercase of Rust gives it.</summary>
    public static void AppendLowerCase(StringBuilder builder, int codePoint)
    {
        if (codePoint == 0x130)
        {
            builder.Append("i\u0307");
            return;
        }

        int index = Array.BinarySearch(LowerCaseKeys, codePoint);
        AppendCodePoint(builder, index >= 0 ? LowerCaseValues[index] : codePoint);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Normal forms
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A normal form of a text: the canonical decomposition (NFD) or the compatibility one (NFKD), then, for NFC and
    /// NFKC, the canonical composition.
    /// </summary>
    public static string Normalize(string text, bool compatibility, bool compose)
    {
        // An ASCII text is in every normal form.
        if (text.All(c => c < 0x80))
            return text;

        var codePoints = new List<int>(text.Length);
        for (int index = 0; index < text.Length;)
        {
            Decompose(CodePointAt(text, index, out int length), compatibility, codePoints);
            index += length;
        }

        SortMarks(codePoints);
        if (compose)
            Compose(codePoints);

        var builder = new StringBuilder(codePoints.Count);
        foreach (int codePoint in codePoints)
            AppendCodePoint(builder, codePoint);

        return builder.ToString();
    }

    private static void Decompose(int codePoint, bool compatibility, List<int> codePoints)
    {
        if (codePoint is >= HangulFirst and <= HangulLast)
        {
            int index = codePoint - HangulFirst;
            codePoints.Add(LeadFirst + (index / (VowelCount * TrailCount)));
            codePoints.Add(VowelFirst + (index % (VowelCount * TrailCount) / TrailCount));
            if (index % TrailCount != 0)
                codePoints.Add(TrailBefore + (index % TrailCount));
        }
        else if ((compatibility && Decompositions.Compatibility.TryGetValue(codePoint, out var decomposition))
            || Decompositions.Canonical.TryGetValue(codePoint, out decomposition))
        {
            codePoints.AddRange(decomposition);
        }
        else
        {
            codePoints.Add(codePoint);
        }
    }

    // The canonical ordering: a stable sort of each run of marks by their combining class.
    private static void SortMarks(List<int> codePoints)
    {
        for (int i = 1; i < codePoints.Count; i++)
        {
            int codePoint = codePoints[i];
            int combiningClass = CombiningClass(codePoint);
            int j = i;
            for (; j > 0 && combiningClass != 0 && CombiningClass(codePoints[j - 1]) > combiningClass; j--)
                codePoints[j] = codePoints[j - 1];

            codePoints[j] = codePoint;
        }
    }

    // The canonical composition: a character joins the last starter when the pair composes and nothing between them
    // blocks it, which is a starter or a mark of the same class or a higher one.
    private static void Compose(List<int> codePoints)
    {
        int starter = -1;
        int lastClass = 0;
        int count = 0;
        for (int i = 0; i < codePoints.Count; i++)
        {
            int codePoint = codePoints[i];
            int combiningClass = CombiningClass(codePoint);
            if (starter >= 0 && (lastClass == 0 || lastClass < combiningClass) && Composite(codePoints[starter], codePoint) is { } composite)
            {
                codePoints[starter] = composite;
                continue;
            }

            if (combiningClass == 0)
                starter = count;

            lastClass = combiningClass;
            codePoints[count++] = codePoint;
        }

        codePoints.RemoveRange(count, codePoints.Count - count);
    }

    private static int? Composite(int first, int second)
    {
        if (first is >= LeadFirst and < LeadFirst + LeadCount && second is >= VowelFirst and < VowelFirst + VowelCount)
            return HangulFirst + ((((first - LeadFirst) * VowelCount) + second - VowelFirst) * TrailCount);

        if (first is >= HangulFirst and <= HangulLast && (first - HangulFirst) % TrailCount == 0 && second is > TrailBefore and < TrailBefore + TrailCount)
            return first + second - TrailBefore;

        return Decompositions.Compositions.TryGetValue(((long)first << 21) | (uint)second, out int composite) ? composite : null;
    }

    private static int CombiningClass(int codePoint) => CombiningClassValues[RangeOf(CombiningClassStarts, codePoint)];

    // The decompositions and the compositions, read from the tables the first time a text is normalized.
    private static class Decompositions
    {
        public static readonly Dictionary<int, int[]> Canonical = Read(CanonicalDecompositions);

        public static readonly Dictionary<int, int[]> Compatibility = Read(CompatibilityDecompositions);

        public static readonly Dictionary<long, int> Compositions = ReadCompositions();

        private static Dictionary<int, int[]> Read(int[] table)
        {
            var decompositions = new Dictionary<int, int[]>();
            for (int i = 0; i < table.Length; i += 2 + table[i + 1])
                decompositions[table[i]] = table.AsSpan(i + 2, table[i + 1]).ToArray();

            return decompositions;
        }

        private static Dictionary<long, int> ReadCompositions()
        {
            var compositions = new Dictionary<long, int>(UnicodeTables.Compositions.Length / 3);
            for (int i = 0; i < UnicodeTables.Compositions.Length; i += 3)
                compositions[((long)UnicodeTables.Compositions[i] << 21) | (uint)UnicodeTables.Compositions[i + 1]] = UnicodeTables.Compositions[i + 2];

            return compositions;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Graphemes
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The length of the extended grapheme cluster at an index of a text, by the rules of Unicode.</summary>
    public static int GraphemeLength(string text, int index)
    {
        int end = index;
        var previous = Grapheme(CodePointAt(text, end, out int length));
        end += length;

        int regional = previous.Break == GraphemeBreak.RegionalIndicator ? 1 : 0;
        bool emoji = previous.Pictographic;  // an Extended_Pictographic, then Extend characters
        bool emojiJoined = false;            // ...and then a ZWJ
        bool conjunct = previous.Indic == IndicConjunctBreak.Consonant;  // a consonant, then Extend and Linker characters
        bool linked = false;                                             // ...with a Linker among them
        while (end < text.Length)
        {
            var current = Grapheme(CodePointAt(text, end, out length));
            if (!Joins(previous.Break, current, regional, emojiJoined, conjunct && linked))
                break;

            emojiJoined = emoji && current.Break == GraphemeBreak.ZWJ;
            emoji = (emoji && current.Break == GraphemeBreak.Extend) || current.Pictographic;
            if (current.Indic == IndicConjunctBreak.Consonant)
            {
                (conjunct, linked) = (true, false);
            }
            else if (conjunct && current.Indic is IndicConjunctBreak.Extend or IndicConjunctBreak.Linker)
            {
                linked |= current.Indic == IndicConjunctBreak.Linker;
            }
            else
            {
                (conjunct, linked) = (false, false);
            }

            regional = current.Break == GraphemeBreak.RegionalIndicator ? regional + 1 : 0;
            previous = current;
            end += length;
        }

        return end - index;
    }

    // The rules GB3 to GB999 of the extended grapheme clusters, in their order.
    private static bool Joins(GraphemeBreak previous, (GraphemeBreak Break, bool Pictographic, IndicConjunctBreak Indic) current, int regional, bool emojiJoined, bool linked)
        => (previous, current.Break) switch
        {
            (GraphemeBreak.CR, GraphemeBreak.LF) => true,
            (GraphemeBreak.Control or GraphemeBreak.CR or GraphemeBreak.LF, _) => false,
            (_, GraphemeBreak.Control or GraphemeBreak.CR or GraphemeBreak.LF) => false,
            (GraphemeBreak.L, GraphemeBreak.L or GraphemeBreak.V or GraphemeBreak.LV or GraphemeBreak.LVT) => true,
            (GraphemeBreak.LV or GraphemeBreak.V, GraphemeBreak.V or GraphemeBreak.T) => true,
            (GraphemeBreak.LVT or GraphemeBreak.T, GraphemeBreak.T) => true,
            (_, GraphemeBreak.Extend or GraphemeBreak.ZWJ or GraphemeBreak.SpacingMark) => true,
            (GraphemeBreak.Prepend, _) => true,
            _ when linked && current.Indic == IndicConjunctBreak.Consonant => true,
            _ when emojiJoined && current.Pictographic => true,
            (GraphemeBreak.RegionalIndicator, GraphemeBreak.RegionalIndicator) => regional % 2 == 1,
            _ => false,
        };

    private static (GraphemeBreak Break, bool Pictographic, IndicConjunctBreak Indic) Grapheme(int codePoint)
    {
        byte value = GraphemeValues[RangeOf(GraphemeStarts, codePoint)];
        var kind = (GraphemeBreak)(value & 0xF);
        if (kind == GraphemeBreak.LV && (codePoint - HangulFirst) % TrailCount != 0)
            kind = GraphemeBreak.LVT;

        return (kind, (value & 0x10) != 0, (IndicConjunctBreak)(value >> 5));
    }

    // The range of a table that holds a code point: the last one that starts at it or before it.
    private static int RangeOf(int[] starts, int codePoint)
    {
        int index = Array.BinarySearch(starts, codePoint);
        return index >= 0 ? index : ~index - 1;
    }
}
