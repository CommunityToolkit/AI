// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Shared.Diagnostics;

namespace CommunityToolkit.DataRetrieval;

/// <summary>
/// Keeps at most <see cref="MaxPerSource"/> chunks from the same source, in the order of the results.
/// </summary>
/// <remarks>
/// A long document split into many chunks can fill the results by itself; a limit per source leaves
/// room for the other sources. Chunks without a source are all kept.
/// <code>
/// pipeline.ResultProcessors.Add(new PerSourceLimiter(chunk =&gt; chunk.Record["Path"] as string));
/// </code>
/// </remarks>
public sealed class PerSourceLimiter : RetrievalResultProcessor
{
    private readonly Func<RetrievalChunk, string?> _sourceSelector;

    /// <summary>
    /// Initializes a new instance of the <see cref="PerSourceLimiter"/> class.
    /// </summary>
    /// <param name="sourceSelector">Returns the source of a chunk, for example the path of its file.</param>
    public PerSourceLimiter(Func<RetrievalChunk, string?> sourceSelector)
    {
        _sourceSelector = Throw.IfNull(sourceSelector);
    }

    /// <summary>Gets the maximum number of chunks from the same source. Default: 2.</summary>
    public int MaxPerSource { get; init; } = 2;

    /// <inheritdoc/>
    public override Task<RetrievalResults> ProcessAsync(
        RetrievalResults results, RetrievalQuery query, CancellationToken cancellationToken = default)
    {
        _ = Throw.IfNull(results);

        var perSource = new Dictionary<string, int>(StringComparer.Ordinal);
        results.Chunks = results.Chunks
            .Where(chunk =>
            {
                if (_sourceSelector(chunk) is not { } source)
                {
                    return true;
                }

                perSource[source] = perSource.TryGetValue(source, out int count) ? count + 1 : 1;
                return perSource[source] <= MaxPerSource;
            })
            .ToList();
        return Task.FromResult(results);
    }
}
