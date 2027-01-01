// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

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
    public async Task Cosine_has_no_score_for_a_vector_of_zeros(string distanceFunction)
    {
        using var collection = await this.CreateCollectionAsync(distanceFunction, [new([0, 0, 0, 0])]);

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
