// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.UnitTests.Utils;

namespace CommunityToolkit.DataRetrieval.UnitTests.Retrieval;

public class AdaptiveRouterTests
{
    [Fact]
    public void Constructor_ThrowsOnNullChatClient()
    {
        Assert.Throws<ArgumentNullException>("chatClient", () => new AdaptiveRouter(null!));
    }

    [Theory]
    [InlineData("vector", "Vector")]
    [InlineData("tree", "CollapsedTree")]
    [InlineData("entity", "EntityFiltered")]
    public async Task ProcessAsync_ValidParadigm_SetsMetadata(string paradigm, string searchParadigm)
    {
        using var client = TestChatClient.WithJsonResponse(
            $$"""{"paradigm": "{{paradigm}}", "entity": "Contoso", "reasoning": "test reasoning"}""");
        var router = new AdaptiveRouter(client);
        var query = new RetrievalQuery("test query");

        var output = await router.ProcessAsync(query);

        Assert.Equal(searchParadigm, output.Metadata["search_paradigm"]);
        Assert.Equal(paradigm == "entity", output.Metadata.ContainsKey("entity"));
    }

    [Fact]
    public async Task ProcessAsync_EntityParadigm_StoresTheNameOfTheEntity()
    {
        using var client = TestChatClient.WithJsonResponse("""{"paradigm": "entity", "entity": " Contoso ", "reasoning": "a company"}""");
        var router = new AdaptiveRouter(client);

        var output = await router.ProcessAsync(new RetrievalQuery("Which projects does Contoso run?"));

        Assert.Equal("EntityFiltered", output.Metadata["search_paradigm"]);
        Assert.Equal("Contoso", output.Metadata["entity"]);
    }

    [Theory]
    [InlineData("""{"paradigm": "entity", "reasoning": "a company"}""")]
    [InlineData("""{"paradigm": "entity", "entity": " ", "reasoning": "a company"}""")]
    public async Task ProcessAsync_EntityParadigmWithoutAName_DefaultsToVector(string answer)
    {
        using var client = TestChatClient.WithJsonResponse(answer);
        var router = new AdaptiveRouter(client);

        var output = await router.ProcessAsync(new RetrievalQuery("Which projects does Contoso run?"));

        Assert.Equal("Vector", output.Metadata["search_paradigm"]);
        Assert.False(output.Metadata.ContainsKey("entity"));
    }

    [Fact]
    public async Task ProcessAsync_InvalidParadigm_DefaultsToVector()
    {
        using var client = TestChatClient.WithJsonResponse(
            """{"paradigm": "unknown_paradigm", "reasoning": "bad"}""");
        var router = new AdaptiveRouter(client);
        var query = new RetrievalQuery("test query");

        var output = await router.ProcessAsync(query);

        Assert.Equal("Vector", output.Metadata["search_paradigm"]);
    }

    [Fact]
    public async Task ProcessAsync_ServiceError_Throws()
    {
        using var client = TestChatClient.WithException(new InvalidOperationException("fail"));
        var router = new AdaptiveRouter(client);

        await Assert.ThrowsAsync<InvalidOperationException>(() => router.ProcessAsync(new RetrievalQuery("test query")));
    }

    [Fact]
    public async Task ProcessAsync_ServiceJsonError_Throws()
    {
        // A JsonException of the service, such as an unreadable response envelope, is not an unreadable answer of the model.
        using var client = TestChatClient.WithException(new System.Text.Json.JsonException("invalid envelope"));
        var router = new AdaptiveRouter(client);

        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => router.ProcessAsync(new RetrievalQuery("test query")));
    }

    [Fact]
    public async Task ProcessAsync_UnreadableAnswer_DefaultsToVector()
    {
        using var client = TestChatClient.WithJsonResponse("not valid json");
        var router = new AdaptiveRouter(client);
        var query = new RetrievalQuery("test query");

        var output = await router.ProcessAsync(query);

        Assert.Equal("Vector", output.Metadata["search_paradigm"]);
    }

    [Fact]
    public async Task ProcessAsync_StoresReasoningWhenPresent()
    {
        using var client = TestChatClient.WithJsonResponse(
            """{"paradigm": "tree", "reasoning": "broad question about architecture"}""");
        var router = new AdaptiveRouter(client);
        var query = new RetrievalQuery("what are the design patterns used?");

        var output = await router.ProcessAsync(query);

        Assert.Equal("broad question about architecture", output.Metadata["router_reasoning"]);
    }

    [Fact]
    public async Task ProcessAsync_NullReasoning_NoMetadataKey()
    {
        using var client = TestChatClient.WithJsonResponse("""{"paradigm": "vector"}""");
        var router = new AdaptiveRouter(client);
        var query = new RetrievalQuery("test");

        var output = await router.ProcessAsync(query);

        Assert.Equal("Vector", output.Metadata["search_paradigm"]);
    }
}
