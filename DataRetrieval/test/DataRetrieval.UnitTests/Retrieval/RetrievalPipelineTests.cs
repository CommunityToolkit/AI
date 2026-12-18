// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using CommunityToolkit.DataRetrieval.UnitTests.Utils;

namespace CommunityToolkit.DataRetrieval.UnitTests.Retrieval;

public class RetrievalPipelineTests
{
    private static readonly Func<Doc, string> Text = d => d.Text;

    [Fact]
    public async Task WithoutProcessors_ReturnsTheSearchResultsInOrder()
    {
        var collection = new SearchMapCollection().Map("q", Doc.Of("a"), Doc.Of("b"), Doc.Of("c"));
        using var pipeline = new RetrievalPipeline();

        var results = await pipeline.ProcessAsync(collection, "q", top: 3, contentSelector: Text);

        Assert.Equal(["a", "b", "c"], results.Chunks.Select(c => c.Content));
        Assert.Equal([1.0, 0.9, 0.8], results.Chunks.Select(c => Math.Round(c.Score, 2)));
        Assert.Equal(3, Assert.Single(collection.Searches).Top);
    }

    [Fact]
    public async Task CopiesTheRecordPropertiesIntoTheChunk()
    {
        var collection = new SearchMapCollection().Map("q", Doc.Of("a", kind: "code", source: "src/A.cs"));
        using var pipeline = new RetrievalPipeline();

        var results = await pipeline.ProcessAsync(collection, "q", contentSelector: Text);

        var record = Assert.Single(results.Chunks).Record;
        Assert.Equal("code", record["Kind"]);
        Assert.Equal("src/A.cs", record["Source"]);
    }

    [Fact]
    public async Task CopiesTheEntriesOfDictionaryRecordsIntoTheChunk()
    {
        // The records of dynamic collections are dictionaries.
        var collection = new TestVectorStoreCollection();
        collection.AddSearchResult("a", 0.9, new() { ["Source"] = "src/A.cs" });
        using var pipeline = new RetrievalPipeline();

        var results = await pipeline.ProcessAsync(collection, "q", contentSelector: r => (string)r["content"]!);

        var chunk = Assert.Single(results.Chunks);
        Assert.Equal("a", chunk.Content);
        Assert.Equal("src/A.cs", chunk.Record["Source"]);
    }

    [Fact]
    public async Task SkipsTheIndexersOfRecordClasses()
    {
        var collection = new SearchMapCollection<IndexedDoc>().Map("q", new IndexedDoc { Text = "a" });
        using var pipeline = new RetrievalPipeline();

        var results = await pipeline.ProcessAsync(collection, "q", contentSelector: d => d.Text);

        var record = Assert.Single(results.Chunks).Record;
        Assert.Equal("a", record["Text"]);
        Assert.False(record.ContainsKey("Item"));
    }

    [Fact]
    public async Task RunsTheProcessorsInOrderAndSearchesEveryVariant()
    {
        var collection = new SearchMapCollection()
            .Map("q", Doc.Of("a"))
            .Map("q1", Doc.Of("b"));
        var calls = new List<string>();
        using var pipeline = new RetrievalPipeline();
        pipeline.QueryProcessors.Add(new AddVariant("q1", calls));
        pipeline.QueryProcessors.Add(new RecordQuery("query 2", calls));
        pipeline.ResultProcessors.Add(new RecordResults("result 1", calls));
        pipeline.ResultProcessors.Add(new RecordResults("result 2", calls));

        var results = await pipeline.ProcessAsync(collection, "q", contentSelector: Text);

        Assert.Equal(["query 1", "query 2", "result 1", "result 2"], calls);
        Assert.Equal(["q", "q1"], collection.Searches.Select(s => s.Value));
        Assert.Equal(["a", "b"], results.Chunks.Select(c => c.Content).OrderBy(c => c, StringComparer.Ordinal));
    }

    [Fact]
    public async Task KeepsOneChunkPerContentAcrossVariants()
    {
        var collection = new SearchMapCollection()
            .Map("q", Doc.Of("a"), Doc.Of("b"))
            .Map("q1", Doc.Of("b"), Doc.Of("c"));
        using var pipeline = new RetrievalPipeline();
        pipeline.QueryProcessors.Add(new AddVariant("q1"));

        var results = await pipeline.ProcessAsync(collection, "q", top: 2, contentSelector: Text);

        Assert.Equal(["b", "a", "c"], results.Chunks.Select(c => c.Content));
    }

    [Fact]
    public async Task FusesTheVariantsByTheRankInEachVariant()
    {
        // "c" is the first result of the second variant, "b" the second result of the first one:
        // with reciprocal rank fusion "c" comes before "b".
        var collection = new SearchMapCollection()
            .Map("q", Doc.Of("a"), Doc.Of("b"))
            .Map("q1", Doc.Of("c"), Doc.Of("a"));
        using var pipeline = new RetrievalPipeline();
        pipeline.QueryProcessors.Add(new AddVariant("q1"));

        var results = await pipeline.ProcessAsync(collection, "q", top: 2, contentSelector: Text);

        Assert.Equal(["a", "c", "b"], results.Chunks.Select(c => c.Content));
        Assert.Equal((1.0 / 61) + (1.0 / 62), results.Chunks[0].Score, 12);
        Assert.Equal(1.0 / 61, results.Chunks[1].Score, 12);
        Assert.Equal(1.0 / 62, results.Chunks[2].Score, 12);
    }

    [Fact]
    public async Task FusesAContentRepeatedInAVariantOnce()
    {
        // "b" twice in the results of the first variant counts once, at rank 2: behind "a" and "c" at 1/61.
        var collection = new SearchMapCollection()
            .Map("q", Doc.Of("a"), Doc.Of("b", source: "first"), Doc.Of("b", source: "second"))
            .Map("q1", Doc.Of("c"));
        using var pipeline = new RetrievalPipeline();
        pipeline.QueryProcessors.Add(new AddVariant("q1"));

        var results = await pipeline.ProcessAsync(collection, "q", top: 3, contentSelector: Text);

        Assert.Equal(["a", "c", "b"], results.Chunks.Select(c => c.Content));
        Assert.Equal(1.0 / 62, results.Chunks[2].Score, 12);
    }

    [Fact]
    public async Task TracesTheQueryTheTopAndTheCounts()
    {
        var collection = new SearchMapCollection()
            .Map("q", Doc.Of("a"), Doc.Of("b"))
            .Map("q1", Doc.Of("b"), Doc.Of("c"));
        var options = new RetrievalPipelineOptions { ActivitySourceName = "test-" + Guid.NewGuid().ToString("N") };
        using var pipeline = new RetrievalPipeline(options);
        pipeline.QueryProcessors.Add(new AddVariant("q1"));
        pipeline.ResultProcessors.Add(new KeepFirst(1));

        var activity = await Traced(options.ActivitySourceName, () => pipeline.ProcessAsync(collection, "q", top: 2, contentSelector: Text));

        Assert.Equal("RetrievalPipeline.Process", activity.OperationName);
        Assert.Equal("q", activity.GetTagItem("rag.query"));
        Assert.Equal(2, activity.GetTagItem("rag.top"));
        Assert.Equal(2, activity.GetTagItem("rag.query.variants"));
        Assert.Equal(3, activity.GetTagItem("rag.results.count"));
        Assert.Equal(1, activity.GetTagItem("rag.results.final_count"));
        Assert.Null(activity.GetTagItem("rag.search_paradigm"));
    }

    [Fact]
    public async Task TracesTheCollapsedTree()
    {
        var collection = new SearchMapCollection().Map("q", Doc.Of("leaf"), Doc.Of("summary", level: 1));
        var options = new RetrievalPipelineOptions { ActivitySourceName = "test-" + Guid.NewGuid().ToString("N") };
        using var pipeline = new RetrievalPipeline(options);
        pipeline.QueryProcessors.Add(new SetMetadata("search_paradigm", "CollapsedTree"));

        var activity = await Traced(options.ActivitySourceName, () => pipeline.ProcessAsync(collection, "q", top: 2, contentSelector: Text));

        Assert.Equal("CollapsedTree", activity.GetTagItem("rag.search_paradigm"));
    }

    [Fact]
    public async Task CollapsedTree_SearchesThreeTimesTopAndReturnsAtMostTop()
    {
        var collection = new SearchMapCollection().Map(
            "q",
            Doc.Of("leaf 1"), Doc.Of("summary", level: 1), Doc.Of("leaf 2"), Doc.Of("leaf 3"), Doc.Of("root", level: 2));
        using var pipeline = new RetrievalPipeline();
        pipeline.QueryProcessors.Add(new SetMetadata("search_paradigm", "CollapsedTree"));

        var results = await pipeline.ProcessAsync(collection, "q", top: 2, contentSelector: Text);

        Assert.Equal(6, Assert.Single(collection.Searches).Top);
        Assert.Equal(["leaf 1", "summary"], results.Chunks.Select(c => c.Content));
    }

    [Fact]
    public async Task CollapsedTree_KeepsTheSearchOrderWhenTheScoresAreDistances()
    {
        // With a distance function (for example cosine distance), the best result has the lowest score.
        var collection = new SearchMapCollection().MapDistances("q", Doc.Of("best"), Doc.Of("second"), Doc.Of("worst"));
        using var pipeline = new RetrievalPipeline();
        pipeline.QueryProcessors.Add(new SetMetadata("search_paradigm", "CollapsedTree"));

        var results = await pipeline.ProcessAsync(collection, "q", top: 2, contentSelector: Text);

        Assert.Equal(["best", "second"], results.Chunks.Select(c => c.Content));
    }

    [Fact]
    public async Task SearchesTheTreeWhenTheRouterChoosesIt()
    {
        var collection = new SearchMapCollection().Map("q", Doc.Of("root", level: 2), Doc.Of("leaf"));
        using var chat = TestChatClient.WithJsonResponse("""{"paradigm":"tree"}""");
        using var pipeline = new RetrievalPipeline();
        pipeline.QueryProcessors.Add(new AdaptiveRouter(chat));

        await pipeline.ProcessAsync(collection, "q", top: 2, contentSelector: Text);

        Assert.Equal(6, Assert.Single(collection.Searches).Top);
    }

    [Fact]
    public async Task TreeSearchKeepsTheChoiceOfAnEarlierRouter()
    {
        var collection = new SearchMapCollection().Map("q", Doc.Of("root", level: 2), Doc.Of("leaf"));
        using var chat = TestChatClient.WithJsonResponse("""{"paradigm":"vector"}""");
        using var pipeline = new RetrievalPipeline();
        pipeline.QueryProcessors.Add(new AdaptiveRouter(chat));
        pipeline.QueryProcessors.Add(new TreeSearchRetriever());

        var results = await pipeline.ProcessAsync(collection, "q", top: 2, contentSelector: Text);

        Assert.Equal(2, Assert.Single(collection.Searches).Top);
        Assert.Equal(["root", "leaf"], results.Chunks.Select(c => c.Content));
    }

    [Fact]
    public async Task ValidatesTheArguments()
    {
        using var pipeline = new RetrievalPipeline();

        await Assert.ThrowsAsync<ArgumentNullException>(() => pipeline.ProcessAsync<string, Doc>(null!, "q"));
        await Assert.ThrowsAsync<ArgumentException>(() => pipeline.ProcessAsync(new SearchMapCollection(), string.Empty));
    }

    [Fact]
    public async Task AsRetriever_RetrievesThroughThePipeline()
    {
        var collection = new SearchMapCollection().Map("q", Doc.Of("a"), Doc.Of("b"), Doc.Of("c"));
        using var pipeline = new RetrievalPipeline();

        IRetriever retriever = pipeline.AsRetriever(collection, Text);
        var results = await retriever.RetrieveAsync("q", top: 2);

        Assert.Equal(["a", "b"], results.Chunks.Select(c => c.Content));
    }

    [Fact]
    public async Task AsRetriever_ReturnsAtMostTopAfterFusingTheVariants()
    {
        // The pipeline searches top results for each variant; IRetriever returns top results in all.
        var collection = new SearchMapCollection()
            .Map("q", Doc.Of("a"), Doc.Of("b"))
            .Map("another query", Doc.Of("c"), Doc.Of("d"));
        using var pipeline = new RetrievalPipeline();
        pipeline.QueryProcessors.Add(new AddVariant("another query"));

        IRetriever retriever = pipeline.AsRetriever(collection, Text);
        var results = await retriever.RetrieveAsync("q", top: 2);

        Assert.Equal(["a", "c"], results.Chunks.Select(c => c.Content));
    }

    private sealed class AddVariant(string variant, List<string>? calls = null) : RetrievalQueryProcessor
    {
        public override Task<RetrievalQuery> ProcessAsync(RetrievalQuery query, CancellationToken cancellationToken = default)
        {
            calls?.Add("query 1");
            query.Variants = [.. query.Variants, variant];
            return Task.FromResult(query);
        }
    }

    private sealed class SetMetadata(string key, object value) : RetrievalQueryProcessor
    {
        public override Task<RetrievalQuery> ProcessAsync(RetrievalQuery query, CancellationToken cancellationToken = default)
        {
            query.Metadata[key] = value;
            return Task.FromResult(query);
        }
    }

    private sealed class RecordQuery(string name, List<string> calls) : RetrievalQueryProcessor
    {
        public override Task<RetrievalQuery> ProcessAsync(RetrievalQuery query, CancellationToken cancellationToken = default)
        {
            calls.Add(name);
            return Task.FromResult(query);
        }
    }

    private sealed class RecordResults(string name, List<string> calls) : RetrievalResultProcessor
    {
        public override Task<RetrievalResults> ProcessAsync(RetrievalResults results, RetrievalQuery query, CancellationToken cancellationToken = default)
        {
            calls.Add(name);
            return Task.FromResult(results);
        }
    }

    // The single activity that the pipeline traces with the given source while it runs.
    private static async Task<Activity> Traced(string sourceName, Func<Task> run)
    {
        var stopped = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == sourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stopped.Add,
        };
        ActivitySource.AddActivityListener(listener);

        await run();

        return Assert.Single(stopped);
    }

    private sealed class KeepFirst(int count) : RetrievalResultProcessor
    {
        public override Task<RetrievalResults> ProcessAsync(RetrievalResults results, RetrievalQuery query, CancellationToken cancellationToken = default)
        {
            results.Chunks = results.Chunks.Take(count).ToList();
            return Task.FromResult(results);
        }
    }

    public sealed class IndexedDoc
    {
        public string Text { get; set; } = string.Empty;

        public string this[string field] => field == nameof(Text) ? Text : string.Empty;
    }
}
