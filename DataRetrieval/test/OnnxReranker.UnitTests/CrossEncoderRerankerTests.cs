// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

public class CrossEncoderRerankerTests(RerankerModel model)
{
    private const string Query = "How do I reset my password?";
    private const string Answer = "To reset your password, open Settings, choose Security and select Reset password.";

    private CrossEncoderReranker CreateReranker(int batchSize = 32)
        => new(new CrossEncoderRerankerOptions { ModelPath = model.ModelPath, TokenizerPath = model.TokenizerPath, BatchSize = batchSize });

    private static List<RetrievalChunk> Chunks() =>
    [
        new("The cafeteria opens at 8 am and closes at 3 pm.", 0.9),
        new(Answer, 0.5),
        new("Invoices are sent by email at the end of every month.", 0.7),
    ];

    [Fact]
    public async Task RanksTheRelevantPassageFirst()
    {
        using var reranker = CreateReranker();

        var reranked = await reranker.RerankAsync(Query, Chunks());

        Assert.Equal(Answer, reranked[0].Content);
    }
}
