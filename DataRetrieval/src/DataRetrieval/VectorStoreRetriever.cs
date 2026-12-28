// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.VectorData;
using Microsoft.Shared.Diagnostics;

namespace CommunityToolkit.DataRetrieval;

/// <summary>
/// An <see cref="IRetriever"/> implementation that retrieves results from a
/// <see cref="VectorStoreCollection{TKey, TRecord}"/> using a <see cref="RetrievalPipeline"/>.
/// </summary>
/// <typeparam name="TKey">The vector store key type.</typeparam>
/// <typeparam name="TRecord">The vector store record type.</typeparam>
/// <remarks>
/// Register via DI to enable constructor injection of <see cref="IRetriever"/>:
/// <code>
/// services.AddSingleton&lt;IRetriever&gt;(sp =&gt;
///     new VectorStoreRetriever&lt;string, MyRecord&gt;(
///         sp.GetRequiredService&lt;RetrievalPipeline&gt;(),
///         sp.GetRequiredService&lt;VectorStoreCollection&lt;string, MyRecord&gt;&gt;(),
///         record =&gt; record.Content));
/// </code>
/// </remarks>
public sealed class VectorStoreRetriever<TKey, TRecord> : IRetriever
    where TKey : notnull
    where TRecord : class
{
    private readonly RetrievalPipeline _pipeline;
    private readonly VectorStoreCollection<TKey, TRecord> _collection;
    private readonly Func<TRecord, string>? _contentSelector;
    private readonly RetrievalSearchOptions<TRecord>? _searchOptions;

    /// <summary>
    /// Initializes a new instance of the <see cref="VectorStoreRetriever{TKey, TRecord}"/> class.
    /// </summary>
    /// <param name="pipeline">The retrieval pipeline to use.</param>
    /// <param name="collection">The vector store collection to search.</param>
    /// <param name="contentSelector">Optional function to extract text content from a record.</param>
    /// <param name="searchOptions">Optional filter and kind of search for the search stage.</param>
    public VectorStoreRetriever(
        RetrievalPipeline pipeline,
        VectorStoreCollection<TKey, TRecord> collection,
        Func<TRecord, string>? contentSelector = null,
        RetrievalSearchOptions<TRecord>? searchOptions = null)
    {
        _pipeline = Throw.IfNull(pipeline);
        _collection = Throw.IfNull(collection);
        _contentSelector = contentSelector;
        _searchOptions = searchOptions;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The pipeline searches <paramref name="top"/> results for each variant of the query. After the result
    /// processors, the first <paramref name="top"/> results are returned.
    /// </remarks>
    public async Task<RetrievalResults> RetrieveAsync(
        string query,
        int top = 5,
        CancellationToken cancellationToken = default)
    {
        var results = await _pipeline.ProcessAsync(_collection, query, top, _contentSelector, _searchOptions, cancellationToken).ConfigureAwait(false);
        if (results.Chunks.Count > top)
        {
            results.Chunks = results.Chunks.Take(top).ToList();
        }

        return results;
    }
}
