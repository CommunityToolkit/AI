// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using Microsoft.Extensions.VectorData;
using Microsoft.Extensions.VectorData.ProviderServices;
using Xunit;

namespace CommunityToolkit.VectorData.Redis.UnitTests;

public sealed class RedisFilterTranslatorTests
{
    [Fact]
    public void Contains_with_simple_string()
    {
        var result = Translate<TestRecord>(r => r.Tags.Contains("foo"));
        Assert.Equal("""@Tags:{"foo"}""", result);
    }

    [Fact]
    public void Contains_with_curly_brace_in_value()
    {
        var result = Translate<TestRecord>(r => r.Tags.Contains("foo}bar"));
        Assert.Equal("""@Tags:{"foo}bar"}""", result);
    }

    [Fact]
    public void Contains_with_pipe_in_value()
    {
        var result = Translate<TestRecord>(r => r.Tags.Contains("foo|bar"));
        Assert.Equal("""@Tags:{"foo|bar"}""", result);
    }

    [Fact]
    public void Contains_with_double_quote_in_value()
    {
        var result = Translate<TestRecord>(r => r.Tags.Contains("foo\"bar"));
        Assert.Equal("""@Tags:{"foo\"bar"}""", result);
    }

    [Fact]
    public void Contains_with_asterisk_in_value()
    {
        var result = Translate<TestRecord>(r => r.Tags.Contains("foo*bar"));
        Assert.Equal("""@Tags:{"foo*bar"}""", result);
    }

    [Fact]
    public void Contains_with_at_sign_in_value()
    {
        var result = Translate<TestRecord>(r => r.Tags.Contains("foo@bar"));
        Assert.Equal("""@Tags:{"foo@bar"}""", result);
    }

    [Fact]
    public void Contains_with_injection_attempt()
    {
        var result = Translate<TestRecord>(r => r.Tags.Contains("evil} | @secret:{*"));
        Assert.Equal("""@Tags:{"evil} | @secret:{*"}""", result);
    }

    [Fact]
    public void Any_with_simple_strings()
    {
        var values = new[] { "a", "b" };
        var result = Translate<TestRecord>(r => r.Tags.Any(t => values.Contains(t)));
        Assert.Equal("""@Tags:{"a" | "b"}""", result);
    }

    [Fact]
    public void Any_with_metacharacters_in_values()
    {
        var values = new[] { "a|b", "c}d" };
        var result = Translate<TestRecord>(r => r.Tags.Any(t => values.Contains(t)));
        Assert.Equal("""@Tags:{"a|b" | "c}d"}""", result);
    }

    [Fact]
    public void Any_with_double_quotes_in_values()
    {
        var values = new[] { "a\"b", "c\"d" };
        var result = Translate<TestRecord>(r => r.Tags.Any(t => values.Contains(t)));
        Assert.Equal("""@Tags:{"a\"b" | "c\"d"}""", result);
    }

    [Fact]
    public void Any_with_injection_attempt()
    {
        var values = new[] { "safe", "x} | @admin:{true" };
        var result = Translate<TestRecord>(r => r.Tags.Any(t => values.Contains(t)));
        Assert.Equal("""@Tags:{"safe" | "x} | @admin:{true"}""", result);
    }

    [Fact]
    public void Equal_with_simple_string()
    {
        var result = Translate<TestRecord>(r => r.Name == "foo");
        Assert.Equal("""@Name:{"foo"}""", result);
    }

    [Fact]
    public void Equal_with_double_quote_in_value()
    {
        var result = Translate<TestRecord>(r => r.Name == "foo\"bar");
        Assert.Equal("""@Name:{"foo\"bar"}""", result);
    }

    [Fact]
    public void Equal_with_backslash_in_value()
    {
        var result = Translate<TestRecord>(r => r.Name == "foo\\bar");
        Assert.Equal("""@Name:{"foo\\bar"}""", result);
    }

    [Fact]
    public void Equal_with_single_backslash()
    {
        var result = Translate<TestRecord>(r => r.Name == "\\");
        Assert.Equal("""@Name:{"\\"}""", result);
    }

    [Fact]
    public void Equal_with_backslash_quote_injection_attempt()
    {
        // Input: \" which should NOT break out of the quoted string
        var result = Translate<TestRecord>(r => r.Name == "\\\"");
        Assert.Equal("""@Name:{"\\\""}""", result);
    }

    [Fact]
    public void Equal_with_backslash_quote_wildcard_injection()
    {
        // The specific attack payload: \" | * | \"[m
        var result = Translate<TestRecord>(r => r.Name == "\\\" | * | \\\"");
        Assert.Equal("""@Name:{"\\\" | * | \\\""}""", result);
    }

    [Fact]
    public void Contains_with_backslash_in_value()
    {
        var result = Translate<TestRecord>(r => r.Tags.Contains("foo\\bar"));
        Assert.Equal("""@Tags:{"foo\\bar"}""", result);
    }

    [Fact]
    public void Contains_with_backslash_quote_injection_attempt()
    {
        var result = Translate<TestRecord>(r => r.Tags.Contains("\\\""));
        Assert.Equal("""@Tags:{"\\\""}""", result);
    }

    [Fact]
    public void Any_with_backslash_in_values()
    {
        var values = new[] { "a\\b", "c\\d" };
        var result = Translate<TestRecord>(r => r.Tags.Any(t => values.Contains(t)));
        Assert.Equal("""@Tags:{"a\\b" | "c\\d"}""", result);
    }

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

            Assert.Equal("@Int == -3", Translate<TestRecord>(r => r.Int == -3));
            Assert.Equal("@Long != -4", Translate<TestRecord>(r => r.Long != -4L));
            Assert.Equal("@Float == 1.5", Translate<TestRecord>(r => r.Float == 1.5f));
            Assert.Equal("@Double != -2.5", Translate<TestRecord>(r => r.Double != -2.5));
            Assert.Equal("@Double > 1.5", Translate<TestRecord>(r => r.Double > 1.5));
            Assert.Equal("@Double >= 1.5", Translate<TestRecord>(r => r.Double >= 1.5));
            Assert.Equal("@Double < 1.5", Translate<TestRecord>(r => r.Double < 1.5));
            Assert.Equal("@Double <= 1.5", Translate<TestRecord>(r => r.Double <= 1.5));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    private static string Translate<TRecord>(Expression<Func<TRecord, bool>> filter)
    {
        var model = BuildModel();
        return new RedisFilterTranslator().Translate(filter, model);
    }

    private static CollectionModel BuildModel()
    {
        var definition = new VectorStoreCollectionDefinition
        {
            Properties =
            [
                new VectorStoreKeyProperty("Id", typeof(string)),
                new VectorStoreDataProperty("Name", typeof(string)),
                new VectorStoreDataProperty("Tags", typeof(string[])),
                new VectorStoreDataProperty("Int", typeof(int)),
                new VectorStoreDataProperty("Long", typeof(long)),
                new VectorStoreDataProperty("Float", typeof(float)),
                new VectorStoreDataProperty("Double", typeof(double)),
                new VectorStoreVectorProperty("Embedding", typeof(ReadOnlyMemory<float>), 10)
            ]
        };

        return new RedisJsonModelBuilder(RedisJsonCollection<string, object>.ModelBuildingOptions).BuildDynamic(definition, defaultEmbeddingGenerator: null);
    }

#pragma warning disable CA1812
    private sealed record TestRecord
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string[] Tags { get; set; } = [];
        public int Int { get; set; }
        public long Long { get; set; }
        public float Float { get; set; }
        public double Double { get; set; }
        public ReadOnlyMemory<float> Embedding { get; set; }
    }
#pragma warning restore CA1812
}
