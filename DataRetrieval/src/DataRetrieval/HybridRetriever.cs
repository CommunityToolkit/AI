// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Shared.Diagnostics;

namespace CommunityToolkit.DataRetrieval;

/// <summary>
/// An <see cref="IRetriever"/> that runs several retrievers and merges their results with
/// reciprocal rank fusion.
/// </summary>
/// <remarks>
/// It fuses searches that a single collection cannot run together. For example, a keyword search
/// over a local full-text index, written as an <see cref="IRetriever"/>, can be fused with the
/// vector search of a <see cref="VectorStoreRetriever{TKey, TRecord}"/>.
/// <code>
/// IRetriever retriever = new HybridRetriever(keywordRetriever, pipeline.AsRetriever(collection, r =&gt; r.Content))
/// {
///     CandidatesPerRetriever = 50,
/// };
/// var results = await retriever.RetrieveAsync("How do I reset my password?", top: 20);
/// </code>
/// </remarks>
public sealed class HybridRetriever : IRetriever
{
    private readonly IReadOnlyList<IRetriever> _retrievers;

    /// <summary>
    /// Initializes a new instance of the <see cref="HybridRetriever"/> class.
    /// </summary>
    /// <param name="retrievers">The retrievers to run, at least one.</param>
    public HybridRetriever(params IRetriever[] retrievers)
    {
        _ = Throw.IfNull(retrievers);
        if (retrievers.Length == 0 || retrievers.Any(r => r is null))
        {
            Throw.ArgumentException(nameof(retrievers), "At least one retriever is required, and none can be null.");
        }

        _retrievers = retrievers;
    }

    /// <summary>
    /// Gets how many results each retriever returns before the fusion, or <see langword="null"/> to
    /// ask each retriever for the same number of results as the fused list. Default: <see langword="null"/>.
    /// </summary>
    public int? CandidatesPerRetriever { get; init; }

    /// <summary>Gets the constant k of the reciprocal rank fusion, in weight / (k + rank). Default: 60.</summary>
    public int FusionK { get; init; } = 60;

    /// <summary>
    /// Gets the weight of each retriever in the fusion, in the order of the retrievers, or
    /// <see langword="null"/> to give every retriever a weight of 1. Default: <see langword="null"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The number of weights is not the number of retrievers, or a weight is negative.</exception>
    public IReadOnlyList<double>? Weights
    {
        get => _weights;
        init
        {
            if (value is not null && (value.Count != _retrievers.Count || value.Any(w => w < 0)))
            {
                Throw.ArgumentException(nameof(Weights), "There must be one non-negative weight for each retriever.");
            }

            _weights = value;
        }
    }

    private readonly IReadOnlyList<double>? _weights;

    /// <summary>
    /// Gets the function that tells when two chunks from different retrievers are the same.
    /// Default: their <see cref="RetrievalChunk.Content"/>.
    /// </summary>
    public Func<RetrievalChunk, string> KeySelector { get; init; } = chunk => chunk.Content;

    /// <inheritdoc/>
    /// <remarks>
    /// The retrievers run in parallel. The rank of a chunk in the results of a retriever starts at 1.
    /// <see cref="RetrievalChunk.Score"/> of each fused chunk is set to its reciprocal rank fusion
    /// score, the chunk keeps the record of the first retriever that returned it, and chunks with
    /// the same score keep the order in which they were first returned.
    /// </remarks>
    public async Task<RetrievalResults> RetrieveAsync(string query, int top = 5, CancellationToken cancellationToken = default)
    {
        int candidates = CandidatesPerRetriever ?? top;
        var lists = await Task.WhenAll(_retrievers.Select(r => r.RetrieveAsync(query, candidates, cancellationToken))).ConfigureAwait(false);

        var fused = new Dictionary<string, (RetrievalChunk Chunk, double Score, int FirstSeen)>();
        for (int l = 0; l < lists.Length; l++)
        {
            var list = lists[l];
            double weight = _weights?[l] ?? 1.0;
            var keysOfList = new HashSet<string>();
            for (int i = 0; i < list.Chunks.Count; i++)
            {
                var chunk = list.Chunks[i];
                string key = KeySelector(chunk);

                // A retriever ranks a chunk once: a repetition in its results adds nothing to the first.
                if (!keysOfList.Add(key))
                    continue;

                double score = weight / (FusionK + i + 1);
                fused[key] = fused.TryGetValue(key, out var seen)
                    ? (seen.Chunk, seen.Score + score, seen.FirstSeen)
                    : (chunk, score, fused.Count);
            }
        }

        var results = new RetrievalResults
        {
            Chunks = fused.Values
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.FirstSeen)
                .Take(top)
                .Select(x =>
                {
                    x.Chunk.Score = x.Score;
                    return x.Chunk;
                })
                .ToList(),
        };
        results.Metadata["fused_retrievers"] = _retrievers.Count;
        return results;
    }
}
