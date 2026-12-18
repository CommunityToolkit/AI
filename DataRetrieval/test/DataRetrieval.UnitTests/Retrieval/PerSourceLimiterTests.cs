// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.UnitTests.Utils;

namespace CommunityToolkit.DataRetrieval.UnitTests.Retrieval;

public class PerSourceLimiterTests
{
    [Fact]
    public async Task KeepsAtMostTwoChunksPerSourceInTheOrderOfTheResults()
    {
        var collection = new SearchMapCollection().Map(
            "q",
            Doc.Of("guide 1", source: "guide.md"),
            Doc.Of("guide 2", source: "guide.md"),
            Doc.Of("guide 3", source: "guide.md"),
            Doc.Of("order", source: "Order.cs"),
            Doc.Of("guide 4", source: "guide.md"));
        using var pipeline = new RetrievalPipeline();
        pipeline.ResultProcessors.Add(new PerSourceLimiter(c => c.Record["Source"] as string));

        var results = await pipeline.ProcessAsync(collection, "q", topK: 5, contentSelector: d => d.Text);

        Assert.Equal(["guide 1", "guide 2", "order"], results.Chunks.Select(c => c.Content));
    }

    [Fact]
    public async Task KeepsTheChunksWithoutASource()
    {
        var limiter = new PerSourceLimiter(c => null) { MaxPerSource = 1 };
        var results = new RetrievalResults { Chunks = [new("a", 1), new("b", 0.9)] };

        results = await limiter.ProcessAsync(results, new RetrievalQuery("q"));

        Assert.Equal(["a", "b"], results.Chunks.Select(c => c.Content));
    }
}
