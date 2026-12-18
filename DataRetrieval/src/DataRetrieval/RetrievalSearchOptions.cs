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
    /// collection offers <see cref="IKeywordHybridSearchable{TRecord}"/> through its <c>GetService</c>.
    /// </summary>
    /// <remarks>
    /// The keywords come from <see cref="KeywordSelector"/>. A collection without hybrid search is
    /// searched by vector only, as are the collections of Chroma and Milvus without a full-text indexed
    /// property, which implement the interface but don't offer it.
    /// </remarks>
    public bool UseHybridSearch { get; set; }

    /// <summary>
    /// Gets or sets the function that returns the keywords of a query variant for the hybrid search,
    /// or <see langword="null"/> to use the words of the variant: its runs of letters and digits,
    /// each one once.
    /// </summary>
    /// <remarks>
    /// Collections use the keywords in different ways: some join them in one full-text query, some
    /// match each one, and PostgreSQL matches the record only when it contains all of them. A function
    /// that keeps only the significant words, or the terms of the domain, can find more.
    /// </remarks>
    public Func<string, ICollection<string>>? KeywordSelector { get; set; }
}
