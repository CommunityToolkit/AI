// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Extensions.VectorData;
using SqlServer.ConformanceTests.Support;
using VectorData.ConformanceTests.Support;
using Xunit;

namespace SqlServer.ConformanceTests;

public class SqlServerNullVectorTests(SqlServerNullVectorTests.Fixture fixture) : IClassFixture<SqlServerNullVectorTests.Fixture>
{
    [Fact]
    public async Task Search_leaves_out_a_record_without_a_vector()
    {
        using var collection = fixture.TestStore.DefaultVectorStore.GetCollection<int, Record>(fixture.TestStore.AdjustCollectionName("NullVector"));
        await collection.EnsureCollectionDeletedAsync();
        await collection.EnsureCollectionExistsAsync();

        try
        {
            await collection.UpsertAsync(
            [
                new() { Id = 1, Embedding = new float[] { 1, 0, 0 } },
                new() { Id = 2, Embedding = null },
                new() { Id = 3, Embedding = new float[] { 0, 1, 0 } },
            ]);

            Assert.Equal([1, 3], await SearchAsync(new()));
            Assert.Equal([3], await SearchAsync(new() { Skip = 1 }));
            Assert.Equal([1, 3], await SearchAsync(new() { ScoreThreshold = 2 }));
            Assert.Equal([3], await SearchAsync(new() { Filter = r => r.Id == 2 || r.Id == 3 }));

            var withVector = await collection.GetAsync(1, new() { IncludeVectors = true });
            var withoutVector = await collection.GetAsync(2, new() { IncludeVectors = true });
            Assert.Equal([1, 0, 0], withVector!.Embedding!.Value.ToArray());
            Assert.Null(withoutVector!.Embedding);
        }
        finally
        {
            await collection.EnsureCollectionDeletedAsync();
        }

        async Task<List<int>> SearchAsync(VectorSearchOptions<Record> options)
            => await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0]), top: 3, options).Select(r => r.Record.Id).ToListAsync();
    }

    public sealed class Record
    {
        [VectorStoreKey]
        public int Id { get; set; }

        [VectorStoreVector(3, DistanceFunction = DistanceFunction.CosineDistance)]
        public ReadOnlyMemory<float>? Embedding { get; set; }
    }

    public class Fixture : VectorStoreFixture
    {
        public override TestStore TestStore => SqlServerTestStore.Instance;
    }
}
