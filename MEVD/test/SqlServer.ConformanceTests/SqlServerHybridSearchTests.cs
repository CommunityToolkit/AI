// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.VectorData;
using SqlServer.ConformanceTests.Support;
using VectorData.ConformanceTests;
using VectorData.ConformanceTests.Support;
using Xunit;

namespace SqlServer.ConformanceTests;

// The HybridSearch tests require running against Azure SQL.
// The fixtures do not create their collections elsewhere, and each test is skipped.
public class SqlServerHybridSearchTests(
    SqlServerHybridSearchTests.VectorAndStringFixture vectorAndStringFixture,
    SqlServerHybridSearchTests.MultiTextFixture multiTextFixture)
    : HybridSearchTests<int>(vectorAndStringFixture, multiTextFixture),
        IClassFixture<SqlServerHybridSearchTests.VectorAndStringFixture>,
        IClassFixture<SqlServerHybridSearchTests.MultiTextFixture>,
        IAsyncLifetime
{
    async ValueTask IAsyncLifetime.InitializeAsync()
        => await AzureSqlHelper.SkipUnlessAzureSqlAsync();

    ValueTask IAsyncDisposable.DisposeAsync() => default;

    // The inherited tests have no vector index. It needs at least 100 rows, so it is created after inserting them.
    [Theory]
    [InlineData(IndexKind.DiskAnn, "Id")]
    [InlineData(IndexKind.DiskAnn, "distance")]
    [InlineData(IndexKind.Flat, "cosine_distance")]
    [InlineData(IndexKind.Flat, "ft_rank")]
    [InlineData(IndexKind.Flat, "rank")]
    public async Task Search_with_index_and_key_stored_as(string indexKind, string keyStorageName)
    {
        var testStore = SqlServerTestStore.Instance;
        var collectionName = testStore.AdjustCollectionName("HybridIndexAndKey");

        using var flatCollection = testStore.DefaultVectorStore.GetDynamicCollection(collectionName, CreateDefinition(IndexKind.Flat));
        await flatCollection.EnsureCollectionDeletedAsync();
        await flatCollection.EnsureCollectionExistsAsync();

        try
        {
            // The distance from [100, 0, 0] grows with the id. Only record 3 has the keyword.
            await flatCollection.UpsertAsync(Enumerable.Range(1, 100).Select(id => new Dictionary<string, object?>
            {
                ["Id"] = id,
                ["Text"] = id == 3 ? "apple" : "pear",
                ["Embedding"] = new ReadOnlyMemory<float>([100, id, 0])
            }));

            if (indexKind == IndexKind.DiskAnn)
            {
                using var connection = new SqlConnection(testStore.ConnectionString);
                await connection.OpenAsync();

                using var createIndex = new SqlCommand(
                    $"CREATE VECTOR INDEX [index_{collectionName}] ON [{collectionName}]([Embedding]) WITH (METRIC = 'COSINE', TYPE = 'DISKANN');",
                    connection);
                await createIndex.ExecuteNonQueryAsync();
            }

            await testStore.WaitForDataAsync(flatCollection, recordCount: 100, vectorSize: 3);

            using var collection = testStore.DefaultVectorStore.GetDynamicCollection(collectionName, CreateDefinition(indexKind));

            Assert.Equal([3, 1, 2], await SearchAsync(collection, new()));
            Assert.Equal([1, 2, 4], await SearchAsync(collection, new() { Skip = 1 }));
            Assert.Equal([3, 2, 4], await SearchAsync(collection, new() { Filter = r => (int)r["Id"]! != 1 }));
        }
        finally
        {
            await flatCollection.EnsureCollectionDeletedAsync();
        }

        VectorStoreCollectionDefinition CreateDefinition(string indexKind) => new()
        {
            Properties =
            [
                new VectorStoreKeyProperty("Id", typeof(int)) { StorageName = keyStorageName },
                new VectorStoreDataProperty("Text", typeof(string)) { IsFullTextIndexed = true },
                new VectorStoreVectorProperty("Embedding", typeof(ReadOnlyMemory<float>), dimensions: 3)
                {
                    IndexKind = indexKind,
                    DistanceFunction = DistanceFunction.CosineDistance
                }
            ]
        };

        static async Task<List<int>> SearchAsync(
            VectorStoreCollection<object, Dictionary<string, object?>> collection,
            HybridSearchOptions<Dictionary<string, object?>> options)
            => await ((IKeywordHybridSearchable<Dictionary<string, object?>>)collection)
                .HybridSearchAsync(new ReadOnlyMemory<float>([100, 0, 0]), ["apple"], top: 3, options)
                .Select(r => (int)r.Record["Id"]!)
                .ToListAsync();
    }

    public new class VectorAndStringFixture : HybridSearchTests<int>.VectorAndStringFixture
    {
        private bool _initialized;

        public override TestStore TestStore => SqlServerTestStore.Instance;

        public override async ValueTask InitializeAsync()
        {
            if (await AzureSqlHelper.GetIsAzureSqlAsync())
            {
                await base.InitializeAsync();
                this._initialized = true;
            }
        }

        public override ValueTask DisposeAsync()
            => this._initialized ? base.DisposeAsync() : default;
    }

    public new class MultiTextFixture : HybridSearchTests<int>.MultiTextFixture
    {
        private bool _initialized;

        public override TestStore TestStore => SqlServerTestStore.Instance;

        public override async ValueTask InitializeAsync()
        {
            if (await AzureSqlHelper.GetIsAzureSqlAsync())
            {
                await base.InitializeAsync();
                this._initialized = true;
            }
        }

        public override ValueTask DisposeAsync()
            => this._initialized ? base.DisposeAsync() : default;
    }
}
