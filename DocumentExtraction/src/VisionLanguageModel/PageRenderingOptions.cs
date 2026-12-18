// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace CommunityToolkit.DocumentExtraction.VisionLanguageModel;

/// <summary>Renders documents into page images that are sent to the model one page per request.</summary>
/// <remarks>
/// Use this for models or chat clients that accept images but not the original format, such as PDF. Rendering settings
/// such as resolution belong to the renderer. Rendered images must be <c>image/*</c> content. Every rendered
/// <see cref="RenderedPage.Page"/> is listed in the result's source pages, even when the model returns no content for it;
/// sections from each page reference that page, and the result's raw representation is the list of per-page chat responses.
/// </remarks>
public sealed class PageRenderingOptions
{
    /// <summary>Creates rendering options for the supplied renderer.</summary>
    /// <param name="renderer">Renders a document stream of the given media type into page images, in page order.</param>
    public PageRenderingOptions(Func<Stream, string, CancellationToken, IAsyncEnumerable<RenderedPage>> renderer)
    {
        Throw.IfNull(renderer);
        Renderer = renderer;
    }

    /// <summary>Gets the renderer that turns a document into page images.</summary>
    public Func<Stream, string, CancellationToken, IAsyncEnumerable<RenderedPage>> Renderer { get; }

    /// <summary>Gets the media types to render. Defaults to <c>application/pdf</c>; other inputs are sent as supplied.</summary>
    public IList<string> MediaTypes { get; } = ["application/pdf"];
}
