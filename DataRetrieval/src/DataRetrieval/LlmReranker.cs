// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;

namespace CommunityToolkit.DataRetrieval;

/// <summary>
/// LLM-based reranker — asks the model to rank passages by relevance to the query.
/// Implements <see cref="RetrievalResultProcessor"/> for pipeline integration.
/// </summary>
public class LlmReranker : RetrievalResultProcessor
{
    private readonly IChatClient _chatClient;

    /// <summary>Maximum number of results to return after reranking.</summary>
    public int MaxResults { get; init; } = 5;

    /// <summary>Maximum candidate passages to send to the LLM (controls token cost).</summary>
    public int MaxCandidates { get; init; } = 8;

    /// <summary>Maximum preview length per passage (characters).</summary>
    public int PreviewLength { get; init; } = 200;

    /// <summary>
    /// Initializes a new instance of the <see cref="LlmReranker"/> class.
    /// </summary>
    /// <param name="chatClient">The chat client for LLM inference.</param>
    public LlmReranker(IChatClient chatClient)
    {
        _chatClient = chatClient ?? throw new ArgumentNullException(nameof(chatClient));
    }

    /// <inheritdoc/>
    public override async Task<RetrievalResults> ProcessAsync(
        RetrievalResults results, RetrievalQuery query, CancellationToken cancellationToken = default)
    {
        // Two passages or fewer stay in the order of the search, unless MaxResults leaves one out: the model chooses then.
        if (results.Chunks.Count <= Math.Min(2, MaxResults))
            return results;

        var candidates = results.Chunks.Take(MaxCandidates).ToList();
        var rankedIndices = await GetRankedIndicesAsync(
            query.Text, candidates, cancellationToken);

        var reranked = rankedIndices
            .Where(idx => idx >= 1 && idx <= candidates.Count)
            .Distinct()
            .Take(MaxResults)
            .Select(idx => candidates[idx - 1])
            .ToList();

        if (reranked.Count == 0)
            reranked = candidates.Take(MaxResults).ToList();

        results.Chunks = reranked;
        results.Metadata["reranked"] = true;
        results.Metadata["reranked_count"] = reranked.Count;
        return results;
    }

    private async Task<int[]> GetRankedIndicesAsync(
        string query, IList<RetrievalChunk> candidates, CancellationToken ct)
    {
        var passagesBlock = string.Join("\n",
            candidates.Select((c, i) =>
            {
                var preview = c.Content.Length > PreviewLength
                    ? c.Content[..PreviewLength] + "..."
                    : c.Content;
                return $"[{i + 1}] {preview}";
            }));

        var prompt = $$"""
            Rank these passages by relevance to the query. Return the passage numbers
            in order from most to least relevant.

            Query: {{query}}
            Passages:
            {{passagesBlock}}

            Return ONLY valid JSON: {"rankedIndices": [3, 1, 5, 2, 4]}
            """;

        var options = new ChatOptions
        {
            MaxOutputTokens = 100,
            ResponseFormat = ChatResponseFormat.Json
        };

        var response = await _chatClient.GetResponseAsync(prompt, options, ct);

        // Only the answer of the model is read here: an error of the service goes to the caller.
        try
        {
            var result = JsonSerializer.Deserialize<RerankingResponse>(
                response.Text ?? "{}", JsonDefaults.Options);
            return result?.RankedIndices ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private sealed class RerankingResponse
    {
        [JsonPropertyName("rankedIndices")]
        public int[] RankedIndices { get; set; } = [];
    }
}
