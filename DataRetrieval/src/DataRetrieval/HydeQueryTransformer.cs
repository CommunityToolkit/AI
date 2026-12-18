// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Extensions.AI;

namespace CommunityToolkit.DataRetrieval;

/// <summary>
/// Hypothetical Document Embedding (HyDE) — generates a hypothetical answer to the query,
/// then searches using that answer's embedding instead of the raw query.
/// This bridges the query-document semantic gap.
/// </summary>
public class HydeQueryTransformer : RetrievalQueryProcessor
{
    private readonly IChatClient _chatClient;

    /// <summary>
    /// Initializes a new instance of the <see cref="HydeQueryTransformer"/> class.
    /// </summary>
    /// <param name="chatClient">The chat client for LLM inference.</param>
    public HydeQueryTransformer(IChatClient chatClient)
    {
        _chatClient = chatClient ?? throw new ArgumentNullException(nameof(chatClient));
    }

    /// <inheritdoc/>
    public override async Task<RetrievalQuery> ProcessAsync(
        RetrievalQuery query, CancellationToken cancellationToken = default)
    {
        var prompt = $"""
            Write a short, factual paragraph (3-4 sentences) that would directly answer this question.
            Write as if you are a documentation page. Do NOT include any preamble or explanation.

            Question: {query.Text}
            """;

        var options = new ChatOptions
        {
            MaxOutputTokens = 250
        };

        var response = await _chatClient.GetResponseAsync(prompt, options, cancellationToken);
        var hypothetical = (response.Text ?? "").Trim();

        // An empty answer keeps the original query; errors of the service reach the caller.
        if (string.IsNullOrWhiteSpace(hypothetical))
            return query;

        query.Variants = [hypothetical];
        query.Metadata["hyde_hypothetical"] = hypothetical;
        return query;
    }
}
