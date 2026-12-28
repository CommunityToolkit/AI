// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.CompilerServices;
using Microsoft.Extensions.VectorData;

namespace CommunityToolkit.DataRetrieval.UnitTests.Utils;

/// <summary>
/// A <see cref="SearchMapCollection"/> with hybrid search: it returns the results configured with
/// <see cref="MapHybrid"/>, applies the filter, and records the keywords it receives. Like the collections
/// of Chroma and Milvus without a full-text indexed property, it can implement the interface and not offer it.
/// </summary>
public sealed class HybridSearchMapCollection : SearchMapCollection, IKeywordHybridSearchable<Doc>
{
    private readonly Dictionary<string, List<VectorSearchResult<Doc>>> _hybridResults = [];

    /// <summary>Gets or sets a value indicating whether <see cref="GetService"/> offers the hybrid search.</summary>
    public bool OffersHybridSearch { get; set; } = true;

    public override object? GetService(Type serviceType, object? serviceKey = null)
        => serviceType == typeof(IKeywordHybridSearchable<Doc>) && serviceKey is null && OffersHybridSearch ? this : null;

    public List<(string Value, ICollection<string> Keywords, int Top)> HybridSearches { get; } = [];

    public new HybridSearchMapCollection Map(string searchValue, params Doc[] docs)
    {
        base.Map(searchValue, docs);
        return this;
    }

    public HybridSearchMapCollection MapHybrid(string searchValue, params Doc[] docs)
    {
        _hybridResults[searchValue] = docs.Select((d, i) => new VectorSearchResult<Doc>(d, 1.0 - (i * 0.1))).ToList();
        return this;
    }

    public async IAsyncEnumerable<VectorSearchResult<Doc>> HybridSearchAsync<TInput>(
        TInput searchValue,
        ICollection<string> keywords,
        int top,
        HybridSearchOptions<Doc>? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
        where TInput : notnull
    {
        string value = searchValue.ToString() ?? string.Empty;
        HybridSearches.Add((value, keywords, top));
        await Task.Yield();

        IEnumerable<VectorSearchResult<Doc>> results = _hybridResults.TryGetValue(value, out var list) ? list : [];
        if (options?.Filter is { } filter)
        {
            var predicate = filter.Compile();
            results = results.Where(r => predicate(r.Record));
        }

        foreach (var result in results.Take(top))
        {
            yield return result;
        }
    }
}
