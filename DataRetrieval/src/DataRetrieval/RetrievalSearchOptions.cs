// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;
using Microsoft.Extensions.VectorData;

namespace CommunityToolkit.DataRetrieval;

/// <summary>
/// Options for the search stage of a <see cref="RetrievalPipeline"/>.
/// </summary>
/// <typeparam name="TRecord">The vector store record type.</typeparam>
public sealed class RetrievalSearchOptions<TRecord>
{
    /// <summary>
    /// Gets or sets a filter on the records, which the collection applies during the search.
    /// </summary>
    /// <remarks>
    /// Two searches with different filters, for example source files first and then everything, keep
    /// one kind of record from pushing another out of the results.
    /// </remarks>
    public Expression<Func<TRecord, bool>>? Filter { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the search combines keywords and vectors when the
    /// collection implements <see cref="IKeywordHybridSearchable{TRecord}"/>.
    /// </summary>
    /// <remarks>
    /// The keywords are the words of each query variant. A collection without hybrid search is
    /// searched by vector only.
    /// </remarks>
    public bool UseHybridSearch { get; set; }
}
