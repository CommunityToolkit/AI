// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Documents;

namespace CommunityToolkit.DocumentExtraction.VisionLanguageModel;

/// <summary>A page image produced by a <see cref="PageRenderingOptions.Renderer"/>.</summary>
public sealed class RenderedPage
{
    /// <summary>Creates a rendered page.</summary>
    /// <param name="image">The page image to send to the model. Must be <c>image/*</c> content.</param>
    /// <param name="page">The source page the image was rendered from, used as the provenance of the page's content.</param>
    public RenderedPage(DataContent image, ExtractionDocumentSourcePage page)
    {
        Throw.IfNull(image);
        Throw.IfNull(page);
        Image = image;
        Page = page;
    }

    /// <summary>Gets the page image to send to the model.</summary>
    public DataContent Image { get; }

    /// <summary>Gets the source page the image was rendered from.</summary>
    public ExtractionDocumentSourcePage Page { get; }
}
