// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Extensions.DocumentExtraction;

namespace CommunityToolkit.DocumentExtraction.VisionLanguageModel;

/// <summary>Decodes a vision language model's free-form reply with another document extraction client.</summary>
/// <remarks>
/// The model's reply text is passed to <see cref="Decoder"/> as a UTF-8 stream of <see cref="MediaType"/>, such as a
/// Markdown or HTML extraction client. Every section, element and table cell the decoder returns references the page the
/// reply was read from first; the decoder's own references are kept after it. The decoded document's source pages are the
/// input's pages, and its raw representation is the <see cref="Microsoft.Extensions.AI.ChatResponse"/>.
/// Empty or whitespace replies are not decoded.
/// </remarks>
public sealed class ReplyDecodingOptions
{
    private string _mediaType = "text/markdown";

    /// <summary>Creates decoding options for the supplied decoder.</summary>
    /// <param name="decoder">The client that decodes the reply text. The vision client borrows it and does not dispose it.</param>
    public ReplyDecodingOptions(DocumentExtractionClient decoder)
    {
        Throw.IfNull(decoder);
        Decoder = decoder;
    }

    /// <summary>Gets the client that decodes the reply text.</summary>
    public DocumentExtractionClient Decoder { get; }

    /// <summary>Gets or sets the media type of the model's reply. Defaults to <c>text/markdown</c>.</summary>
    public string MediaType
    {
        get => _mediaType;
        set
        {
            Throw.IfNullOrWhitespace(value);
            _mediaType = value;
        }
    }
}
