// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using CommunityToolkit.DataRetrieval.UnitTests.Utils;
using Microsoft.Extensions.DependencyInjection;

namespace CommunityToolkit.DataRetrieval.UnitTests.Retrieval;

public class DataRetrievalServiceCollectionExtensionsTests
{
    [Fact]
    public async Task EachBuilderRetrievesThroughItsOwnProcessors()
    {
        var first = new SearchMapCollection().Map("q", Doc.Of("a"), Doc.Of("b"), Doc.Of("c"));
        var second = new SearchMapCollection().Map("q", Doc.Of("x"), Doc.Of("y"), Doc.Of("z"));
        var services = new ServiceCollection();
        services.AddRetrievalPipeline().UseResultProcessor<KeepOne>().AsRetriever<string, Doc>(_ => first, d => d.Text);
        services.AddRetrievalPipeline().UseResultProcessor<KeepTwo>().AsRetriever<string, Doc>(_ => second, d => d.Text);
        using var provider = services.BuildServiceProvider();

        var contents = new List<List<string>>();
        foreach (IRetriever retriever in provider.GetServices<IRetriever>())
        {
            contents.Add((await retriever.RetrieveAsync("q")).Chunks.Select(c => c.Content).ToList());
        }

        Assert.Equal([["a"], ["x", "y"]], contents);
    }

    [Fact]
    public void RetrievalPipelineIsThePipelineOfTheLastBuilder()
    {
        var services = new ServiceCollection();
        services.AddRetrievalPipeline().UseResultProcessor<KeepOne>();
        services.AddRetrievalPipeline(_ => new RetrievalPipeline()).UseResultProcessor<KeepTwo>();
        using var provider = services.BuildServiceProvider();

        RetrievalPipeline pipeline = provider.GetRequiredService<RetrievalPipeline>();

        Assert.IsType<KeepTwo>(Assert.Single(pipeline.ResultProcessors));
        Assert.Same(pipeline, provider.GetRequiredService<RetrievalPipeline>());
    }

    public sealed class KeepOne : RetrievalResultProcessor
    {
        public override Task<RetrievalResults> ProcessAsync(RetrievalResults results, RetrievalQuery query, CancellationToken cancellationToken = default)
        {
            results.Chunks = results.Chunks.Take(1).ToList();
            return Task.FromResult(results);
        }
    }

    public sealed class KeepTwo : RetrievalResultProcessor
    {
        public override Task<RetrievalResults> ProcessAsync(RetrievalResults results, RetrievalQuery query, CancellationToken cancellationToken = default)
        {
            results.Chunks = results.Chunks.Take(2).ToList();
            return Task.FromResult(results);
        }
    }
}
