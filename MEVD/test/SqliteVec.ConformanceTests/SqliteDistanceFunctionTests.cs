// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.VectorData;
using SqliteVec.ConformanceTests.Support;
using VectorData.ConformanceTests;
using VectorData.ConformanceTests.Support;
using Xunit;

namespace SqliteVec.ConformanceTests;

public class SqliteDistanceFunctionTests(SqliteDistanceFunctionTests.Fixture fixture)
    : DistanceFunctionTests<int>(fixture), IClassFixture<SqliteDistanceFunctionTests.Fixture>
{
    public override Task DotProductSimilarity() => Assert.ThrowsAsync<NotSupportedException>(base.DotProductSimilarity);
    public override Task EuclideanSquaredDistance() => Assert.ThrowsAsync<NotSupportedException>(base.EuclideanSquaredDistance);
    public override Task HammingDistance() => Assert.ThrowsAsync<NotSupportedException>(base.HammingDistance);
    public override Task NegativeDotProductSimilarity() => Assert.ThrowsAsync<NotSupportedException>(base.NegativeDotProductSimilarity);

    private static readonly ReadOnlyMemory<float> s_searchVector = new([1, 0, 0, 0]);

    // The cosine similarities of the records with the search vector are 1, 0.8, 0 and -1.
    private static readonly ReadOnlyMemory<float>[] s_vectors = [new([1, 0, 0, 0]), new([4, 3, 0, 0]), new([0, 1, 0, 0]), new([-1, 0, 0, 0])];

    [Theory]
    [InlineData(DistanceFunction.CosineSimilarity, 0.9, 1)]
    [InlineData(DistanceFunction.CosineSimilarity, 0.5, 2)]
    [InlineData(DistanceFunction.CosineSimilarity, -0.5, 3)]
    [InlineData(DistanceFunction.CosineSimilarity, -1, 4)]
    [InlineData(DistanceFunction.CosineDistance, 0.1, 1)]
    [InlineData(DistanceFunction.CosineDistance, 0.5, 2)]
    [InlineData(DistanceFunction.CosineDistance, 1.5, 3)]
    [InlineData(DistanceFunction.CosineDistance, 2, 4)]
    public async Task Cosine_score_threshold_keeps_the_closest_records(string distanceFunction, double scoreThreshold, int expectedCount)
    {
        using var collection = await this.CreateCollectionAsync(distanceFunction, s_vectors);

        var results = await collection.SearchAsync(s_searchVector, top: 4, new() { ScoreThreshold = scoreThreshold }).ToListAsync();

        Assert.Equal(Enumerable.Range(0, expectedCount), results.Select(r => r.Record.Int));
    }

    [Fact]
    public async Task CosineSimilarity_scores_after_Skip()
    {
        using var collection = await this.CreateCollectionAsync(DistanceFunction.CosineSimilarity, s_vectors);

        var results = await collection.SearchAsync(s_searchVector, top: 2, new() { Skip = 1 }).ToListAsync();

        Assert.Equal([1, 2], results.Select(r => r.Record.Int));
        Assert.Equal([0.8, 0], results.Select(r => Math.Round(r.Score!.Value, 2)));
    }

    [Theory]
    [InlineData(DistanceFunction.CosineSimilarity)]
    [InlineData(DistanceFunction.CosineDistance)]
    public async Task Cosine_rejects_a_vector_of_zeros(string distanceFunction)
    {
        using var collection = await this.CreateCollectionAsync(distanceFunction, s_vectors);
        var valid = new SearchRecord { Key = fixture.GenerateNextKey<int>(), Int = 4, Vector = s_searchVector };
        var zeros = new SearchRecord { Key = fixture.GenerateNextKey<int>(), Int = 5, Vector = new([0, 0, 0, 0]) };

        await Assert.ThrowsAsync<ArgumentException>(() => collection.UpsertAsync([valid, zeros]));
        await Assert.ThrowsAsync<ArgumentException>(async () => await collection.SearchAsync(zeros.Vector, top: 1).ToListAsync());

        // No record of the rejected batch is stored.
        Assert.Empty(await collection.GetAsync([valid.Key, zeros.Key]).ToListAsync());
        Assert.Equal([0, 1, 2, 3], (await collection.SearchAsync(s_searchVector, top: 6).ToListAsync()).Select(r => r.Record.Int));
    }

    // Earlier versions of the provider stored the vectors of zeros.
    [Theory]
    [InlineData(DistanceFunction.CosineSimilarity)]
    [InlineData(DistanceFunction.CosineDistance)]
    public async Task Cosine_has_no_score_for_a_stored_vector_of_zeros(string distanceFunction)
    {
        using var collection = await this.CreateCollectionAsync(distanceFunction, [s_searchVector]);
        using (var connection = new SqliteConnection(SqliteTestStore.Instance.ConnectionString))
        {
            await connection.OpenAsync();
            connection.LoadVector();
            using var command = connection.CreateCommand();
            command.CommandText = $"UPDATE \"vec_{fixture.CollectionName}\" SET \"Vector\" = zeroblob(16)";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        Assert.Null(Assert.Single(await collection.SearchAsync(s_searchVector, top: 1).ToListAsync()).Score);
        Assert.Empty(await collection.SearchAsync(s_searchVector, top: 1, new() { ScoreThreshold = 0 }).ToListAsync());
    }

    private async Task<VectorStoreCollection<int, SearchRecord>> CreateCollectionAsync(string distanceFunction, ReadOnlyMemory<float>[] vectors)
    {
        var collection = fixture.CreateCollection(distanceFunction);
        await collection.EnsureCollectionDeletedAsync();
        await collection.EnsureCollectionExistsAsync();
        await collection.UpsertAsync(vectors.Select((vector, i) => new SearchRecord { Key = fixture.GenerateNextKey<int>(), Int = i, Vector = vector }));
        return collection;
    }

    public new class Fixture() : DistanceFunctionTests<int>.Fixture
    {
        public override TestStore TestStore => SqliteTestStore.Instance;
    }
}
