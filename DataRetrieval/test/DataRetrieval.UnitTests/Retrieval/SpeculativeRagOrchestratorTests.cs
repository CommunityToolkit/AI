// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.UnitTests.Utils;

namespace CommunityToolkit.DataRetrieval.UnitTests.Retrieval;

public class SpeculativeRagOrchestratorTests
{
    [Fact]
    public void Constructor_ThrowsOnNullDrafterClient()
    {
        using var verifier = TestChatClient.WithJsonResponse("{}");
        Assert.Throws<ArgumentNullException>("drafterClient",
            () => new SpeculativeRagOrchestrator(null!, verifier));
    }

    [Fact]
    public void Constructor_ThrowsOnNullVerifierClient()
    {
        using var drafter = TestChatClient.WithJsonResponse("{}");
        Assert.Throws<ArgumentNullException>("verifierClient",
            () => new SpeculativeRagOrchestrator(drafter, null!));
    }

    [Fact]
    public async Task GenerateAsync_ProducesDraftsInParallel()
    {
        using var drafter = new TestChatClient
        {
            GetResponseAsyncCallback = (_, _, _) =>
                Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(
                    new Microsoft.Extensions.AI.ChatMessage(
                        Microsoft.Extensions.AI.ChatRole.Assistant,
                        "Draft answer about the topic.")))
        };
        using var verifier = TestChatClient.WithJsonResponse(
            """{"bestDraftIndex": 1, "confidence": 0.9, "reasoning": "draft 1 is best"}""");

        var collection = new TestVectorStoreCollection();
        collection.AddSearchResult("chunk1", 0.9);
        collection.AddSearchResult("chunk2", 0.8);

        var orchestrator = new SpeculativeRagOrchestrator(drafter, verifier)
        {
            DraftCount = 3
        };
        var result = await orchestrator.GenerateAsync(
            collection, "test query",
            r => (string)r["content"]!);

        Assert.Equal(3, result.Drafts.Count);
        Assert.NotEmpty(result.Answer);
        Assert.True(result.ParallelDraftMs >= 0);
    }

    [Fact]
    public async Task GenerateAsync_SelectsBestDraft()
    {
        int draftIndex = 0;
        using var drafter = new TestChatClient
        {
            GetResponseAsyncCallback = (_, _, _) =>
            {
                var idx = Interlocked.Increment(ref draftIndex);
                return Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(
                    new Microsoft.Extensions.AI.ChatMessage(
                        Microsoft.Extensions.AI.ChatRole.Assistant,
                        $"Draft {idx} answer.")));
            }
        };
        using var verifier = TestChatClient.WithJsonResponse(
            """{"bestDraftIndex": 2, "confidence": 0.85, "reasoning": "draft 2 most accurate"}""");

        var collection = new TestVectorStoreCollection();
        collection.AddSearchResult("context", 0.9);

        var orchestrator = new SpeculativeRagOrchestrator(drafter, verifier) { DraftCount = 3 };
        var result = await orchestrator.GenerateAsync(
            collection, "query",
            r => (string)r["content"]!);

        Assert.Equal(2, result.BestDraftIndex);
        Assert.Equal(0.85, result.Confidence);
    }

    [Fact]
    public async Task GenerateAsync_WritesEveryDraftWithAPassage()
    {
        // One passage and three drafts: each draft gets the passage. The drafter answers with its prompt.
        using var drafter = new TestChatClient
        {
            GetResponseAsyncCallback = (messages, _, _) =>
                Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(
                    new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.Assistant, messages.Last().Text))),
        };
        using var verifier = TestChatClient.WithJsonResponse("""{"bestDraftIndex": 3, "confidence": 0.9}""");
        var collection = new SearchMapCollection().Map("q", Doc.Of("the only passage"));

        var result = await new SpeculativeRagOrchestrator(drafter, verifier).GenerateAsync(collection, "q", d => d.Text);

        Assert.Equal(3, result.Drafts.Count);
        Assert.All(result.Drafts, d => Assert.Contains("the only passage", d.Text));
    }

    [Fact]
    public async Task GenerateAsync_UnreadableVerification_FallsBackToFirstDraft()
    {
        using var drafter = new TestChatClient
        {
            GetResponseAsyncCallback = (_, _, _) =>
                Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(
                    new Microsoft.Extensions.AI.ChatMessage(
                        Microsoft.Extensions.AI.ChatRole.Assistant,
                        "Fallback draft.")))
        };
        using var verifier = TestChatClient.WithJsonResponse("not valid json");

        var collection = new TestVectorStoreCollection();
        collection.AddSearchResult("context", 0.9);

        var orchestrator = new SpeculativeRagOrchestrator(drafter, verifier) { DraftCount = 2 };
        var result = await orchestrator.GenerateAsync(
            collection, "query",
            r => (string)r["content"]!);

        Assert.Equal(1, result.BestDraftIndex);
        Assert.Equal(0.5, result.Confidence);
        Assert.Equal("verification failed", result.VerificationReasoning);
    }

    [Fact]
    public async Task GenerateAsync_IndexOfNoDraft_FallsBackToFirstDraft()
    {
        // The answer is valid JSON, but there is no draft 99: the result is the first draft, with its index.
        int draft = 0;
        using var drafter = new TestChatClient
        {
            GetResponseAsyncCallback = (_, _, _) =>
                Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(
                    new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.Assistant, $"draft {Interlocked.Increment(ref draft)}"))),
        };
        using var verifier = TestChatClient.WithJsonResponse("""{"bestDraftIndex": 99, "confidence": 0.8, "reasoning": "draft 99"}""");
        var collection = new SearchMapCollection().Map("q", Doc.Of("a"), Doc.Of("b"), Doc.Of("c"));

        var result = await new SpeculativeRagOrchestrator(drafter, verifier).GenerateAsync(collection, "q", d => d.Text);

        Assert.Equal(result.Drafts[0].Text, result.Answer);
        Assert.Equal(result.Drafts[0].Index, result.BestDraftIndex);
        Assert.Equal(0.5, result.Confidence);
        Assert.Equal("verification failed", result.VerificationReasoning);
    }

    [Fact]
    public async Task GenerateAsync_VerifierServiceError_Throws()
    {
        using var drafter = TestChatClient.WithJsonResponse("A draft.");
        using var verifier = TestChatClient.WithException(new InvalidOperationException("verifier down"));
        var collection = new TestVectorStoreCollection();
        collection.AddSearchResult("context", 0.9);
        var orchestrator = new SpeculativeRagOrchestrator(drafter, verifier) { DraftCount = 2 };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => orchestrator.GenerateAsync(collection, "query", r => (string)r["content"]!));
    }

    [Fact]
    public async Task GenerateAsync_VerifierServiceJsonError_Throws()
    {
        // A JsonException of the service, such as an unreadable response envelope, is not an unreadable answer of the model.
        using var drafter = TestChatClient.WithJsonResponse("A draft.");
        using var verifier = TestChatClient.WithException(new System.Text.Json.JsonException("invalid envelope"));
        var collection = new SearchMapCollection().Map("q", Doc.Of("passage"));
        var orchestrator = new SpeculativeRagOrchestrator(drafter, verifier) { DraftCount = 2 };

        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => orchestrator.GenerateAsync(collection, "q", d => d.Text));
    }
}
