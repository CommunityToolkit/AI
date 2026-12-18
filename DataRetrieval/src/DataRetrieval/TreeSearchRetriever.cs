// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Extensions.VectorData;

namespace CommunityToolkit.DataRetrieval;

/// <summary>
/// Top-down tree traversal retriever — searches root → branch → leaf levels.
/// Alternative search paradigm to flat vector search, best for exploratory or thematic queries.
/// </summary>
/// <remarks>
/// Requires chunks to have a <c>Level</c> metadata field (set by <c>TreeIndexProcessor</c>).
/// Traversal: find best root summary → find best branch under it → return leaf chunks under that branch.
/// </remarks>
public class TreeSearchRetriever : RetrievalQueryProcessor
{
    /// <summary>Number of results to retrieve at each level.</summary>
    public int ResultsPerLevel { get; init; } = 3;

    /// <inheritdoc/>
    /// <remarks>
    /// After an <see cref="AdaptiveRouter"/>, the tree is searched only when the router chooses it.
    /// </remarks>
    public override Task<RetrievalQuery> ProcessAsync(
        RetrievalQuery query, CancellationToken cancellationToken = default)
    {
        if (!query.Metadata.ContainsKey(SearchParadigms.Key))
        {
            query.Metadata[SearchParadigms.Key] = SearchParadigms.TreeTraversal;
        }

        query.Metadata[SearchParadigms.ResultsPerLevelKey] = ResultsPerLevel;
        return Task.FromResult(query);
    }

    /// <summary>
    /// Performs top-down tree traversal search: root → branches → leaves.
    /// </summary>
    public static async Task<IList<RetrievalChunk>> TraverseAsync<TKey, TRecord>(
        VectorStoreCollection<TKey, TRecord> collection,
        string query,
        Func<TRecord, string> contentSelector,
        Func<TRecord, int> levelSelector,
        Func<TRecord, string?> parentIdSelector,
        Func<TRecord, string?> idSelector,
        int top = 5,
        CancellationToken cancellationToken = default)
        where TKey : notnull
        where TRecord : class
    {
        var results = new List<RetrievalChunk>();

        // The collection returns the best results first. Their scores are similarities or distances,
        // depending on its distance function, so the order of the search is kept, not the scores.
        var allResults = new List<(TRecord Record, double Score, int Level, int Rank)>();
        await foreach (var hit in collection.SearchAsync(query, top: top * 3, cancellationToken: cancellationToken))
        {
            if (hit.Record is not null)
            {
                var level = levelSelector(hit.Record);
                allResults.Add((hit.Record, hit.Score ?? 0, level, allResults.Count));
            }
        }

        var roots = allResults.Where(r => r.Level == 2).Take(top);
        var branches = allResults.Where(r => r.Level == 1).Take(top);
        var leaves = allResults.Where(r => r.Level == 0).Take(top);

        foreach (var item in roots.Concat(branches).Concat(leaves).OrderBy(r => r.Rank).Take(top))
        {
            var chunk = new RetrievalChunk(contentSelector(item.Record), item.Score);
            chunk.Record["level"] = item.Level;
            chunk.Record["id"] = idSelector(item.Record);
            chunk.Record["parent_id"] = parentIdSelector(item.Record);
            results.Add(chunk);
        }

        return results;
    }
}
