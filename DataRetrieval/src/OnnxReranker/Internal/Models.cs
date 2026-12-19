// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

/// <summary>
/// The WordPiece model of Hugging Face tokenizers: the longest piece of the vocabulary first, the next ones with the
/// continuing subword prefix ("##"), and the unknown token for a word that cannot be read whole or that is longer
/// than max_input_chars_per_word characters.
/// </summary>
internal sealed class WordPieceModel
{
    private readonly IReadOnlyDictionary<string, int> _vocabulary;
    private readonly int _unknownId;
    private readonly string _prefix;
    private readonly int _maxCharacters;

    public WordPieceModel(IReadOnlyDictionary<string, int> vocabulary, string unknownToken, string prefix, int maxCharacters)
    {
        _vocabulary = vocabulary;
        _unknownId = vocabulary.TryGetValue(unknownToken, out int id)
            ? id
            : throw new NotSupportedException($"The unknown token '{unknownToken}' of the WordPiece model is not in its vocabulary.");
        _prefix = prefix;
        _maxCharacters = maxCharacters;
    }

    public void Encode(string word, List<int> ids)
    {
        if (CodePoints(word) > _maxCharacters)
        {
            ids.Add(_unknownId);
            return;
        }

        int first = ids.Count;
        int start = 0;
        while (start < word.Length)
        {
            int end = word.Length;
            int? found = null;
            while (start < end)
            {
                string piece = start > 0 ? _prefix + word.Substring(start, end - start) : word.Substring(start, end - start);
                if (_vocabulary.TryGetValue(piece, out int id))
                {
                    found = id;
                    break;
                }

                end -= end - start >= 2 && char.IsLowSurrogate(word[end - 1]) && char.IsHighSurrogate(word[end - 2]) ? 2 : 1;
            }

            if (found is not { } pieceId)
            {
                ids.RemoveRange(first, ids.Count - first);
                ids.Add(_unknownId);
                return;
            }

            ids.Add(pieceId);
            start = end;
        }
    }

    private static int CodePoints(string text)
    {
        int count = 0;
        for (int i = 0; i < text.Length; i += TextNormalizer.CodePointLength(text, i))
            count++;

        return count;
    }
}

/// <summary>
/// The Unigram model of Hugging Face tokenizers: the segmentation with the highest sum of scores (Viterbi), in double
/// precision; a character without a piece is the unknown token, with the lowest score less 10, and a run of unknown
/// tokens is one unknown token. On a tie, the path found first stays, as in Hugging Face tokenizers.
/// </summary>
internal sealed class UnigramModel
{
    private const double UnknownPenalty = 10.0;

    private readonly Dictionary<string, (int Id, double Score)> _pieces;
    private readonly Dictionary<string, int> _ids;
    private readonly int _unknownId;
    private readonly double _unknownScore;
    private readonly int _longestPiece;

    public UnigramModel(IReadOnlyList<(string Piece, double Score)> vocabulary, int unknownId)
    {
        if (unknownId < 0 || unknownId >= vocabulary.Count)
            throw new NotSupportedException($"The unk_id {unknownId} of the Unigram model is not in its vocabulary.");

        _pieces = new Dictionary<string, (int, double)>(vocabulary.Count, StringComparer.Ordinal);
        _ids = new Dictionary<string, int>(vocabulary.Count, StringComparer.Ordinal);
        double minimum = double.PositiveInfinity;
        for (int id = 0; id < vocabulary.Count; id++)
        {
            var (piece, score) = vocabulary[id];
            _pieces[piece] = (id, score);
            _ids[piece] = id;
            minimum = Math.Min(minimum, score);
            _longestPiece = Math.Max(_longestPiece, piece.Length);
        }

        _unknownId = unknownId;
        _unknownScore = minimum - UnknownPenalty;
        Size = vocabulary.Count;
    }

    /// <summary>The id of each piece; the last one when a piece is written twice.</summary>
    public IReadOnlyDictionary<string, int> Ids => _ids;

    public int Size { get; }

    public void Encode(string word, List<int> ids)
    {
        int length = word.Length;
        var score = new double[length + 1];
        var startOf = new int[length + 1];
        var idOf = new int[length + 1];
        for (int i = 1; i <= length; i++)
            startOf[i] = -1;

        int position = 0;
        while (position < length)
        {
            double scoreHere = score[position];
            int characterLength = TextNormalizer.CodePointLength(word, position);
            bool hasSingleCharacter = false;
            int longest = Math.Min(_longestPiece, length - position);
            for (int pieceLength = 1; pieceLength <= longest; pieceLength++)
            {
                if (!_pieces.TryGetValue(word.Substring(position, pieceLength), out var piece))
                    continue;

                Offer(position + pieceLength, piece.Score + scoreHere, position, piece.Id);
                if (pieceLength == characterLength)
                    hasSingleCharacter = true;
            }

            if (!hasSingleCharacter)
                Offer(position + characterLength, _unknownScore + scoreHere, position, _unknownId);

            position += characterLength;
        }

        // From the end, with the runs of unknown tokens fused.
        var reversed = new List<int>();
        bool unknownRun = false;
        for (int end = length; end > 0; end = startOf[end])
        {
            if (idOf[end] == _unknownId)
            {
                unknownRun = true;
                continue;
            }

            if (unknownRun)
            {
                reversed.Add(_unknownId);
                unknownRun = false;
            }

            reversed.Add(idOf[end]);
        }

        if (unknownRun)
            reversed.Add(_unknownId);

        reversed.Reverse();
        ids.AddRange(reversed);

        void Offer(int end, double candidate, int start, int id)
        {
            if (startOf[end] < 0 || candidate > score[end])
            {
                score[end] = candidate;
                startOf[end] = start;
                idOf[end] = id;
            }
        }
    }
}
