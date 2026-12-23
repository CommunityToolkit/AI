// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq.Expressions;
using Microsoft.Extensions.VectorData;
using Xunit;

namespace CommunityToolkit.VectorData.AzureCosmosDB.UnitTests;

public sealed class CosmosFilterTranslatorTests
{
    [Fact]
    public void NumericConstantsAreCultureInvariant()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            // Many cultures use a decimal comma, and some use U+2212 as the negative sign.
            var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.NumberFormat.NumberDecimalSeparator = ",";
            culture.NumberFormat.NegativeSign = "\u2212";
            CultureInfo.CurrentCulture = culture;

            Assert.Equal("(x[\"Int\"] = -3)", Translate(r => (int)r["Int"]! == -3));
            Assert.Equal("(x[\"Long\"] = -4)", Translate(r => (long)r["Long"]! == -4L));
            Assert.Equal("(x[\"Float\"] = 1.5)", Translate(r => (float)r["Float"]! == 1.5f));
            Assert.Equal("(x[\"Double\"] = -2.5)", Translate(r => (double)r["Double"]! == -2.5));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    private static string Translate(Expression<Func<Dictionary<string, object?>, bool>> filter)
    {
        var model = new CosmosModelBuilder().BuildDynamic(
            new VectorStoreCollectionDefinition
            {
                Properties =
                [
                    new VectorStoreKeyProperty("Id", typeof(string)),
                    new VectorStoreDataProperty("Int", typeof(int)),
                    new VectorStoreDataProperty("Long", typeof(long)),
                    new VectorStoreDataProperty("Float", typeof(float)),
                    new VectorStoreDataProperty("Double", typeof(double)),
                    new VectorStoreVectorProperty("Embedding", typeof(ReadOnlyMemory<float>), 10)
                ]
            },
            defaultEmbeddingGenerator: null);

        return new CosmosFilterTranslator().Translate(filter, model).WhereClause;
    }
}
