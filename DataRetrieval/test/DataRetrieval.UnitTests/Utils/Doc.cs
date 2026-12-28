// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace CommunityToolkit.DataRetrieval.UnitTests.Utils;

/// <summary>A record for the pipeline tests: a passage, its kind and the source it comes from.</summary>
public sealed class Doc
{
    public string Id { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;

    public string Kind { get; set; } = "doc";

    public string Source { get; set; } = string.Empty;

    public int Level { get; set; }

    public static Doc Of(string text, string kind = "doc", string? source = null, int level = 0)
        => new() { Id = text, Text = text, Kind = kind, Source = source ?? text, Level = level };
}
