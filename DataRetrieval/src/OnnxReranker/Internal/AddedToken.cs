// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace CommunityToolkit.DataRetrieval.OnnxReranker.Internal;

/// <summary>
/// A token of the added vocabulary of a Hugging Face tokenizer, such as [SEP] or a run of spaces. It is matched
/// in the text before the tokenizer model reads the text.
/// </summary>
internal sealed record AddedToken(string Content, int Id, bool LeftStrip = false, bool RightStrip = false, bool SingleWord = false);
