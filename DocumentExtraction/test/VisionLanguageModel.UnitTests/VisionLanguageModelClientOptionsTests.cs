// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DocumentExtraction;
using Microsoft.Extensions.Documents;

namespace CommunityToolkit.DocumentExtraction.VisionLanguageModel.UnitTests;

public sealed class VisionLanguageModelClientOptionsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Constructor_NullOrDefaultOptions_UsesFreeformDefaultAndBorrowsClient(bool nullOptions)
    {
        var settings = new VisionLanguageModelDocumentExtractionClientOptions();
        Assert.Null(settings.Prompt);
        Assert.False(settings.UseStructuredOutput);
        var chat = new RecordingChatClient(RecordingChatClient.Response("literal"));
        using var client = new VisionLanguageModelDocumentExtractionClient(chat, nullOptions ? null : settings);
        using var input = new MemoryStream([1, 2, 3]);
        var document = await client.ExtractAsync(input, "image", "image/png");
        var request = Assert.Single(chat.Requests);
        Assert.Contains("GitHub-flavored Markdown", Assert.IsType<TextContent>(request.Messages[0].Contents[0]).Text);
        Assert.Null(request.Options!.ResponseFormat);
        Assert.Equal("literal", Assert.IsType<TextContent>(Assert.Single(document.EnumerateContent()).Content).Text);
        client.Dispose();
        Assert.Equal(0, chat.DisposeCalls);
        input.Position = 0;
        Assert.Equal(1, input.ReadByte());
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, "custom instruction")]
    [InlineData(true, "custom instruction")]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(false, " \t")]
    [InlineData(true, " \t")]
    public async Task Constructor_SnapshotsPromptAndMode_AndPreservesRequestModelOverride(bool structured, string? prompt)
    {
        var settings = new VisionLanguageModelDocumentExtractionClientOptions { Prompt = prompt, UseStructuredOutput = structured };
        var response = RecordingChatClient.Response(structured ? """{"pages":[{"markdown":"literal"}]}""" : "literal");
        var chat = new RecordingChatClient(response);
        using var client = new VisionLanguageModelDocumentExtractionClient(chat, settings);
        settings.Prompt = "mutated";
        settings.UseStructuredOutput = !structured;
        using var input = new MemoryStream([1, 2, 3]);
        var document = await client.ExtractAsync(input, "image", "image/png", new() { ExtractorName = "request-model" });
        var request = Assert.Single(chat.Requests);
        if (prompt == "")
        {
            Assert.IsType<DataContent>(Assert.Single(request.Messages[0].Contents));
        }
        else
        {
            string instruction = Assert.IsType<TextContent>(request.Messages[0].Contents[0]).Text;
            Assert.Equal(prompt ?? instruction, instruction);
            if (prompt is null)
            {
                Assert.Contains(structured ? "JSON object" : "GitHub-flavored Markdown", instruction);
            }
        }

        Assert.Equal(structured, request.Options!.ResponseFormat is not null);
        Assert.Equal("request-model", request.Options.ModelId);
        Assert.Same(response, document.RawRepresentation);
        Assert.Equal("actual-vision-model", response.ModelId);
        Assert.Equal("literal", Assert.IsType<TextContent>(Assert.Single(document.EnumerateContent()).Content).Text);
        client.Dispose();
        Assert.Equal(0, chat.DisposeCalls);
    }

    [Fact]
    public void Constructor_OnlyExposesDependencyAndToolkitOptions()
    {
        var constructor = Assert.Single(typeof(VisionLanguageModelDocumentExtractionClient).GetConstructors());
        Assert.Equal([typeof(IChatClient), typeof(VisionLanguageModelDocumentExtractionClientOptions)],
            constructor.GetParameters().Select(parameter => parameter.ParameterType));
        Assert.Throws<ArgumentNullException>(() => new VisionLanguageModelDocumentExtractionClient(null!, new()));
    }

    [Theory]
    [InlineData(false, "image")]
    [InlineData(true, "frame:0")]
    public async Task RenamedProvider_PreservesSourceFrameIdentity(bool structured, string frame)
    {
        var response = RecordingChatClient.Response(structured ? """{"pages":[{"markdown":"literal"}]}""" : "literal");
        var chat = new RecordingChatClient(response);
        using var client = new VisionLanguageModelDocumentExtractionClient(chat, new() { UseStructuredOutput = structured });
        using var input = new MemoryStream([1, 2, 3]);
        var document = await client.ExtractAsync(input, "image", "image/png");

        Assert.Equal($"image:vision-llm:response:0:{frame}", Assert.Single(document.SourcePages).Identifier);
        Assert.Equal("CommunityToolkit.DocumentExtraction.VisionLanguageModel", client.GetType().Assembly.GetName().Name);
        Assert.Equal(
            [typeof(PageRenderingOptions), typeof(RenderedPage), typeof(ReplyDecodingOptions),
                typeof(VisionLanguageModelDocumentExtractionClient), typeof(VisionLanguageModelDocumentExtractionClientOptions)],
            client.GetType().Assembly.GetExportedTypes().OrderBy(type => type.Name));
    }

    [Fact]
    public async Task ChatOptions_AreCopiedForEachRequest_AndExtractorNameOverridesModel()
    {
        var settings = new VisionLanguageModelDocumentExtractionClientOptions
        {
            ChatOptions = new() { ModelId = "configured", MaxOutputTokens = 4096, Temperature = 0, ResponseFormat = ChatResponseFormat.Text },
        };
        var chat = new RecordingChatClient(RecordingChatClient.Response("a"), RecordingChatClient.Response("b"));
        using var client = new VisionLanguageModelDocumentExtractionClient(chat, settings);
        settings.ChatOptions.MaxOutputTokens = 1;
        await client.ExtractAsync(new MemoryStream([1]), "a.png", "image/png");
        await client.ExtractAsync(new MemoryStream([1]), "b.png", "image/png", new() { ExtractorName = "requested" });

        Assert.Equal(["configured", "requested"], chat.Requests.Select(request => request.Options!.ModelId));
        Assert.All(chat.Requests, request => Assert.Equal(4096, request.Options!.MaxOutputTokens));
        Assert.All(chat.Requests, request => Assert.Same(ChatResponseFormat.Text, request.Options!.ResponseFormat));
        Assert.NotSame(chat.Requests[0].Options, chat.Requests[1].Options);
        Assert.Equal("configured", settings.ChatOptions.ModelId);

        var structuredChat = new RecordingChatClient(RecordingChatClient.Response("""{"pages":[]}"""));
        using var structured = new VisionLanguageModelDocumentExtractionClient(structuredChat, new()
        {
            UseStructuredOutput = true,
            ChatOptions = new() { ResponseFormat = ChatResponseFormat.Text },
        });
        await structured.ExtractAsync(new MemoryStream([1]), "c.png", "image/png");
        Assert.IsType<ChatResponseFormatJson>(Assert.Single(structuredChat.Requests).Options!.ResponseFormat);
    }

    [Theory]
    [InlineData(false, true, "length", true)]
    [InlineData(false, true, "content_filter", true)]
    [InlineData(false, true, "stop", false)]
    [InlineData(false, true, null, false)]
    [InlineData(false, false, "length", false)]
    [InlineData(true, true, "length", true)]
    [InlineData(true, false, "length", true)]
    [InlineData(true, false, "content_filter", true)]
    public async Task IncompleteReply_ThrowsUnlessFreeformOptsOut(bool structured, bool throwOnIncomplete, string? finishReason, bool throws)
    {
        var response = Finished(structured ? """{"pages":[{"markdown":"partial"}]}""" : "partial", finishReason);
        var chat = new RecordingChatClient(response);
        using var client = new VisionLanguageModelDocumentExtractionClient(chat, new()
        {
            UseStructuredOutput = structured,
            ThrowOnIncompleteReply = throwOnIncomplete,
        });

        Task<ExtractionDocument> extraction = client.ExtractAsync(new MemoryStream([1]), "scan.png", "image/png");
        if (!throws)
        {
            Assert.Same(response, (await extraction).RawRepresentation);
            return;
        }

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => extraction);
        Assert.Equal(
            $"'scan.png': the model stopped with finish reason '{finishReason}', so the reply is incomplete." +
            (finishReason == "length" ? " Increase ChatOptions.MaxOutputTokens." : ""),
            error.Message);
    }

    [Theory]
    [InlineData(null, "text/markdown")]
    [InlineData("text/html", "text/html")]
    public async Task ReplyDecoding_PassesReplyToDecoder_AndAttributesEverythingToTheReplyFrameFirst(string? mediaType, string expectedMediaType)
    {
        const string reply = "# Title\n\n| a | b |\n|---|---|\n| 1 | 2 |\n";
        object nativeResponse = new();
        var response = RecordingChatClient.Response(reply, nativeResponse);
        var decoder = new FakeDecoder();
        var decoding = new ReplyDecodingOptions(decoder);
        if (mediaType is not null)
        {
            decoding.MediaType = mediaType;
        }

        var client = new VisionLanguageModelDocumentExtractionClient(new RecordingChatClient(response), new() { ReplyDecoding = decoding });
        var document = await client.ExtractAsync(new MemoryStream([1]), "scan.png", "image/png");

        var call = Assert.Single(decoder.Calls);
        Assert.Equal((reply, "scan.png", expectedMediaType, (DocumentExtractionOptions?)null), call);
        Assert.Same(response, document.RawRepresentation);
        var page = Assert.Single(document.SourcePages);
        Assert.Equal("scan.png:vision-llm:response:0:image", page.Identifier);
        var section = Assert.Single(document.Sections);
        Assert.Same(page, Assert.Single(section.Sources).Page);
        Assert.Same(nativeResponse, section.Sources[0].GetRawRepresentation());
        Assert.Equal(2, section.Elements.Count);
        Assert.Same(section.Sources[0], Assert.Single(section.Elements[0].Sources));
        Assert.Equal([section.Sources[0], FakeDecoder.DecoderSource], section.Elements[1].Sources);
        Assert.Single(section.Elements.OfType<ExtractionDocumentTableElement>());
        client.Dispose();
        Assert.Equal(0, decoder.DisposeCalls);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \n")]
    public async Task ReplyDecoding_DoesNotDecodeBlankReplies(string reply)
    {
        var decoder = new FakeDecoder();
        using var client = new VisionLanguageModelDocumentExtractionClient(
            new RecordingChatClient(Finished(reply, "stop")), new() { ReplyDecoding = new(decoder) });
        var document = await client.ExtractAsync(new MemoryStream([1]), "blank.png", "image/png");
        Assert.Empty(decoder.Calls);
        Assert.IsType<ChatResponse>(document.RawRepresentation);
        Assert.Single(document.Sections);
    }

    [Fact]
    public void Options_ValidateArgumentsAndRejectDecodingStructuredOutput()
    {
        Assert.Throws<ArgumentNullException>(() => new ReplyDecodingOptions(null!));
        Assert.Throws<ArgumentException>(() => new ReplyDecodingOptions(new FakeDecoder()) { MediaType = " " });
        Assert.Throws<ArgumentNullException>(() => new PageRenderingOptions(null!));
        Assert.Equal(["application/pdf"], new PageRenderingOptions(TwoPages).MediaTypes);
        Assert.Throws<ArgumentNullException>(() => new RenderedPage(null!, new ExtractionDocumentSourcePage("p", 1)));
        Assert.Throws<ArgumentNullException>(() => new RenderedPage(new DataContent(new byte[] { 1 }, "image/png"), null!));
        Assert.True(new VisionLanguageModelDocumentExtractionClientOptions().ThrowOnIncompleteReply);

        var error = Assert.Throws<ArgumentException>(() => new VisionLanguageModelDocumentExtractionClient(new RecordingChatClient(), new()
        {
            UseStructuredOutput = true,
            ReplyDecoding = new(new FakeDecoder()),
        }));
        Assert.Equal("options", error.ParamName);
    }

    [Fact]
    public async Task PageRendering_SendsEachPageAsAnImage_AndMergesDecodedPagesWithPageProvenance()
    {
        var first = Finished("# One\n\n| a |\n|---|\n| 1 |\n", "stop");
        var second = Finished("# Two\n\n| b |\n|---|\n| 2 |\n", "stop");
        var chat = new RecordingChatClient(first, second);
        var rendered = new List<RenderedPage>();
        using var client = new VisionLanguageModelDocumentExtractionClient(chat, new()
        {
            Prompt = "",
            ReplyDecoding = new(new FakeDecoder()),
            PageRendering = new((stream, mediaType, token) => Record(TwoPages(stream, mediaType, token), rendered)),
        });

        using var input = new BorrowedInput([37, 80, 68, 70]);
        var document = await client.ExtractAsync(input, "report.pdf", "application/pdf");

        Assert.Equal(2, chat.Requests.Count);
        for (int i = 0; i < 2; i++)
        {
            Assert.Same(rendered[i].Image, Assert.Single(chat.Requests[i].Messages[0].Contents));
        }

        Assert.Equal("report.pdf", document.Identifier);
        Assert.Equal(rendered.Select(page => page.Page), document.SourcePages);
        Assert.Equal(2, document.Sections.Count);
        for (int i = 0; i < 2; i++)
        {
            Assert.Same(rendered[i].Page, Assert.Single(document.Sections[i].Sources).Page);
            Assert.All(document.Sections[i].Elements, element => Assert.Same(rendered[i].Page, element.Sources[0].Page));
        }

        Assert.Equal(2, document.Sections.SelectMany(section => section.Elements).OfType<ExtractionDocumentTableElement>().Count());
        Assert.Equal([first, second], Assert.IsType<List<ChatResponse>>(document.RawRepresentation));
        Assert.Equal("# One\n\n| a |\n|---|\n| 1 |\n\n\n# Two\n\n| b |\n|---|\n| 2 |\n", Assert.IsType<TextContent>(document.Content).Text);
        input.AssertStillReadable(37);
    }

    [Fact]
    public async Task PageRendering_IncompletePage_NamesThePage()
    {
        var chat = new RecordingChatClient(Finished("one", "stop"), Finished("tw", "length"));
        using var client = new VisionLanguageModelDocumentExtractionClient(chat, new() { PageRendering = new(TwoPages) });
        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => client.ExtractAsync(new MemoryStream([1]), "report.pdf", "application/pdf"));
        Assert.StartsWith("'report.pdf' page 2: the model stopped with finish reason 'length'", error.Message);
    }

    [Fact]
    public async Task PageRendering_StructuredPages_ReferenceTheRenderedPageInsteadOfModelPageIndexes()
    {
        var chat = new RecordingChatClient(
            RecordingChatClient.Response("""{"pages":[{"index":0,"markdown":"one"}]}"""),
            RecordingChatClient.Response("""{"pages":[{"index":0,"markdown":"two"}]}"""));
        using var client = new VisionLanguageModelDocumentExtractionClient(chat, new()
        {
            UseStructuredOutput = true,
            PageRendering = new(TwoPages),
        });
        var document = await client.ExtractAsync(new MemoryStream([1]), "report.pdf", "application/pdf");

        Assert.Equal([1, 2], document.SourcePages.Select(page => page.PageNumber));
        Assert.Equal(document.SourcePages, document.Sections.Select(section => Assert.Single(section.Sources).Page));
        Assert.Equal(["one", "two"], document.EnumerateContent().Select(element => Assert.IsType<TextContent>(element.Content).Text));
    }

    [Fact]
    public async Task PageRendering_OnlyRendersConfiguredMediaTypes()
    {
        int renders = 0;
        async IAsyncEnumerable<RenderedPage> Counted(Stream stream, string mediaType, [EnumeratorCancellation] CancellationToken token)
        {
            renders++;
            await foreach (var page in TwoPages(stream, mediaType, token))
            {
                yield return page;
            }
        }

        var rendering = new PageRenderingOptions(Counted);
        rendering.MediaTypes.Add("application/vnd.ms-xpsdocument");
        var chat = new RecordingChatClient(Finished("image", "stop"), Finished("1", "stop"), Finished("2", "stop"));
        using var client = new VisionLanguageModelDocumentExtractionClient(chat, new() { PageRendering = rendering });

        await client.ExtractAsync(new MemoryStream([1, 2]), "photo.jpg", "image/jpeg");
        Assert.Equal(0, renders);
        Assert.Equal("image/jpeg", Assert.IsType<DataContent>(chat.Requests[0].Messages[0].Contents[1]).MediaType);

        var document = await client.ExtractAsync(new MemoryStream([1]), "doc.xps", "APPLICATION/VND.MS-XPSDOCUMENT");
        Assert.Equal(1, renders);
        Assert.Equal(2, document.Sections.Count);
        await Assert.ThrowsAsync<NotSupportedException>(() => client.ExtractAsync(new MemoryStream([1]), "doc.docx", "application/msword"));
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/pdf")]
    public async Task PageRendering_RejectsRenderedPagesThatAreNotImages(string pageMediaType)
    {
        async IAsyncEnumerable<RenderedPage> NonImagePages(Stream stream, string mediaType, [EnumeratorCancellation] CancellationToken token)
        {
            await Task.Yield();
            yield return new RenderedPage(new DataContent(new byte[] { 1 }, pageMediaType), new ExtractionDocumentSourcePage("p1", 1));
        }

        var chat = new RecordingChatClient();
        using var client = new VisionLanguageModelDocumentExtractionClient(chat, new() { PageRendering = new(NonImagePages) });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.ExtractAsync(new MemoryStream([1]), "a.pdf", "application/pdf"));
        Assert.Contains($"'{pageMediaType}' for 'a.pdf' page 1", error.Message);
        Assert.Empty(chat.Requests);
    }

    [Fact]
    public async Task PageRendering_EmptyStructuredReply_KeepsThePage()
    {
        var first = RecordingChatClient.Response("""{"pages":[{"markdown":"one"}]}""");
        var blank = RecordingChatClient.Response("""{"pages":[]}""");
        var third = RecordingChatClient.Response("""{"pages":[{"markdown":"three"}]}""");
        var rendered = new List<RenderedPage>();
        using var client = new VisionLanguageModelDocumentExtractionClient(new RecordingChatClient(first, blank, third), new()
        {
            UseStructuredOutput = true,
            PageRendering = new((stream, mediaType, token) => Record(Pages(3, token), rendered)),
        });
        var document = await client.ExtractAsync(new MemoryStream([1]), "report.pdf", "application/pdf");

        Assert.Equal(rendered.Select(page => page.Page), document.SourcePages);
        Assert.Equal([rendered[0].Page, rendered[2].Page], document.Sections.Select(section => Assert.Single(section.Sources).Page));
        Assert.Equal([first, blank, third], Assert.IsType<List<ChatResponse>>(document.RawRepresentation));
    }

    [Fact]
    public async Task ReplyDecoding_PreSourcedDecoderSection_StillReferencesTheRenderedPage()
    {
        var decoderPage = new ExtractionDocumentSourcePage("reply", 1);
        var decoder = new DelegateDecoder(identifier =>
        {
            var section = new ExtractionDocumentSection();
            section.Sources.Add(new ExtractionDocumentSourceReference(decoderPage));
            section.Elements.Add(new ExtractionDocumentTextElement(new TextContent("text")));
            var result = new ExtractionDocument(identifier);
            result.SourcePages.Add(decoderPage);
            result.Sections.Add(section);
            return result;
        });
        var rendered = new List<RenderedPage>();
        using var client = new VisionLanguageModelDocumentExtractionClient(
            new RecordingChatClient(Finished("one", "stop"), Finished("two", "stop")), new()
            {
                ReplyDecoding = new(decoder),
                PageRendering = new((stream, mediaType, token) => Record(TwoPages(stream, mediaType, token), rendered)),
            });
        var document = await client.ExtractAsync(new MemoryStream([1]), "report.pdf", "application/pdf");

        Assert.Equal(rendered.Select(page => page.Page), document.SourcePages);
        for (int i = 0; i < 2; i++)
        {
            var section = document.Sections[i];
            Assert.Equal([rendered[i].Page, decoderPage], section.Sources.Select(source => source.Page));
            Assert.Same(rendered[i].Page, Assert.Single(section.Elements[0].Sources).Page);
        }
    }

    [Fact]
    public async Task ReplyDecoding_AttributesNestedSectionsAndTableCells()
    {
        var decoderSource = new ExtractionDocumentSourceReference(new ExtractionDocumentSourcePage("reply", null));
        var header = new ExtractionDocumentTableCell(new ExtractionDocumentTextElement(new TextContent("h")), 1, 2, "columnHeader");
        header.Sources.Add(decoderSource);
        var table = new ExtractionDocumentTableElement(null, 2, 2);
        table.Cells[0, 0] = header;
        table.Cells[1, 0] = new ExtractionDocumentTableCell(new ExtractionDocumentTextElement(new TextContent("a")));
        var nested = new ExtractionDocumentSection();
        nested.Elements.Add(table);
        var decoder = new DelegateDecoder(identifier =>
        {
            var outer = new ExtractionDocumentSection();
            outer.Elements.Add(nested);
            var result = new ExtractionDocument(identifier);
            result.Sections.Add(outer);
            return result;
        });
        using var client = new VisionLanguageModelDocumentExtractionClient(
            new RecordingChatClient(Finished("| h |", "stop")), new() { ReplyDecoding = new(decoder) });
        var document = await client.ExtractAsync(new MemoryStream([1]), "scan.png", "image/png");

        var frame = Assert.Single(document.Sections[0].Sources);
        Assert.Same(frame, Assert.Single(nested.Sources));
        Assert.Same(frame, Assert.Single(table.Sources));
        Assert.Equal([frame, decoderSource], header.Sources);
        Assert.Same(frame, Assert.Single(header.Content!.Sources));
        Assert.Same(frame, Assert.Single(table.Cells[1, 0]!.Sources));
        Assert.Same(frame, Assert.Single(table.Cells[1, 0]!.Content!.Sources));
    }

    private static ChatResponse Finished(string text, string? finishReason)
        => new(new ChatMessage(ChatRole.Assistant, text)) { FinishReason = finishReason is null ? null : new ChatFinishReason(finishReason) };

    private static async IAsyncEnumerable<RenderedPage> TwoPages(Stream stream, string mediaType, [EnumeratorCancellation] CancellationToken token)
    {
        Assert.Equal(0, stream.Position);
        await foreach (var page in Pages(2, token))
        {
            yield return page;
        }
    }

    private static async IAsyncEnumerable<RenderedPage> Pages(int count, [EnumeratorCancellation] CancellationToken token)
    {
        for (int number = 1; number <= count; number++)
        {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            yield return new RenderedPage(
                new DataContent(new byte[] { 137, 80, 78, 71, (byte)number }, "image/png"),
                new ExtractionDocumentSourcePage($"page-{number}", number, new ExtractionDocumentPageDimensions(1700, 2200),
                    ExtractionDocumentCoordinateUnit.Pixel, ExtractionDocumentCoordinateOrigin.TopLeft));
        }
    }

    private static async IAsyncEnumerable<RenderedPage> Record(IAsyncEnumerable<RenderedPage> pages, List<RenderedPage> rendered)
    {
        await foreach (var page in pages)
        {
            rendered.Add(page);
            yield return page;
        }
    }

    private sealed class DelegateDecoder(Func<string, ExtractionDocument> decode) : DocumentExtractionClient
    {
        public override Task<ExtractionDocument> ExtractAsync(
            Stream document, string identifier, string mediaType, DocumentExtractionOptions? options = null, CancellationToken cancellationToken = default)
            => Task.FromResult(decode(identifier));
    }

    /// <summary>Stands in for a community Markdown provider: a heading element and a table element, with content but only the table sourced.</summary>
    private sealed class FakeDecoder : DocumentExtractionClient
    {
        public static readonly ExtractionDocumentSourceReference DecoderSource = new(new ExtractionDocumentSourcePage("decoder", null));

        public List<(string Text, string Identifier, string MediaType, DocumentExtractionOptions? Options)> Calls { get; } = [];
        public int DisposeCalls { get; private set; }

        public override async Task<ExtractionDocument> ExtractAsync(
            Stream document, string identifier, string mediaType, DocumentExtractionOptions? options = null, CancellationToken cancellationToken = default)
        {
            string text = await new StreamReader(document, Encoding.UTF8).ReadToEndAsync(cancellationToken);
            Calls.Add((text, identifier, mediaType, options));
            string[] lines = text.Split('\n');
            var section = new ExtractionDocumentSection();
            section.Elements.Add(new ExtractionDocumentTextElement(new TextContent(lines[0].TrimStart('#', ' '))) { HeadingLevel = 1 });
            var table = new ExtractionDocumentTableElement(new TextContent(string.Join("\n", lines.Skip(2))), 0, 0);
            table.Sources.Add(DecoderSource);
            section.Elements.Add(table);
            var result = new ExtractionDocument(identifier, new TextContent(text));
            result.Sections.Add(section);
            return result;
        }

        protected override void Dispose(bool disposing)
        {
            DisposeCalls++;
            base.Dispose(disposing);
        }
    }
}