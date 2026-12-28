// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.UnitTests.Utils;
using Microsoft.Extensions.AI;

namespace CommunityToolkit.DataRetrieval.UnitTests.Retrieval;

public class CancellationTests
{
    public static TheoryData<string> Steps => ["MultiQueryExpander", "HydeQueryTransformer", "AdaptiveRouter", "LlmReranker", "CragValidator", "SelfRagOrchestrator", "SpeculativeRagOrchestrator"];

    [Theory]
    [MemberData(nameof(Steps))]
    public async Task ACanceledCallThrowsInsteadOfFallingBack(string step)
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var client = new TestChatClient
        {
            GetResponseAsyncCallback = (_, _, token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "{}")));
            },
        };
        var results = new RetrievalResults { Chunks = [new("a", 0.9), new("b", 0.8), new("c", 0.7)] };
        var collection = new TestVectorStoreCollection();

        Task call = step switch
        {
            "MultiQueryExpander" => new MultiQueryExpander(client).ProcessAsync(new RetrievalQuery("q"), cts.Token),
            "HydeQueryTransformer" => new HydeQueryTransformer(client).ProcessAsync(new RetrievalQuery("q"), cts.Token),
            "AdaptiveRouter" => new AdaptiveRouter(client).ProcessAsync(new RetrievalQuery("q"), cts.Token),
            "LlmReranker" => new LlmReranker(client).ProcessAsync(results, new RetrievalQuery("q"), cts.Token),
            "CragValidator" => new CragValidator(client).ProcessAsync(results, new RetrievalQuery("q"), cts.Token),
            "SelfRagOrchestrator" => new SelfRagOrchestrator(client).GenerateAsync(collection, "q", r => (string)r["content"]!, cancellationToken: cts.Token),
            _ => new SpeculativeRagOrchestrator(client, client).GenerateAsync(collection, "q", r => (string)r["content"]!, cancellationToken: cts.Token),
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
    }
}
