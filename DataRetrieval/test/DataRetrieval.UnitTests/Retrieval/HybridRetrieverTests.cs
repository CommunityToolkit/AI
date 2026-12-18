// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.UnitTests.Utils;

namespace CommunityToolkit.DataRetrieval.UnitTests.Retrieval;

public class HybridRetrieverTests
{
    [Fact]
    public async Task FusesTheRetrieversByReciprocalRankFusion()
    {
        // Keywords: a, b. Vectors: c, a. Fused: a (1/61 + 1/62), c (1/61), b (1/62).
        var retriever = new HybridRetriever(new FixedRetriever("a", "b"), new FixedRetriever("c", "a"));

        var results = await retriever.RetrieveAsync("q", top: 3);

        Assert.Equal(["a", "c", "b"], results.Chunks.Select(c => c.Content));
        Assert.Equal((1.0 / 61) + (1.0 / 62), results.Chunks[0].Score, 12);
    }

    [Fact]
    public async Task CountsAKeyOnceInTheResultsOfARetriever()
    {
        // "b" twice in the same results: once at rank 2, 1/62, behind "a" at 1/61.
        var retriever = new HybridRetriever(new FixedRetriever("a", "b", "b"));

        var results = await retriever.RetrieveAsync("q", top: 3);

        Assert.Equal(["a", "b"], results.Chunks.Select(c => c.Content));
        Assert.Equal(1.0 / 62, results.Chunks[1].Score, 12);
    }

    [Fact]
    public async Task AsksEachRetrieverForTheCandidatesAndReturnsTop()
    {
        var keywords = new FixedRetriever("a", "b", "c", "d");
        var vectors = new FixedRetriever("d", "c", "b", "a");
        var retriever = new HybridRetriever(keywords, vectors) { CandidatesPerRetriever = 4 };

        var results = await retriever.RetrieveAsync("q", top: 2);

        Assert.Equal([4], keywords.RequestedTop);
        Assert.Equal([4], vectors.RequestedTop);
        Assert.Equal(2, results.Chunks.Count);
    }

    [Fact]
    public async Task FusesAPipelineRetrieverWithAnotherRetriever()
    {
        var collection = new SearchMapCollection().Map("q", Doc.Of("c"), Doc.Of("a"));
        using var pipeline = new RetrievalPipeline();

        var retriever = new HybridRetriever(new FixedRetriever("a", "b"), pipeline.AsRetriever(collection, d => d.Text));
        var results = await retriever.RetrieveAsync("q", top: 3);

        Assert.Equal(["a", "c", "b"], results.Chunks.Select(c => c.Content));
    }

    [Fact]
    public async Task WeighsEachRetriever()
    {
        // Keywords: a, b with weight 1. Vectors: c, a with weight 2.
        // Fused: a (1/61 + 2/62), c (2/61), b (1/62).
        var retriever = new HybridRetriever(new FixedRetriever("a", "b"), new FixedRetriever("c", "a")) { Weights = [1, 2] };

        var results = await retriever.RetrieveAsync("q", top: 3);

        Assert.Equal(["a", "c", "b"], results.Chunks.Select(c => c.Content));
        Assert.Equal((1.0 / 61) + (2.0 / 62), results.Chunks[0].Score, 12);
        Assert.Equal(2.0 / 61, results.Chunks[1].Score, 12);
    }

    [Fact]
    public void RequiresOneNonNegativeWeightPerRetriever()
    {
        Assert.Throws<ArgumentException>(() => new HybridRetriever(new FixedRetriever("a")) { Weights = [1, 1] });
        Assert.Throws<ArgumentException>(() => new HybridRetriever(new FixedRetriever("a")) { Weights = [-1] });
    }

    [Fact]
    public void RequiresAtLeastOneRetriever()
    {
        Assert.Throws<ArgumentException>(() => new HybridRetriever());
    }

    private sealed class FixedRetriever(params string[] contents) : IRetriever
    {
        public List<int> RequestedTop { get; } = [];

        public Task<RetrievalResults> RetrieveAsync(string query, int top = 5, CancellationToken cancellationToken = default)
        {
            RequestedTop.Add(top);
            return Task.FromResult(new RetrievalResults
            {
                Chunks = contents.Take(top).Select((c, i) => new RetrievalChunk(c, 1.0 - (i * 0.1))).ToList(),
            });
        }
    }
}
