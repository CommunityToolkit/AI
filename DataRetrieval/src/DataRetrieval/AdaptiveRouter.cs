// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;

namespace CommunityToolkit.DataRetrieval;

/// <summary>
/// Adaptive RAG router — classifies queries and routes to the appropriate search paradigm.
/// </summary>
/// <remarks>
/// Routes between:
/// <list type="bullet">
///   <item>Vector: specific factual queries → standard vector search</item>
///   <item>CollapsedTree: broad/thematic queries → the summaries and the passages of a tree index together</item>
///   <item>EntityFiltered: entity-specific queries → the search filtered by <see cref="RetrievalSearchOptions{TRecord}.EntityFilter"/>
///   for the name of the entity, which the router stores as "entity" in <see cref="RetrievalQuery.Metadata"/></item>
/// </list>
/// Without an <see cref="RetrievalSearchOptions{TRecord}.EntityFilter"/>, the entity-specific queries are searched as the others.
/// </remarks>
public class AdaptiveRouter : RetrievalQueryProcessor
{
    private readonly IChatClient _chatClient;

    /// <summary>
    /// Initializes a new instance of the <see cref="AdaptiveRouter"/> class.
    /// </summary>
    /// <param name="chatClient">The chat client for LLM inference.</param>
    public AdaptiveRouter(IChatClient chatClient)
    {
        _chatClient = chatClient ?? throw new ArgumentNullException(nameof(chatClient));
    }

    /// <inheritdoc/>
    public override async Task<RetrievalQuery> ProcessAsync(
        RetrievalQuery query, CancellationToken cancellationToken = default)
    {
        var prompt = $$"""
            Classify this search query into one of these categories:
            - "vector": specific factual question about a particular topic, API, or concept
            - "tree": broad/thematic question requiring multi-document overview or summary
            - "entity": question about a specific named entity (person, organization, technology)

            Query: "{{query.Text}}"

            For "entity", "entity" is the name of the entity as the query writes it; for the other categories it is null.
            Return ONLY valid JSON: {"paradigm": "vector", "entity": null, "reasoning": "one sentence"}
            """;

        var response = await _chatClient.GetResponseAsync(prompt,
            new ChatOptions
            {
                MaxOutputTokens = 100,
                ResponseFormat = ChatResponseFormat.Json
            }, cancellationToken);

        // Only the answer of the model is read here: an error of the service goes to the caller.
        string paradigm;
        try
        {
            var result = JsonSerializer.Deserialize<RouterResponse>(
                response.Text ?? "{}", JsonDefaults.Options);

            // The categories of the prompt become the paradigms that the pipeline reads. An entity without a name
            // gives nothing to filter by.
            paradigm = result?.Paradigm switch
            {
                "tree" => SearchParadigms.CollapsedTree,
                "entity" when !string.IsNullOrWhiteSpace(result.Entity) => SearchParadigms.EntityFiltered,
                _ => SearchParadigms.Vector
            };

            if (paradigm == SearchParadigms.EntityFiltered)
                query.Metadata[SearchParadigms.EntityKey] = result!.Entity!.Trim();

            if (result?.Reasoning is not null)
                query.Metadata["router_reasoning"] = result.Reasoning;
        }
        catch (JsonException)
        {
            paradigm = SearchParadigms.Vector;
        }

        query.Metadata[SearchParadigms.Key] = paradigm;
        return query;
    }

    private sealed class RouterResponse
    {
        [JsonPropertyName("paradigm")]
        public string Paradigm { get; set; } = "vector";

        [JsonPropertyName("entity")]
        public string? Entity { get; set; }

        [JsonPropertyName("reasoning")]
        public string? Reasoning { get; set; }
    }
}
