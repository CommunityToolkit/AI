// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.VectorData;
using Microsoft.Shared.Diagnostics;
using static CommunityToolkit.DataRetrieval.DiagnosticsConstants;

namespace CommunityToolkit.DataRetrieval;

#pragma warning disable IDE0058 // Expression value is never used
#pragma warning disable IDE0063 // Use simple 'using' statement

/// <summary>
/// Represents a pipeline for retrieving data from a vector store with pre- and post-processing.
/// </summary>
/// <remarks>
/// Flow: query → <see cref="QueryProcessors"/> → vector search → <see cref="ResultProcessors"/> → results.
/// With an empty processor list, this behaves identically to a raw
/// <see cref="VectorStoreCollection{TKey, TRecord}.SearchAsync"/> call.
/// </remarks>
public sealed class RetrievalPipeline : IDisposable
{
    private readonly ActivitySource _activitySource;
    private readonly ILogger? _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="RetrievalPipeline"/> class.
    /// </summary>
    /// <param name="options">The options for the retrieval pipeline.</param>
    /// <param name="loggerFactory">The logger factory for creating loggers.</param>
    public RetrievalPipeline(
        RetrievalPipelineOptions? options = null,
        ILoggerFactory? loggerFactory = null)
    {
        _activitySource = new((options ?? new()).ActivitySourceName);
        _logger = loggerFactory?.CreateLogger<RetrievalPipeline>();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _activitySource.Dispose();
    }

    /// <summary>
    /// Gets the pre-search query processors (e.g., query expansion, HyDE).
    /// </summary>
    public IList<RetrievalQueryProcessor> QueryProcessors { get; } = [];

    /// <summary>
    /// Gets the post-search result processors (e.g., re-ranking, CRAG).
    /// </summary>
    public IList<RetrievalResultProcessor> ResultProcessors { get; } = [];

    /// <summary>
    /// Processes a query through the retrieval pipeline: query processing → vector search → result processing.
    /// </summary>
    /// <typeparam name="TKey">The vector store key type.</typeparam>
    /// <typeparam name="TRecord">The vector store record type.</typeparam>
    /// <param name="collection">The vector store collection to search.</param>
    /// <param name="query">The user query.</param>
    /// <param name="top">Maximum results to retrieve per search variant.</param>
    /// <param name="contentSelector">Extracts text content from a record for result processing.</param>
    /// <param name="searchOptions">The filter and the kind of search of the search stage.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The retrieval results.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="collection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="query"/> is <see langword="null"/> or empty.</exception>
    [UnconditionalSuppressMessage("ReflectionAnalysis", "IL2075",
        Justification = "Record properties are accessed for diagnostic metadata population only.")]
    public async Task<RetrievalResults> ProcessAsync<TKey, TRecord>(
        VectorStoreCollection<TKey, TRecord> collection,
        string query,
        int top = 5,
        Func<TRecord, string>? contentSelector = null,
        RetrievalSearchOptions<TRecord>? searchOptions = null,
        CancellationToken cancellationToken = default)
        where TKey : notnull
        where TRecord : class
    {
        Throw.IfNull(collection);
        Throw.IfNullOrEmpty(query);

        using (Activity? rootActivity = _activitySource.StartActivity("RetrievalPipeline.Process"))
        {
            rootActivity?.SetTag("rag.query", query)
                         .SetTag("rag.top", top);

            // Phase 1: Pre-query processing
            var retrievalQuery = new RetrievalQuery(query);

            foreach (var processor in QueryProcessors)
            {
                _logger?.RunningQueryProcessor(processor.GetType().Name);
                retrievalQuery = await processor.ProcessAsync(retrievalQuery, cancellationToken).ConfigureAwait(false);
            }

            rootActivity?.SetTag("rag.query.variants", retrievalQuery.Variants.Count);

            // Phase 2: Vector search (paradigm-aware)
            var chunksPerVariant = new List<List<RetrievalChunk>>();
            bool isCollapsedTree = retrievalQuery.Metadata.TryGetValue(SearchParadigms.Key, out var paradigm)
                && SearchParadigms.CollapsedTree.Equals(paradigm?.ToString(), StringComparison.OrdinalIgnoreCase);
            int searchTop = isCollapsedTree ? top * 3 : top;

            // The query about a named entity, with a filter for its records: they must match the filter of the search too.
            var filter = searchOptions?.Filter;
            if (SearchParadigms.EntityFiltered.Equals(paradigm?.ToString(), StringComparison.OrdinalIgnoreCase)
                && retrievalQuery.Metadata.TryGetValue(SearchParadigms.EntityKey, out var entity)
                && entity is string { Length: > 0 } entityName
                && searchOptions?.EntityFilter is { } entityFilter)
            {
                filter = ParameterReplacer.And(filter, entityFilter(entityName));
                rootActivity?.SetTag("rag.search_paradigm", SearchParadigms.EntityFiltered);
            }

            // A collection can implement the hybrid search and not offer it, as Chroma and Milvus do without a
            // full-text indexed property: GetService tells.
            var hybrid = searchOptions?.UseHybridSearch == true
                ? collection.GetService(typeof(IKeywordHybridSearchable<TRecord>)) as IKeywordHybridSearchable<TRecord>
                : null;

            foreach (string variant in retrievalQuery.Variants)
            {
                _logger?.SearchingVariant(variant.Length > 80 ? variant[..80] : variant);
                var searchResults = hybrid is not null
                    ? hybrid.HybridSearchAsync(
                        variant,
                        searchOptions!.KeywordSelector?.Invoke(variant) ?? Keywords(variant),
                        searchTop,
                        new HybridSearchOptions<TRecord> { Filter = filter },
                        cancellationToken)
                    : collection.SearchAsync(
                        variant, searchTop, new VectorSearchOptions<TRecord> { Filter = filter }, cancellationToken);
                var variantChunks = new List<RetrievalChunk>();
                chunksPerVariant.Add(variantChunks);

                await foreach (var result in searchResults.ConfigureAwait(false))
                {
                    string content = contentSelector is not null && result.Record is not null
                        ? contentSelector(result.Record)
                        : result.Record?.ToString() ?? string.Empty;

                    var chunk = new RetrievalChunk(content, result.Score ?? 0.0);

                    // Populate record dictionary for downstream reconstruction
                    if (result.Record is IEnumerable<KeyValuePair<string, object?>> entries)
                    {
                        // The records of dynamic collections are dictionaries: their entries are the fields.
                        foreach (var entry in entries)
                        {
                            chunk.Record[entry.Key] = entry.Value;
                        }
                    }
                    else if (result.Record is not null)
                    {
                        foreach (var prop in result.Record.GetType().GetProperties())
                        {
                            // An indexer has no single value to read.
                            if (prop.CanRead && prop.GetIndexParameters().Length == 0)
                            {
                                chunk.Record[prop.Name] = prop.GetValue(result.Record);
                            }
                        }
                    }

                    variantChunks.Add(chunk);
                }
            }

            // Deduplicate by content if multiple variants returned overlapping results
            List<RetrievalChunk> allChunks = retrievalQuery.Variants.Count > 1
                ? DeduplicateWithRrf(chunksPerVariant)
                : chunksPerVariant.SelectMany(variantChunks => variantChunks).ToList();

            // Collapsed tree: the summaries and the passages of a tree index, found by the same search
            if (isCollapsedTree)
            {
                int resultsPerLevel = retrievalQuery.Metadata.TryGetValue(SearchParadigms.ResultsPerLevelKey, out var rpl) && rpl is int r ? r : 3;
                allChunks = ApplyCollapsedTree(allChunks, resultsPerLevel, top);
                rootActivity?.SetTag("rag.search_paradigm", SearchParadigms.CollapsedTree);
            }

            var results = new RetrievalResults { Chunks = allChunks };
            rootActivity?.SetTag("rag.results.count", results.Chunks.Count);

            // Phase 3: Post-search result processing
            foreach (var processor in ResultProcessors)
            {
                _logger?.RunningResultProcessor(processor.GetType().Name);
                results = await processor.ProcessAsync(results, retrievalQuery, cancellationToken).ConfigureAwait(false);
            }

            rootActivity?.SetTag("rag.results.final_count", results.Chunks.Count);
            return results;
        }
    }

    /// <summary>
    /// Returns the words of a query variant, as keywords for a hybrid search.
    /// </summary>
    private static List<string> Keywords(string variant)
    {
        var keywords = new List<string>();
        int start = -1;
        for (int i = 0; i <= variant.Length; i++)
        {
            bool isWordChar = i < variant.Length && char.IsLetterOrDigit(variant[i]);
            if (isWordChar && start < 0)
            {
                start = i;
            }
            else if (!isWordChar && start >= 0)
            {
                string word = variant.Substring(start, i - start);
                if (!keywords.Contains(word, StringComparer.OrdinalIgnoreCase))
                {
                    keywords.Add(word);
                }

                start = -1;
            }
        }

        return keywords;
    }

    /// <summary>
    /// Deduplicates chunks using Reciprocal Rank Fusion across multiple query variants.
    /// </summary>
    /// <remarks>
    /// The rank of a chunk is its position in the results of its own variant, starting at 1. A variant ranks a
    /// content once: a repetition in its results adds nothing to the first.
    /// </remarks>
    private static List<RetrievalChunk> DeduplicateWithRrf(List<List<RetrievalChunk>> chunksPerVariant)
    {
        const int RrfK = 60;

        var grouped = chunksPerVariant
            .SelectMany(variantChunks => variantChunks
                .Select((chunk, index) => (Chunk: chunk, Rank: index + 1))
                .GroupBy(c => c.Chunk.Content)
                .Select(g => g.First()))
            .GroupBy(c => c.Chunk.Content)
            .Select(g => new
            {
                Chunk = g.First().Chunk,
                RrfScore = g.Sum(c => 1.0 / (RrfK + c.Rank))
            })
            .OrderByDescending(x => x.RrfScore)
            .ToList();

        foreach (var item in grouped)
        {
            item.Chunk.Score = item.RrfScore;
        }

        return grouped.Select(x => x.Chunk).ToList();
    }

    /// <summary>
    /// Applies the collapsed-tree search of RAPTOR: the nodes of all the levels of a tree index, found by one
    /// search, best first, with at most <paramref name="resultsPerLevel"/> summaries of each level, so that the
    /// summaries leave room for the passages.
    /// </summary>
    /// <remarks>
    /// Expects chunks to have a "Level" or "level" entry in <see cref="RetrievalChunk.Record"/>
    /// (set by TreeIndexProcessor during ingestion). Chunks without level metadata are treated as leaves.
    /// The tree traversal, which goes down through the children of the chosen nodes, is
    /// <see cref="TreeSearchRetriever.TraverseAsync"/>.
    /// </remarks>
    private static List<RetrievalChunk> ApplyCollapsedTree(
        List<RetrievalChunk> chunks, int resultsPerLevel, int top)
    {
        static int GetLevel(RetrievalChunk chunk)
        {
            if (chunk.Record.TryGetValue("Level", out var lvl) || chunk.Record.TryGetValue("level", out lvl))
            {
                return lvl switch
                {
                    int i => i,
                    long l => (int)l,
                    string s when int.TryParse(s, out var parsed) => parsed,
                    _ => 0
                };
            }

            return 0; // Default to leaf
        }

        // The chunks are in the order of the search, best first. Their scores are similarities or
        // distances, depending on the distance function of the collection, so the order is kept.
        var rank = new Dictionary<RetrievalChunk, int>();
        for (int i = 0; i < chunks.Count; i++)
        {
            rank[chunks[i]] = i;
        }

        var byLevel = chunks.GroupBy(GetLevel).ToDictionary(g => g.Key, g => g.ToList());

        var result = new List<RetrievalChunk>();

        // Leaves (level 0) — primary results
        if (byLevel.TryGetValue(0, out var leaves))
        {
            result.AddRange(leaves.Take(top));
        }

        // Branch summaries (level 1) — document-level context
        if (byLevel.TryGetValue(1, out var branches))
        {
            result.AddRange(branches.Take(resultsPerLevel));
        }

        // Root summaries (level 2) — corpus-level context
        if (byLevel.TryGetValue(2, out var roots))
        {
            result.AddRange(roots.Take(resultsPerLevel));
        }

        return result.OrderBy(c => rank[c]).Take(top).ToList();
    }
}
