// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Extensions.AI;

namespace CommunityToolkit.DocumentExtraction.VisionLanguageModel;

/// <summary>Configures vision language model transcription behavior.</summary>
/// <remarks>The client snapshots these values when it is constructed; later changes have no effect on it.</remarks>
public sealed class VisionLanguageModelDocumentExtractionClientOptions
{
    /// <summary>Gets or sets the transcription instruction.</summary>
    /// <remarks>
    /// Null selects the built-in prompt for the chosen output mode. An empty string sends only the document,
    /// for models trained to transcribe without an instruction.
    /// </remarks>
    public string? Prompt { get; set; }

    /// <summary>Gets or sets whether to request and validate structured output instead of free-form transcription.</summary>
    public bool UseStructuredOutput { get; set; }

    /// <summary>Gets or sets the chat options to send with each request, such as the output-token limit or temperature.</summary>
    /// <remarks>
    /// The client copies these options for every request. <see cref="Microsoft.Extensions.DocumentExtraction.DocumentExtractionOptions.ExtractorName"/>,
    /// when set, replaces <see cref="ChatOptions.ModelId"/>. Structured mode replaces <see cref="ChatOptions.ResponseFormat"/> with its schema.
    /// </remarks>
    public ChatOptions? ChatOptions { get; set; }

    /// <summary>Gets or sets whether a free-form reply that stopped for any reason other than <see cref="ChatFinishReason.Stop"/> fails the extraction.</summary>
    /// <remarks>
    /// Defaults to <see langword="true"/>, so a reply cut off by the output-token limit or a content filter throws
    /// <see cref="InvalidDataException"/> instead of returning a partial transcription. A reply without a finish reason is accepted.
    /// Structured output always fails on an incomplete reply, regardless of this setting.
    /// </remarks>
    public bool ThrowOnIncompleteReply { get; set; } = true;

    /// <summary>Gets or sets how to decode free-form replies into document structure.</summary>
    /// <remarks>Null keeps each reply as one text element. Cannot be combined with <see cref="UseStructuredOutput"/>.</remarks>
    public ReplyDecodingOptions? ReplyDecoding { get; set; }

    /// <summary>Gets or sets how to render documents into page images before sending them to the model.</summary>
    /// <remarks>Null sends every document to the model as supplied.</remarks>
    public PageRenderingOptions? PageRendering { get; set; }
}
