// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Data.Common;
using System.Diagnostics;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using Microsoft.Extensions.VectorData;
using Microsoft.Extensions.VectorData.ProviderServices;

namespace CommunityToolkit.VectorData.SqliteVec;

/// <summary>
/// Contains helper methods with property mapping for SQLite.
/// </summary>
internal static class SqlitePropertyMapping
{
    /// <exception cref="ArgumentException">The distance function is cosine, and the vector has no cosine distance.</exception>
    public static byte[] MapVectorForStorageModel(ReadOnlyMemory<float> memory, VectorPropertyModel vectorProperty)
    {
        ReadOnlySpan<float> floatSpan = memory.Span;

        if (vectorProperty.DistanceFunction is null or DistanceFunction.CosineDistance or DistanceFunction.CosineSimilarity)
        {
            // sqlite-vec stores a vector that is all zeros or has a NaN, and then the search can miss closer records:
            // https://github.com/asg017/sqlite-vec/issues/391
            var magnitude = TensorPrimitives.Norm(floatSpan);
            if (magnitude is not (> 0 and < float.PositiveInfinity))
            {
                throw new ArgumentException($"The vector for property '{vectorProperty.ModelName}' has a magnitude of {magnitude}, so it has no cosine distance.");
            }
        }

        byte[] byteArray = new byte[floatSpan.Length * sizeof(float)];
        MemoryMarshal.AsBytes(floatSpan).CopyTo(byteArray);

        return byteArray;
    }

    public static List<SqliteColumn> GetColumns(IReadOnlyList<PropertyModel> properties, bool data)
    {
        const string DistanceMetricConfigurationName = "distance_metric";

        var columns = new List<SqliteColumn>();

        foreach (var property in properties)
        {
            var isPrimary = false;

            string propertyType;
            Dictionary<string, object>? configuration = null;

            if (property is VectorPropertyModel vectorProperty)
            {
                if (data)
                {
                    continue;
                }

                propertyType = GetStorageVectorPropertyType(vectorProperty);
                configuration = new()
                {
                    [DistanceMetricConfigurationName] = GetDistanceMetric(vectorProperty)
                };
            }
            else if (property is DataPropertyModel dataProperty)
            {
                if (!data)
                {
                    continue;
                }

                propertyType = GetStorageDataPropertyType(property);
            }
            else
            {
                // The Key column in included in both Vector and Data tables.
                Debug.Assert(property is KeyPropertyModel, "property is not a KeyPropertyModel");

                propertyType = GetStorageDataPropertyType(property);
                isPrimary = true;
            }

            var column = new SqliteColumn(property.StorageName, propertyType, isPrimary)
            {
                IsNullable = property.IsNullable,
                Configuration = configuration,
                HasIndex = property is DataPropertyModel { IsIndexed: true }
            };

            columns.Add(column);
        }

        return columns;
    }

    public static TPropertyType? GetPropertyValue<TPropertyType>(DbDataReader reader, string propertyName)
    {
        int propertyIndex = reader.GetOrdinal(propertyName);

        // TODO: Check this
        return reader.IsDBNull(propertyIndex)
            ? default
            : reader.GetFieldValue<TPropertyType>(propertyIndex);
    }

    #region private

    private static string GetStorageDataPropertyType(PropertyModel property)
        => property.Type switch
        {
            // Integer types
            Type t when t == typeof(int) || t == typeof(int?) => "INTEGER",
            Type t when t == typeof(long) || t == typeof(long?) => "INTEGER",
            Type t when t == typeof(short) || t == typeof(short?) => "INTEGER",

            // Floating-point types
            Type t when t == typeof(float) || t == typeof(float?) => "REAL",
            Type t when t == typeof(double) || t == typeof(double?) => "REAL",

            // String type
            Type t when t == typeof(string) => "TEXT",

            // Boolean type - represent it as INTEGER (0/1 (this is standard SQLite)
            Type t when t == typeof(bool) || t == typeof(bool?) => "INTEGER",

            // Guid type - represent as TEXT
            Type t when t == typeof(Guid) || t == typeof(Guid?) => "TEXT",

            // Date/time types - represent as TEXT (ISO 8601)
            Type t when t == typeof(DateTime) || t == typeof(DateTime?) => "TEXT",
            Type t when t == typeof(DateTimeOffset) || t == typeof(DateTimeOffset?) => "TEXT",
            Type t when t == typeof(DateOnly) || t == typeof(DateOnly?) => "TEXT",
            Type t when t == typeof(TimeOnly) || t == typeof(TimeOnly?) => "TEXT",

            // Byte array (BLOB)
            Type t when t == typeof(byte[]) => "BLOB",

            // Default fallback for unknown types
            _ => throw new NotSupportedException($"Property '{property.ModelName}' has type '{property.Type.Name}', which is not supported by SQLite connector.")
        };

    private static string GetDistanceMetric(VectorPropertyModel vectorProperty)
        => vectorProperty.DistanceFunction switch
        {
            // sqlite-vec has no cosine similarity metric: the search computes it from the cosine distance.
            DistanceFunction.CosineDistance or DistanceFunction.CosineSimilarity or null => "cosine",
            DistanceFunction.ManhattanDistance => "l1",
            DistanceFunction.EuclideanDistance => "l2",
            _ => throw new NotSupportedException($"Distance function '{vectorProperty.DistanceFunction}' for {nameof(VectorStoreVectorProperty)} '{vectorProperty.ModelName}' is not supported by the SQLite connector.")
        };

    private static string GetStorageVectorPropertyType(VectorPropertyModel vectorProperty)
        => $"FLOAT[{vectorProperty.Dimensions}]";

    #endregion
}
