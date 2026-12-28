// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Extensions.VectorData;
using SqlServer.ConformanceTests.Support;
using VectorData.ConformanceTests.Support;
using Xunit;

namespace SqlServer.ConformanceTests;

// A search adds a score column to the columns of the record, and a property can be stored under the same name.
// The database decides which names are the same: with its default collation, all the names below are.
public class SqlServerScorePropertyTests(SqlServerScorePropertyTests.Fixture fixture) : IClassFixture<SqlServerScorePropertyTests.Fixture>
{
    [Theory]
    [InlineData("score")]
    [InlineData("Score")]
    [InlineData("score ")]
    [InlineData("\uFF53\uFF43\uFF4F\uFF52\uFF45")] // full-width letters
    public async Task Search_with_a_property_stored_as(string storageName)
    {
        VectorStoreCollectionDefinition definition = new()
        {
            Properties =
            [
                new VectorStoreKeyProperty("Id", typeof(int)),
                new VectorStoreDataProperty("Rating", typeof(double)) { StorageName = storageName },
                new VectorStoreVectorProperty("Embedding", typeof(ReadOnlyMemory<float>), dimensions: 3)
                {
                    DistanceFunction = DistanceFunction.CosineDistance
                }
            ]
        };

        using var collection = fixture.TestStore.DefaultVectorStore.GetDynamicCollection(
            fixture.TestStore.AdjustCollectionName("ScoreProperty"), definition);
        await collection.EnsureCollectionDeletedAsync();
        await collection.EnsureCollectionExistsAsync();

        try
        {
            await collection.UpsertAsync(
            [
                new() { ["Id"] = 1, ["Rating"] = 10d, ["Embedding"] = new ReadOnlyMemory<float>([1, 0, 0]) },
                new() { ["Id"] = 2, ["Rating"] = 20d, ["Embedding"] = new ReadOnlyMemory<float>([0, 1, 0]) },
            ]);

            Assert.Equal([(1, 10d, 0d), (2, 20d, 1d)], await SearchAsync(new()));
            Assert.Equal([(1, 10d, 0d)], await SearchAsync(new() { ScoreThreshold = 0.5 }));
            Assert.Equal([(2, 20d, 1d)], await SearchAsync(new() { Skip = 1, IncludeVectors = true }));
        }
        finally
        {
            await collection.EnsureCollectionDeletedAsync();
        }

        async Task<List<(int Id, double Rating, double Score)>> SearchAsync(VectorSearchOptions<Dictionary<string, object?>> options)
            => await collection.SearchAsync(new ReadOnlyMemory<float>([1, 0, 0]), top: 2, options)
                .Select(r => ((int)r.Record["Id"]!, (double)r.Record["Rating"]!, Math.Round(r.Score!.Value, 5)))
                .ToListAsync();
    }

    public class Fixture : VectorStoreFixture
    {
        public override TestStore TestStore => SqlServerTestStore.Instance;
    }
}
