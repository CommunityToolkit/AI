// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SqliteVec.ConformanceTests.Support;
using VectorData.ConformanceTests.ModelTests;
using VectorData.ConformanceTests.Support;
using Xunit;

namespace SqliteVec.ConformanceTests.ModelTests;

public class SqliteBasicModelTests(SqliteBasicModelTests.Fixture fixture)
    : BasicModelTests<string>(fixture), IClassFixture<SqliteBasicModelTests.Fixture>
{
    // The base test does not include the vectors.
    [Fact]
    public async Task GetAsync_with_filter_and_OrderBy_and_Skip_and_IncludeVectors()
    {
        var result = await this.Collection.GetAsync(
            r => r.Number > 0,
            top: 1,
            new() { OrderBy = o => o.Ascending(r => r.Number), Skip = 1, IncludeVectors = true })
            .SingleAsync();

        fixture.TestData[1].AssertEqual(result, includeVectors: true, fixture.TestStore.VectorsComparable);
    }

    public new class Fixture : BasicModelTests<string>.Fixture
    {
        public override TestStore TestStore => SqliteTestStore.Instance;
    }
}
