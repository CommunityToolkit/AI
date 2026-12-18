// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.UnitTests.Utils;

namespace CommunityToolkit.DataRetrieval.UnitTests.Retrieval;

public class RerankingProcessorTests
{
    // The search order is a, b, c, d; the re-ranker order is b, c, d, a.
    private static readonly Dictionary<string, double> RerankScores = new() { ["a"] = 0.1, ["b"] = 0.9, ["c"] = 0.5, ["d"] = 0.3 };

    private static RetrievalResults SearchResults() => new()
    {
        Chunks = [new("a", 0.8), new("b", 0.7), new("c", 0.6), new("d", 0.5)],
    };

    [Fact]
    public async Task Replace_OrdersByTheRerankScoreAndKeepsTheSearchScore()
    {
        var processor = new RerankingProcessor(new FakeReranker(RerankScores));

        var results = await processor.ProcessAsync(SearchResults(), new RetrievalQuery("q"));

        Assert.Equal(["b", "c", "d", "a"], results.Chunks.Select(c => c.Content));
        Assert.Equal([0.9, 0.5, 0.3, 0.1], results.Chunks.Select(c => c.RerankScore!.Value));
        Assert.Equal([0.7, 0.6, 0.5, 0.8], results.Chunks.Select(c => c.Score));
    }

    [Fact]
    public async Task Fuse_OrdersByReciprocalRankFusionOfTheTwoOrders()
    {
        // b: 1/62 + 1/61, a: 1/61 + 1/64, c: 1/63 + 1/62, d: 1/64 + 1/63.
        var processor = new RerankingProcessor(new FakeReranker(RerankScores)) { Mode = RerankingMode.Fuse };

        var results = await processor.ProcessAsync(SearchResults(), new RetrievalQuery("q"));

        Assert.Equal(["b", "a", "c", "d"], results.Chunks.Select(c => c.Content));
        Assert.Equal("Fuse", results.Metadata["reranking_mode"]);
    }

    [Fact]
    public async Task ReranksOnlyTheCandidatesAndReturnsAtMostMaxResults()
    {
        var reranker = new FakeReranker(RerankScores);
        var processor = new RerankingProcessor(reranker) { MaxCandidates = 3, MaxResults = 2 };

        var results = await processor.ProcessAsync(SearchResults(), new RetrievalQuery("q"));

        Assert.Equal(["a", "b", "c"], reranker.Received);
        Assert.Equal(["b", "c"], results.Chunks.Select(c => c.Content));
    }

    [Fact]
    public async Task WorksAsAResultProcessorOfThePipeline()
    {
        var collection = new SearchMapCollection().Map("q", Doc.Of("a"), Doc.Of("b"), Doc.Of("c"), Doc.Of("d"));
        using var pipeline = new RetrievalPipeline();
        pipeline.ResultProcessors.Add(new RerankingProcessor(new FakeReranker(RerankScores)) { MaxResults = 2 });

        var results = await pipeline.ProcessAsync(collection, "q", topK: 4, contentSelector: d => d.Text);

        Assert.Equal(["b", "c"], results.Chunks.Select(c => c.Content));
    }

    private sealed class FakeReranker(Dictionary<string, double> scores) : IReranker
    {
        public List<string> Received { get; } = [];

        public Task<IReadOnlyList<RetrievalChunk>> RerankAsync(
            string query, IReadOnlyList<RetrievalChunk> chunks, CancellationToken cancellationToken = default)
        {
            Received.AddRange(chunks.Select(c => c.Content));
            foreach (var chunk in chunks)
            {
                chunk.RerankScore = scores[chunk.Content];
            }

            return Task.FromResult<IReadOnlyList<RetrievalChunk>>(chunks.OrderByDescending(c => c.RerankScore).ToList());
        }
    }
}
