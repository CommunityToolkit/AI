// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Shared.Diagnostics;

namespace CommunityToolkit.DataRetrieval;

/// <summary>
/// How a <see cref="RerankingProcessor"/> orders the chunks it re-ranks.
/// </summary>
public enum RerankingMode
{
    /// <summary>By the score of the re-ranker: its order replaces the order of the search.</summary>
    Replace,

    /// <summary>By reciprocal rank fusion of the order of the search and the order of the re-ranker.</summary>
    Fuse,
}

/// <summary>
/// Re-ranks the first results of the search with an <see cref="IReranker"/>, for example a local
/// cross-encoder, and keeps the best ones.
/// </summary>
/// <remarks>
/// With <see cref="RerankingMode.Fuse"/>, a chunk that both the search and the re-ranker put high
/// comes first: on documentation, fusing the two orders can find the right page more often than the
/// order of the re-ranker alone. <see cref="RetrievalChunk.Score"/> keeps the score of the search,
/// and <see cref="RetrievalChunk.RerankScore"/> has the score of the re-ranker.
/// </remarks>
public sealed class RerankingProcessor : RetrievalResultProcessor
{
    private readonly IReranker _reranker;

    /// <summary>
    /// Initializes a new instance of the <see cref="RerankingProcessor"/> class.
    /// </summary>
    /// <param name="reranker">The re-ranker that scores the chunks.</param>
    public RerankingProcessor(IReranker reranker)
    {
        _reranker = Throw.IfNull(reranker);
    }

    /// <summary>Gets how the re-ranked chunks are ordered. Default: <see cref="RerankingMode.Replace"/>.</summary>
    public RerankingMode Mode { get; init; } = RerankingMode.Replace;

    /// <summary>Gets how many of the first results are re-ranked; the others are dropped. Default: 20.</summary>
    public int MaxCandidates { get; init; } = 20;

    /// <summary>Gets the maximum number of results to return. Default: 5.</summary>
    public int MaxResults { get; init; } = 5;

    /// <summary>Gets the constant k of the reciprocal rank fusion, in 1 / (k + rank). Default: 60.</summary>
    public int FusionK { get; init; } = 60;

    /// <inheritdoc/>
    public override async Task<RetrievalResults> ProcessAsync(
        RetrievalResults results, RetrievalQuery query, CancellationToken cancellationToken = default)
    {
        _ = Throw.IfNull(results);
        _ = Throw.IfNull(query);

        var candidates = results.Chunks.Take(MaxCandidates).ToList();
        if (candidates.Count == 0)
        {
            return results;
        }

        var reranked = await _reranker.RerankAsync(query.Text, candidates, cancellationToken).ConfigureAwait(false);
        var ordered = Mode == RerankingMode.Fuse ? Fuse(candidates, reranked) : reranked;

        results.Chunks = ordered.Take(MaxResults).ToList();
        results.Metadata["reranked"] = true;
        results.Metadata["reranked_count"] = results.Chunks.Count;
        results.Metadata["reranking_mode"] = Mode.ToString();
        return results;
    }

    private IEnumerable<RetrievalChunk> Fuse(List<RetrievalChunk> searchOrder, IReadOnlyList<RetrievalChunk> rerankOrder)
    {
        var rerankRank = new Dictionary<RetrievalChunk, int>();
        for (int i = 0; i < rerankOrder.Count; i++)
        {
            rerankRank[rerankOrder[i]] = i + 1;
        }

        // A chunk the re-ranker did not return gets the rank after the last one. Ties keep the order
        // of the search.
        return searchOrder
            .Select((chunk, i) => (Chunk: chunk, Fused: (1.0 / (FusionK + i + 1))
                + (1.0 / (FusionK + (rerankRank.TryGetValue(chunk, out int rank) ? rank : rerankOrder.Count + 1)))))
            .OrderByDescending(x => x.Fused)
            .Select(x => x.Chunk)
            .ToList();
    }
}
