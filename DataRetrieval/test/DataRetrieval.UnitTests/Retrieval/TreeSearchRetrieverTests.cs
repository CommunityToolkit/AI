// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.


using CommunityToolkit.DataRetrieval.UnitTests.Utils;

namespace CommunityToolkit.DataRetrieval.UnitTests.Retrieval;

public class TreeSearchRetrieverTests
{
    [Fact]
    public async Task ProcessAsync_SetsCollapsedTreeMetadata()
    {
        var retriever = new TreeSearchRetriever();
        var query = new RetrievalQuery("broad question about architecture");

        var output = await retriever.ProcessAsync(query);

        Assert.Equal("CollapsedTree", output.Metadata["search_paradigm"]);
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
    public async Task TraverseAsync_GoesDownThroughTheChildrenOfTheChosenNodes()
    {
        // The best passage of all is under branch b, but the traversal chooses branch a under the root, and then
        // a passage of branch a. The source of a Doc is its parent.
        var collection = new SearchMapCollection().Map(
            "q",
            Doc.Of("passage of b", source: "branch b"),
            Doc.Of("root", level: 2),
            Doc.Of("branch a", source: "root", level: 1),
            Doc.Of("passage of a", source: "branch a"),
            Doc.Of("branch b", source: "root", level: 1),
            Doc.Of("another passage of a", source: "branch a"));

        var results = await TreeSearchRetriever.TraverseAsync(
            collection, "q", d => d.Text, d => d.Level, d => d.Source, d => d.Id, top: 1);

        Assert.Equal(["root", "branch a", "passage of a"], results.Select(c => c.Content));
        Assert.Equal([1, 1, 1], collection.Searches.Select(s => s.Top));
    }

    [Fact]
    public async Task TraverseAsync_ChoosesTopNodesAtEachLevel()
    {
        var collection = new SearchMapCollection().Map(
            "q",
            Doc.Of("root", level: 2),
            Doc.Of("branch a", source: "root", level: 1),
            Doc.Of("passage of c", source: "branch c"),
            Doc.Of("branch b", source: "root", level: 1),
            Doc.Of("passage of b", source: "branch b"),
            Doc.Of("passage of a", source: "branch a"),
            Doc.Of("another passage of b", source: "branch b"));

        var results = await TreeSearchRetriever.TraverseAsync(
            collection, "q", d => d.Text, d => d.Level, d => d.Source, d => d.Id, top: 2);

        Assert.Equal(["root", "branch a", "branch b", "passage of b", "passage of a"], results.Select(c => c.Content));
    }

    [Fact]
    public async Task TraverseAsync_StartsAtTheHighestLevelWithNodes()
    {
        // No roots: the traversal starts at the summaries of the documents.
        var collection = new SearchMapCollection().Map(
            "q",
            Doc.Of("passage of b", source: "branch b"),
            Doc.Of("branch a", level: 1),
            Doc.Of("passage of a", source: "branch a"));

        var results = await TreeSearchRetriever.TraverseAsync(
            collection, "q", d => d.Text, d => d.Level, d => d.Source, d => d.Id, top: 1);

        Assert.Equal(["branch a", "passage of a"], results.Select(c => c.Content));
    }

    [Fact]
    public async Task TraverseAsync_ReadsTheNodesOfDictionaryRecords()
    {
        var collection = new TestVectorStoreCollection();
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

        Assert.Equal(["root summary", "branch summary", "leaf content"], results.Select(c => c.Content));
        Assert.Equal(["root", "branch-1", "leaf-1"], results.Select(c => c.Record["id"]));
        Assert.Equal([2, 1, 0], results.Select(c => c.Record["level"]));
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
