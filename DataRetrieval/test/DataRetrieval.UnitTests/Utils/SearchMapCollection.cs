// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.VectorData;

namespace CommunityToolkit.DataRetrieval.UnitTests.Utils;

/// <summary>
/// A <see cref="VectorStoreCollection{TKey, TRecord}"/> fake whose vector search returns, for each
/// search text, the results configured for it, in their order. It applies the filter of the search
/// options and records every search it receives.
/// </summary>
public class SearchMapCollection : VectorStoreCollection<string, Doc>
{
    private readonly Dictionary<string, List<VectorSearchResult<Doc>>> _results = [];

    public override string Name => "search-map";

    public List<(string Value, int Top, VectorSearchOptions<Doc>? Options)> Searches { get; } = [];

    /// <summary>Configures the results of a search text, best first, with decreasing scores.</summary>
    public SearchMapCollection Map(string searchValue, params Doc[] docs)
    {
        _results[searchValue] = docs.Select((d, i) => new VectorSearchResult<Doc>(d, 1.0 - (i * 0.1))).ToList();
        return this;
    }

    /// <summary>Configures the results of a search text, best first, with distances: increasing scores.</summary>
    public SearchMapCollection MapDistances(string searchValue, params Doc[] docs)
    {
        _results[searchValue] = docs.Select((d, i) => new VectorSearchResult<Doc>(d, 0.1 + (i * 0.1))).ToList();
        return this;
    }

    public override async IAsyncEnumerable<VectorSearchResult<Doc>> SearchAsync<TInput>(
        TInput searchValue,
        int top,
        VectorSearchOptions<Doc>? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        string value = searchValue?.ToString() ?? string.Empty;
        Searches.Add((value, top, options));
        await Task.Yield();

        IEnumerable<VectorSearchResult<Doc>> results = _results.TryGetValue(value, out var list) ? list : [];
        if (options?.Filter is { } filter)
        {
            var predicate = filter.Compile();
            results = results.Where(r => predicate(r.Record));
        }

        foreach (var result in results.Skip(options?.Skip ?? 0).Take(top))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return result;
        }
    }

    public override Task<bool> CollectionExistsAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(true);

    public override Task EnsureCollectionExistsAsync(CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public override Task EnsureCollectionDeletedAsync(CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public override Task<Doc?> GetAsync(string key, RecordRetrievalOptions? options = null, CancellationToken cancellationToken = default)
        => Task.FromResult<Doc?>(null);

    public override IAsyncEnumerable<Doc> GetAsync(
        Expression<Func<Doc, bool>> filter,
        int top,
        FilteredRecordRetrievalOptions<Doc>? options = null,
        CancellationToken cancellationToken = default)
        => AsyncEnumerable.Empty<Doc>();

    public override Task DeleteAsync(string key, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

#if NET
    public override Task<string> UpsertAsync(Doc record, CancellationToken cancellationToken = default)
        => Task.FromResult(record.Id);

    public override Task<IReadOnlyList<string>> UpsertAsync(IEnumerable<Doc> records, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>(records.Select(r => r.Id).ToList());
#else
    public override Task UpsertAsync(Doc record, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public override Task UpsertAsync(IEnumerable<Doc> records, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
#endif

    public override object? GetService(Type serviceType, object? serviceKey = null) => null;
}
