// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.UnitTests.Utils;
using Microsoft.Extensions.AI;

namespace CommunityToolkit.DataRetrieval.UnitTests.Retrieval;

public class SelfRagOrchestratorTests
{
    [Fact]
    public void Constructor_ThrowsOnNullChatClient()
    {
        Assert.Throws<ArgumentNullException>("chatClient", () => new SelfRagOrchestrator(null!));
    }

    [Fact]
    public async Task GenerateAsync_NeedsRetrieval_RetrievesChunks()
    {
        int callCount = 0;
        using var client = new TestChatClient
        {
            GetResponseAsyncCallback = (messages, options, ct) =>
            {
                callCount++;
                string json = callCount switch
                {
                    1 => """{"needsRetrieval": true, "reasoning": "technical question"}""",
                    2 => "The answer is based on retrieved context.",
                    3 => """{"relevance": 5, "faithfulness": 5, "critique": "excellent"}""",
                    _ => "{}"
                };
                return Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(
                    new Microsoft.Extensions.AI.ChatMessage(
                        Microsoft.Extensions.AI.ChatRole.Assistant, json)));
            }
        };

        var collection = new TestVectorStoreCollection();
        collection.AddSearchResult("relevant chunk", 0.9);

        var orchestrator = new SelfRagOrchestrator(client);
        var result = await orchestrator.GenerateAsync(
            collection, "How does DI work?",
            r => (string)r["content"]!);

        Assert.True(result.NeedsRetrieval);
        Assert.NotEmpty(result.RetrievedChunks);
        Assert.NotEmpty(result.Answer);
    }

    [Fact]
    public async Task GenerateAsync_NoRetrieval_GeneratesFromKnowledge()
    {
        int callCount = 0;
        using var client = new TestChatClient
        {
            GetResponseAsyncCallback = (messages, options, ct) =>
            {
                callCount++;
                string json = callCount switch
                {
                    1 => """{"needsRetrieval": false, "reasoning": "general knowledge"}""",
                    2 => "The answer from general knowledge.",
                    3 => """{"relevance": 4, "faithfulness": 4, "critique": "good"}""",
                    _ => "{}"
                };
                return Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(
                    new Microsoft.Extensions.AI.ChatMessage(
                        Microsoft.Extensions.AI.ChatRole.Assistant, json)));
            }
        };

        var collection = new TestVectorStoreCollection();
        var orchestrator = new SelfRagOrchestrator(client);
        var result = await orchestrator.GenerateAsync(
            collection, "What is water?",
            r => (string)r["content"]!);

        Assert.False(result.NeedsRetrieval);
        Assert.Empty(result.RetrievedChunks);
    }

    [Fact]
    public async Task GenerateAsync_LowScore_RetriesWithForcedRetrieval()
    {
        int callCount = 0;
        using var client = new TestChatClient
        {
            GetResponseAsyncCallback = (messages, options, ct) =>
            {
                callCount++;
                string json = callCount switch
                {
                    1 => """{"needsRetrieval": false, "reasoning": "try without"}""",
                    2 => "Weak answer.",
                    3 => """{"relevance": 1, "faithfulness": 1, "critique": "poor"}""",
                    4 => "Better answer with context.",
                    5 => """{"relevance": 4, "faithfulness": 4, "critique": "improved"}""",
                    _ => "{}"
                };
                return Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(
                    new Microsoft.Extensions.AI.ChatMessage(
                        Microsoft.Extensions.AI.ChatRole.Assistant, json)));
            }
        };

        var collection = new TestVectorStoreCollection();
        collection.AddSearchResult("helpful context", 0.9);

        var orchestrator = new SelfRagOrchestrator(client) { AcceptanceThreshold = 3.0 };
        var result = await orchestrator.GenerateAsync(
            collection, "complex question",
            r => (string)r["content"]!);

        Assert.True(callCount >= 4, "Should have retried after low score");
    }

    [Fact]
    public async Task GenerateAsync_RetriesUntilTheThresholdOrMaxRetries()
    {
        // Scores 1 and 2 are below the threshold of 3: the second retry runs, and its answer, with 5, is accepted.
        var responses = new Queue<string>([
            """{"needsRetrieval": true}""",
            "initial", """{"relevance": 1, "faithfulness": 1}""",
            "first retry", """{"relevance": 2, "faithfulness": 2}""",
            "second retry", """{"relevance": 5, "faithfulness": 5}""",
        ]);
        using var client = new TestChatClient
        {
            GetResponseAsyncCallback = (_, _, _) =>
                Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, responses.Dequeue()))),
        };
        var collection = new SearchMapCollection().Map("q", Doc.Of("passage"));
        var orchestrator = new SelfRagOrchestrator(client) { MaxRetries = 2 };

        var result = await orchestrator.GenerateAsync(collection, "q", d => d.Text);

        Assert.Equal("second retry", result.Answer);
        Assert.Equal(5, result.AverageScore);
        Assert.Empty(responses);
    }

    [Fact]
    public async Task GenerateAsync_MaxRetriesZero_NoRetryEvenIfLowScore()
    {
        int callCount = 0;
        using var client = new TestChatClient
        {
            GetResponseAsyncCallback = (messages, options, ct) =>
            {
                callCount++;
                string json = callCount switch
                {
                    1 => """{"needsRetrieval": false, "reasoning": "try"}""",
                    2 => "Bad answer.",
                    3 => """{"relevance": 1, "faithfulness": 1, "critique": "terrible"}""",
                    _ => "{}"
                };
                return Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(
                    new Microsoft.Extensions.AI.ChatMessage(
                        Microsoft.Extensions.AI.ChatRole.Assistant, json)));
            }
        };

        var collection = new TestVectorStoreCollection();
        var orchestrator = new SelfRagOrchestrator(client) { MaxRetries = 0 };
        var result = await orchestrator.GenerateAsync(
            collection, "test",
            r => (string)r["content"]!);

        Assert.Equal(3, callCount); // No retry calls
        Assert.Equal(1.0, result.AverageScore);
    }

    [Fact]
    public async Task GenerateAsync_KnowledgeDescription_IsInTheRetrievalDecision()
    {
        string? decisionPrompt = null;
        var client = new TestChatClient
        {
            GetResponseAsyncCallback = (messages, _, _) =>
            {
                decisionPrompt ??= messages.Last().Text;
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                    "{\"needsRetrieval\": true, \"reasoning\": \"on topic\", \"relevance\": 5, \"faithfulness\": 5, \"critique\": \"ok\"}")));
            },
        };
        var collection = new TestVectorStoreCollection();
        collection.AddSearchResult("Open Settings, choose Security and select Reset password.", 0.9);
        var orchestrator = new SelfRagOrchestrator(client) { KnowledgeDescription = "the IT policies and how-to guides of Contoso" };

        var result = await orchestrator.GenerateAsync(collection, "How do I reset my password?", r => (string)r["content"]!);

        Assert.Contains("The knowledge base contains the IT policies and how-to guides of Contoso.", decisionPrompt);
        Assert.True(result.NeedsRetrieval);
    }

    [Fact]
    public async Task GenerateAsync_ServiceError_Throws()
    {
        using var client = TestChatClient.WithException(new InvalidOperationException("model down"));
        var collection = new TestVectorStoreCollection();
        collection.AddSearchResult("context", 0.9);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new SelfRagOrchestrator(client).GenerateAsync(collection, "query", r => (string)r["content"]!));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task GenerateAsync_ServiceJsonError_Throws(int failingCall)
    {
        // A JsonException of the service in the retrieval decision (call 1) or in the critique (call 3) is not an
        // unreadable answer of the model.
        int call = 0;
        using var client = new TestChatClient
        {
            GetResponseAsyncCallback = (_, _, _) => ++call == failingCall
                ? throw new System.Text.Json.JsonException("invalid envelope")
                : Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, call == 1 ? """{"needsRetrieval": true}""" : "an answer"))),
        };
        var collection = new SearchMapCollection().Map("q", Doc.Of("passage"));

        await Assert.ThrowsAsync<System.Text.Json.JsonException>(
            () => new SelfRagOrchestrator(client).GenerateAsync(collection, "q", d => d.Text));
    }

    [Fact]
    public async Task GenerateAsync_UnreadableDecision_Retrieves()
    {
        var calls = 0;
        var client = new TestChatClient
        {
            GetResponseAsyncCallback = (_, _, _) => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                ++calls == 1 ? "not valid json" : "{\"relevance\": 5, \"faithfulness\": 5, \"critique\": \"ok\"}"))),
        };
        var collection = new TestVectorStoreCollection();
        collection.AddSearchResult("context", 0.9);

        var result = await new SelfRagOrchestrator(client).GenerateAsync(collection, "query", r => (string)r["content"]!);

        Assert.True(result.NeedsRetrieval);
    }
}
