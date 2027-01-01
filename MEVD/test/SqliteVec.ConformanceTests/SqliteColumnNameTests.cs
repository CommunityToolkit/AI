// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Extensions.VectorData;
using SqliteVec.ConformanceTests.Support;
using VectorData.ConformanceTests.Support;
using Xunit;

namespace SqliteVec.ConformanceTests;

// The sqlite-vec table has the hidden columns "distance" and "k". The search must keep them apart from the data properties.
public class SqliteColumnNameTests(SqliteColumnNameTests.Fixture fixture) : IClassFixture<SqliteColumnNameTests.Fixture>
{
    [Fact]
    public async Task Search_with_data_properties_stored_as_distance()
    {
        using var collection = fixture.TestStore.DefaultVectorStore.GetCollection<int, DistanceRecord>("DistanceProperties");
        await collection.EnsureCollectionDeletedAsync();
        await collection.EnsureCollectionExistsAsync();
        await collection.UpsertAsync(
        [
            new() { Id = 1, Kilometers = 10, Miles = 6.2, Embedding = new float[] { 1, 0, 0 } },
            new() { Id = 2, Kilometers = 20, Miles = 12.4, Embedding = new float[] { 0, 1, 0 } },
        ]);

        var results = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0]), top: 2).ToListAsync();

        Assert.Equal([(1, 10, 6.2), (2, 20, 12.4)], results.Select(r => (r.Record.Id, r.Record.Kilometers, r.Record.Miles)));
        Assert.Equal([0, 1], results.Select(r => r.Score!.Value));
    }

    [Fact]
    public async Task Search_with_a_data_property_named_K()
    {
        using var collection = fixture.TestStore.DefaultVectorStore.GetCollection<int, KRecord>("KProperty");
        await collection.EnsureCollectionDeletedAsync();
        await collection.EnsureCollectionExistsAsync();
        await collection.UpsertAsync(
        [
            new() { Id = 1, K = 10, Embedding = new float[] { 1, 0, 0 } },
            new() { Id = 2, K = 20, Embedding = new float[] { 0, 1, 0 } },
        ]);

        var results = await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0]), top: 1, new() { Filter = r => r.K == 20 }).ToListAsync();

        Assert.Equal([(2, 20)], results.Select(r => (r.Record.Id, r.Record.K)));
    }

    [Fact]
    public async Task Search_in_a_collection_named_subquery()
    {
        using var collection = fixture.TestStore.DefaultVectorStore.GetCollection<int, KRecord>("subquery");
        await collection.EnsureCollectionDeletedAsync();
        await collection.EnsureCollectionExistsAsync();
        await collection.UpsertAsync(new KRecord { Id = 1, K = 10, Embedding = new float[] { 1, 0, 0 } });

        Assert.Equal(1, Assert.Single(await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0]), top: 1).ToListAsync()).Record.Id);
        Assert.Equal(1, Assert.Single(await collection.GetAsync(r => r.K == 10, top: 1, new() { IncludeVectors = true }).ToListAsync()).Id);
    }

    public sealed class DistanceRecord
    {
        [VectorStoreKey]
        public int Id { get; set; }

        [VectorStoreData(StorageName = "distance")]
        public double Kilometers { get; set; }

        [VectorStoreData(StorageName = "distance_1")]
        public double Miles { get; set; }

        [VectorStoreVector(3)]
        public ReadOnlyMemory<float> Embedding { get; set; }
    }

    public sealed class KRecord
    {
        [VectorStoreKey]
        public int Id { get; set; }

        [VectorStoreData]
        public int K { get; set; }

        [VectorStoreVector(3)]
        public ReadOnlyMemory<float> Embedding { get; set; }
    }

    public class Fixture : VectorStoreFixture
    {
        public override TestStore TestStore => SqliteTestStore.Instance;
    }
}
