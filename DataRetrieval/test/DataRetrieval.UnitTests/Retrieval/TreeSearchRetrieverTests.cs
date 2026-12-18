// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.


using CommunityToolkit.DataRetrieval.UnitTests.Utils;

namespace CommunityToolkit.DataRetrieval.UnitTests.Retrieval;

public class TreeSearchRetrieverTests
{
    [Fact]
    public async Task ProcessAsync_SetsTreeTraversalMetadata()
    {
        var retriever = new TreeSearchRetriever();
        var query = new RetrievalQuery("broad question about architecture");

        var output = await retriever.ProcessAsync(query);

        Assert.Equal("TreeTraversal", output.Metadata["search_paradigm"]);
    }

    [Fact]
    public async Task ProcessAsync_SetsResultsPerLevel()
    {
        var retriever = new TreeSearchRetriever { ResultsPerLevel = 5 };
        var query = new RetrievalQuery("test");

        var output = await retriever.ProcessAsync(query);

        Assert.Equal(5, output.Metadata["results_per_level"]);
    }

    [Fact]
    public async Task TraverseAsync_GroupsByLevelAndReturnsOrdered()
    {
        // A collection returns the best results first: with similarities, the highest score first.
        var collection = new Utils.TestVectorStoreCollection();
        collection.AddSearchResult("leaf content", 0.9,
            new Dictionary<string, object?> { ["level"] = 0, ["id"] = "leaf-1", ["parent_id"] = "branch-1" });
        collection.AddSearchResult("branch summary", 0.8,
            new Dictionary<string, object?> { ["level"] = 1, ["id"] = "branch-1", ["parent_id"] = "root" });
        collection.AddSearchResult("root summary", 0.7,
            new Dictionary<string, object?> { ["level"] = 2, ["id"] = "root", ["parent_id"] = "" });

        var results = await TreeSearchRetriever.TraverseAsync(
            collection,
            "test query",
            contentSelector: r => (string)r["content"]!,
            levelSelector: r => (int)r["level"]!,
            parentIdSelector: r => r["parent_id"] as string,
            idSelector: r => r["id"] as string,
            top: 5);

        Assert.True(results.Count > 0);
        // Results should be ordered by score descending
        for (int i = 1; i < results.Count; i++)
        {
            Assert.True(results[i - 1].Score >= results[i].Score);
        }
    }

    [Fact]
    public async Task TraverseAsync_KeepsTheSearchOrderWhenTheScoresAreDistances()
    {
        // With a distance function the collection returns the best result first, with the lowest score.
        var collection = new TestVectorStoreCollection();
        collection.AddSearchResult("best leaf", 0.1, new() { ["level"] = 0 });
        collection.AddSearchResult("worst leaf", 0.9, new() { ["level"] = 0 });

        var results = await TreeSearchRetriever.TraverseAsync(
            collection, "q", r => (string)r["content"]!, r => (int)r["level"]!, _ => null, r => (string)r["content"]!, top: 1);

        Assert.Equal("best leaf", Assert.Single(results).Content);
    }
}
