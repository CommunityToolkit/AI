// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CommunityToolkit.DataRetrieval;

/// <summary>
/// Extension methods for registering retrieval pipeline builders with dependency injection.
/// </summary>
public static class DataRetrievalServiceCollectionExtensions
{
    /// <summary>
    /// Registers a <see cref="RetrievalPipeline"/> singleton and returns a
    /// <see cref="RetrievalPipelineBuilder"/> for composing processors.
    /// </summary>
    /// <example>
    /// <code>
    /// builder.Services.AddRetrievalPipeline()
    ///     .UseQueryExpansion(o => o.VariantCount = 5)
    ///     .UseLlmReranking()
    ///     .UseCrag();
    /// </code>
    /// </example>
    public static RetrievalPipelineBuilder AddRetrievalPipeline(
        this IServiceCollection services)
        => services.AddRetrievalPipeline(sp => new RetrievalPipeline(loggerFactory: sp.GetService<ILoggerFactory>()));

    /// <summary>
    /// Registers a <see cref="RetrievalPipeline"/> singleton using a custom factory and returns a
    /// <see cref="RetrievalPipelineBuilder"/> for composing processors on top.
    /// </summary>
    /// <remarks>
    /// Each builder has its own pipeline, which its <see cref="RetrievalPipelineBuilder.AsRetriever{TKey, TRecord}"/>
    /// uses. With several builders, <see cref="RetrievalPipeline"/> resolves the pipeline of the last one.
    /// </remarks>
    public static RetrievalPipelineBuilder AddRetrievalPipeline(
        this IServiceCollection services,
        Func<IServiceProvider, RetrievalPipeline> pipelineFactory)
    {
        var pipelineBuilder = new RetrievalPipelineBuilder { Services = services };

        services.AddKeyedSingleton(pipelineBuilder.PipelineKey, (sp, _) =>
        {
            var pipeline = pipelineFactory(sp);

            foreach (var factory in pipelineBuilder.QueryProcessorFactories)
                pipeline.QueryProcessors.Add(factory(sp));

            foreach (var factory in pipelineBuilder.ResultProcessorFactories)
                pipeline.ResultProcessors.Add(factory(sp));

            return pipeline;
        });
        services.AddSingleton(sp => sp.GetRequiredKeyedService<RetrievalPipeline>(pipelineBuilder.PipelineKey));

        return pipelineBuilder;
    }
}
