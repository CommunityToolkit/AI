// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.UnitTests.Utils;

namespace CommunityToolkit.DataRetrieval.UnitTests.Retrieval;

public class RetrievalSearchOptionsTests
{
    private static readonly Func<Doc, string> Text = d => d.Text;

    [Fact]
    public async Task Filter_IsPassedToTheSearchOfTheCollection()
    {
        var collection = new SearchMapCollection().Map(
            "q", Doc.Of("wiki page", kind: "wiki"), Doc.Of("Order.cs", kind: "code"), Doc.Of("work item", kind: "workitem"));
        using var pipeline = new RetrievalPipeline();

        var results = await pipeline.ProcessAsync(
            collection, "q", top: 3, contentSelector: Text,
            searchOptions: new RetrievalSearchOptions<Doc> { Filter = d => d.Kind == "code" });

        Assert.Equal(["Order.cs"], results.Chunks.Select(c => c.Content));
        Assert.NotNull(Assert.Single(collection.Searches).Options?.Filter);
    }

    [Fact]
    public async Task EntityFilter_KeepsTheRecordsOfTheEntityThatTheRouterNames()
    {
        var collection = new SearchMapCollection().Map(
            "Which projects does Contoso run?",
            Doc.Of("Fabrikam projects", source: "Fabrikam"),
            Doc.Of("Contoso projects", source: "Contoso"),
            Doc.Of("Contoso code", kind: "code", source: "Contoso"));
        using var chat = TestChatClient.WithJsonResponse("""{"paradigm": "entity", "entity": "Contoso"}""");
        using var pipeline = new RetrievalPipeline();
        pipeline.QueryProcessors.Add(new AdaptiveRouter(chat));

        var results = await pipeline.ProcessAsync(
            collection, "Which projects does Contoso run?", top: 3, contentSelector: Text,
            searchOptions: new RetrievalSearchOptions<Doc> { Filter = d => d.Kind == "doc", EntityFilter = entity => d => d.Source == entity });

        Assert.Equal(["Contoso projects"], results.Chunks.Select(c => c.Content));
    }

    [Theory]
    [InlineData("""{"paradigm": "vector"}""")]
    [InlineData("""{"paradigm": "entity"}""")]
    public async Task EntityFilter_IsNotAppliedWithoutAnEntity(string answer)
    {
        var collection = new SearchMapCollection().Map("q", Doc.Of("Fabrikam projects", source: "Fabrikam"), Doc.Of("Contoso projects", source: "Contoso"));
        using var chat = TestChatClient.WithJsonResponse(answer);
        using var pipeline = new RetrievalPipeline();
        pipeline.QueryProcessors.Add(new AdaptiveRouter(chat));

        var results = await pipeline.ProcessAsync(
            collection, "q", top: 3, contentSelector: Text,
            searchOptions: new RetrievalSearchOptions<Doc> { EntityFilter = entity => d => d.Source == entity });

        Assert.Equal(["Fabrikam projects", "Contoso projects"], results.Chunks.Select(c => c.Content));
    }

    [Fact]
    public async Task EntityFilter_AppliesToTheHybridSearchToo()
    {
        var collection = new HybridSearchMapCollection()
            .MapHybrid("Contoso projects", Doc.Of("Fabrikam projects", source: "Fabrikam"), Doc.Of("Contoso projects", source: "Contoso"));
        using var chat = TestChatClient.WithJsonResponse("""{"paradigm": "entity", "entity": "Contoso"}""");
        using var pipeline = new RetrievalPipeline();
        pipeline.QueryProcessors.Add(new AdaptiveRouter(chat));

        var results = await pipeline.ProcessAsync(
            collection, "Contoso projects", top: 3, contentSelector: Text,
            searchOptions: new RetrievalSearchOptions<Doc> { UseHybridSearch = true, EntityFilter = entity => d => d.Source == entity });

        Assert.Equal(["Contoso projects"], results.Chunks.Select(c => c.Content));
    }

    [Fact]
    public async Task UseHybridSearch_SearchesWithTheWordsOfEachVariant()
    {
        var collection = new HybridSearchMapCollection()
            .Map("reset the password", Doc.Of("vector result"))
            .MapHybrid("reset the password", Doc.Of("hybrid result"));
        using var pipeline = new RetrievalPipeline();

        var results = await pipeline.ProcessAsync(
            collection, "reset the password", contentSelector: Text,
            searchOptions: new RetrievalSearchOptions<Doc> { UseHybridSearch = true });

        Assert.Equal(["hybrid result"], results.Chunks.Select(c => c.Content));
        Assert.Equal(["reset", "the", "password"], Assert.Single(collection.HybridSearches).Keywords);
        Assert.Empty(collection.Searches);
    }

    [Fact]
    public async Task UseHybridSearch_SearchesByVectorWhenTheCollectionDoesNotOfferIt()
    {
        var collection = new HybridSearchMapCollection { OffersHybridSearch = false }
            .Map("reset the password", Doc.Of("vector result"))
            .MapHybrid("reset the password", Doc.Of("hybrid result"));
        using var pipeline = new RetrievalPipeline();

        var results = await pipeline.ProcessAsync(
            collection, "reset the password", contentSelector: Text,
            searchOptions: new RetrievalSearchOptions<Doc> { UseHybridSearch = true });

        Assert.Equal(["vector result"], results.Chunks.Select(c => c.Content));
        Assert.Empty(collection.HybridSearches);
    }

    [Fact]
    public async Task UseHybridSearch_KeepsTheDigitsOfTheWords()
    {
        var collection = new HybridSearchMapCollection().MapHybrid("error 404 in v2.1", Doc.Of("hybrid result"));
        using var pipeline = new RetrievalPipeline();

        await pipeline.ProcessAsync(
            collection, "error 404 in v2.1", contentSelector: Text,
            searchOptions: new RetrievalSearchOptions<Doc> { UseHybridSearch = true });

        Assert.Equal(["error", "404", "in", "v2", "1"], Assert.Single(collection.HybridSearches).Keywords);
    }

    [Fact]
    public async Task UseHybridSearch_UsesTheKeywordSelector()
    {
        var collection = new HybridSearchMapCollection().MapHybrid("how do I reset the password", Doc.Of("hybrid result"));
        using var pipeline = new RetrievalPipeline();

        await pipeline.ProcessAsync(
            collection, "how do I reset the password", contentSelector: Text,
            searchOptions: new RetrievalSearchOptions<Doc>
            {
                UseHybridSearch = true,
                KeywordSelector = variant => [.. variant.Split(' ').Where(w => w.Length > 3)],
            });

        Assert.Equal(["reset", "password"], Assert.Single(collection.HybridSearches).Keywords);
    }

    [Fact]
    public async Task UseHybridSearch_AppliesTheFilterToo()
    {
        var collection = new HybridSearchMapCollection()
            .MapHybrid("q", Doc.Of("wiki page", kind: "wiki"), Doc.Of("Order.cs", kind: "code"));
        using var pipeline = new RetrievalPipeline();

        var results = await pipeline.ProcessAsync(
            collection, "q", contentSelector: Text,
            searchOptions: new RetrievalSearchOptions<Doc> { UseHybridSearch = true, Filter = d => d.Kind == "code" });

        Assert.Equal(["Order.cs"], results.Chunks.Select(c => c.Content));
    }

    [Fact]
    public async Task UseHybridSearch_SearchesByVectorWhenTheCollectionHasNoHybridSearch()
    {
        var collection = new SearchMapCollection().Map("q", Doc.Of("vector result"));
        using var pipeline = new RetrievalPipeline();

        var results = await pipeline.ProcessAsync(
            collection, "q", contentSelector: Text,
            searchOptions: new RetrievalSearchOptions<Doc> { UseHybridSearch = true });

        Assert.Equal(["vector result"], results.Chunks.Select(c => c.Content));
    }

    [Fact]
    public async Task AsRetriever_UsesTheSearchOptions()
    {
        var collection = new SearchMapCollection().Map("q", Doc.Of("wiki page", kind: "wiki"), Doc.Of("Order.cs", kind: "code"));
        using var pipeline = new RetrievalPipeline();

        var retriever = pipeline.AsRetriever(collection, Text, new RetrievalSearchOptions<Doc> { Filter = d => d.Kind == "code" });
        var results = await retriever.RetrieveAsync("q");

        Assert.Equal(["Order.cs"], results.Chunks.Select(c => c.Content));
    }
}
