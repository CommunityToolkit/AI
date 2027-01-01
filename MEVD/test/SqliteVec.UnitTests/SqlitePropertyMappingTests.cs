// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using Microsoft.Extensions.VectorData;
using Microsoft.Extensions.VectorData.ProviderServices;
using CommunityToolkit.VectorData.SqliteVec;
using Xunit;

namespace SqliteVec.UnitTests;

/// <summary>
/// Unit tests for <see cref="SqlitePropertyMapping"/> class.
/// </summary>
public sealed class SqlitePropertyMappingTests
{
    [Fact]
    public void MapVectorForStorageModelReturnsByteArray()
    {
        // Arrange
        var vector = new ReadOnlyMemory<float>([1.1f, 2.2f, 3.3f, 4.4f]);

        // Act
        var storageModelVector = SqlitePropertyMapping.MapVectorForStorageModel(vector, VectorProperty(null));

        // Assert
        Assert.IsType<byte[]>(storageModelVector);
        Assert.True(storageModelVector.Length > 0);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(DistanceFunction.CosineDistance, 0)]
    [InlineData(DistanceFunction.CosineSimilarity, 0)]
    [InlineData(DistanceFunction.CosineDistance, 1e-30f)]
    [InlineData(DistanceFunction.CosineDistance, float.NaN)]
    [InlineData(DistanceFunction.CosineDistance, float.PositiveInfinity)]
    public void MapVectorForStorageModelThrowsForVectorWithoutCosineDistance(string? distanceFunction, float value)
        => Assert.Throws<ArgumentException>(
            () => SqlitePropertyMapping.MapVectorForStorageModel(new float[] { value, 0 }, VectorProperty(distanceFunction)));

    [Theory]
    [InlineData(DistanceFunction.ManhattanDistance)]
    [InlineData(DistanceFunction.EuclideanDistance)]
    public void MapVectorForStorageModelAcceptsZerosForOtherDistances(string distanceFunction)
        => Assert.Equal(new byte[8], SqlitePropertyMapping.MapVectorForStorageModel(new float[] { 0, 0 }, VectorProperty(distanceFunction)));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GetColumnsReturnsCollectionOfColumns(bool data)
    {
        // Arrange
        var properties = new List<PropertyModel>()
        {
            new KeyPropertyModel("Key", typeof(string)) { StorageName = "Key" },
            new DataPropertyModel("Data", typeof(int)) { StorageName = "my_data", IsIndexed = true },
            new DataPropertyModel("NullableData", typeof(int?)) { StorageName = "nullable_data" },
            new DataPropertyModel("StringData", typeof(string)) { StorageName = "string_data" },
            new VectorPropertyModel("Vector", typeof(ReadOnlyMemory<float>))
            {
                Dimensions = 4,
                DistanceFunction = DistanceFunction.ManhattanDistance,
                StorageName = "Vector"
            }
        };

        // Act
        var columns = SqlitePropertyMapping.GetColumns(properties, data: data);

        // Assert
        Assert.Equal("Key", columns[0].Name);
        Assert.Equal("TEXT", columns[0].Type);
        Assert.True(columns[0].IsPrimary);
        Assert.Null(columns[0].Configuration);
        Assert.False(columns[0].HasIndex);
        // string key is a reference type, so nullable
        Assert.True(columns[0].IsNullable);

        if (data)
        {
            Assert.Equal("my_data", columns[1].Name);
            Assert.Equal("INTEGER", columns[1].Type);
            Assert.False(columns[1].IsPrimary);
            Assert.Null(columns[1].Configuration);
            Assert.True(columns[1].HasIndex);
            // int is a non-nullable value type
            Assert.False(columns[1].IsNullable);

            Assert.Equal("nullable_data", columns[2].Name);
            Assert.Equal("INTEGER", columns[2].Type);
            Assert.False(columns[2].IsPrimary);
            // int? is a nullable value type
            Assert.True(columns[2].IsNullable);

            Assert.Equal("string_data", columns[3].Name);
            Assert.Equal("TEXT", columns[3].Type);
            // string is a reference type, so nullable
            Assert.True(columns[3].IsNullable);
        }
        else
        {
            Assert.Equal("Vector", columns[1].Name);
            Assert.Equal("FLOAT[4]", columns[1].Type);
            Assert.False(columns[1].IsPrimary);
            Assert.NotNull(columns[1].Configuration);
            Assert.False(columns[1].HasIndex);
            Assert.Equal("l1", columns[1].Configuration!["distance_metric"]);
            // ReadOnlyMemory<float> is a non-nullable value type
            Assert.False(columns[1].IsNullable);
        }
    }

    [Theory]
    [InlineData(null, "cosine")]
    [InlineData(DistanceFunction.CosineDistance, "cosine")]
    [InlineData(DistanceFunction.CosineSimilarity, "cosine")]
    [InlineData(DistanceFunction.ManhattanDistance, "l1")]
    [InlineData(DistanceFunction.EuclideanDistance, "l2")]
    public void GetColumnsMapsDistanceFunction(string? distanceFunction, string expectedMetric)
    {
        // Act
        var columns = SqlitePropertyMapping.GetColumns([VectorProperty(distanceFunction)], data: false);

        // Assert
        Assert.Equal(expectedMetric, Assert.Single(columns).Configuration!["distance_metric"]);
    }

    [Theory]
    [InlineData(DistanceFunction.DotProductSimilarity)]
    [InlineData(DistanceFunction.NegativeDotProductSimilarity)]
    [InlineData(DistanceFunction.EuclideanSquaredDistance)]
    [InlineData(DistanceFunction.HammingDistance)]
    public void GetColumnsThrowsForUnsupportedDistanceFunction(string distanceFunction)
        => Assert.Throws<NotSupportedException>(() => SqlitePropertyMapping.GetColumns([VectorProperty(distanceFunction)], data: false));

    private static VectorPropertyModel VectorProperty(string? distanceFunction)
        => new("Vector", typeof(ReadOnlyMemory<float>))
        {
            Dimensions = 4,
            DistanceFunction = distanceFunction,
            StorageName = "Vector"
        };
}
