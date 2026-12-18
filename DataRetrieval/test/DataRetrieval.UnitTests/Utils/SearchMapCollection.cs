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
public class SearchMapCollection<TRecord> : VectorStoreCollection<string, TRecord>
    where TRecord : class
{
    private readonly Dictionary<string, List<VectorSearchResult<TRecord>>> _results = [];

    public override string Name => "search-map";

    public List<(string Value, int Top, VectorSearchOptions<TRecord>? Options)> Searches { get; } = [];

    /// <summary>Configures the results of a search text, best first, with decreasing scores.</summary>
    public SearchMapCollection<TRecord> Map(string searchValue, params TRecord[] records)
    {
        _results[searchValue] = records.Select((r, i) => new VectorSearchResult<TRecord>(r, 1.0 - (i * 0.1))).ToList();
        return this;
    }

    /// <summary>Configures the results of a search text, best first, with distances: increasing scores.</summary>
    public SearchMapCollection<TRecord> MapDistances(string searchValue, params TRecord[] records)
    {
        _results[searchValue] = records.Select((r, i) => new VectorSearchResult<TRecord>(r, 0.1 + (i * 0.1))).ToList();
        return this;
    }

    public override async IAsyncEnumerable<VectorSearchResult<TRecord>> SearchAsync<TInput>(
        TInput searchValue,
        int top,
        VectorSearchOptions<TRecord>? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        string value = searchValue?.ToString() ?? string.Empty;
        Searches.Add((value, top, options));
        await Task.Yield();

        IEnumerable<VectorSearchResult<TRecord>> results = _results.TryGetValue(value, out var list) ? list : [];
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

    public override Task<TRecord?> GetAsync(string key, RecordRetrievalOptions? options = null, CancellationToken cancellationToken = default)
        => Task.FromResult<TRecord?>(null);

    public override IAsyncEnumerable<TRecord> GetAsync(
        Expression<Func<TRecord, bool>> filter,
        int top,
        FilteredRecordRetrievalOptions<TRecord>? options = null,
        CancellationToken cancellationToken = default)
        => AsyncEnumerable.Empty<TRecord>();

    public override Task DeleteAsync(string key, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

#if NET
    public override Task<string> UpsertAsync(TRecord record, CancellationToken cancellationToken = default)
        => Task.FromResult(string.Empty);

    public override Task<IReadOnlyList<string>> UpsertAsync(IEnumerable<TRecord> records, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>(records.Select(_ => string.Empty).ToList());
#else
    public override Task UpsertAsync(TRecord record, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public override Task UpsertAsync(IEnumerable<TRecord> records, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
#endif

    public override object? GetService(Type serviceType, object? serviceKey = null) => null;
}

/// <summary>The <see cref="SearchMapCollection{TRecord}"/> of the <see cref="Doc"/> records of most tests.</summary>
public class SearchMapCollection : SearchMapCollection<Doc>
{
    public new SearchMapCollection Map(string searchValue, params Doc[] docs)
    {
        base.Map(searchValue, docs);
        return this;
    }

    public new SearchMapCollection MapDistances(string searchValue, params Doc[] docs)
    {
        base.MapDistances(searchValue, docs);
        return this;
    }

#if NET
    public override Task<string> UpsertAsync(Doc record, CancellationToken cancellationToken = default)
        => Task.FromResult(record.Id);

    public override Task<IReadOnlyList<string>> UpsertAsync(IEnumerable<Doc> records, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>(records.Select(r => r.Id).ToList());
#endif
}
