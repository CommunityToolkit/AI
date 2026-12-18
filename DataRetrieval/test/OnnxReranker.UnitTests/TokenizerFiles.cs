// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

[assembly: AssemblyFixture(typeof(CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests.TokenizerFiles))]

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

/// <summary>
/// The tokenizer files, without the models, of two re-rankers with a SentencePiece vocabulary, at fixed
/// revisions: BAAI/bge-reranker-base (MIT, XLM-RoBERTa) and mixedbread-ai/mxbai-rerank-xsmall-v1
/// (Apache 2.0, DeBERTa-v3).
/// </summary>
public sealed class TokenizerFiles : IAsyncLifetime
{
    private const string XlmRobertaRevision = "2cfc18c9415c912f9d8155881c133215df768a70";
    private const string DebertaRevision = "b5c6e9da73abc3711f593f705371cdbe9e0fe422";

    public string XlmRoberta { get; } = HuggingFaceFiles.FolderOf("bge-reranker-base", XlmRobertaRevision);

    public string Deberta { get; } = HuggingFaceFiles.FolderOf("mxbai-rerank-xsmall-v1", DebertaRevision);

    public async ValueTask InitializeAsync()
    {
        await HuggingFaceFiles.DownloadAsync("BAAI/bge-reranker-base", XlmRobertaRevision, XlmRoberta,
        [
            ("tokenizer.json", "9eb652ac4e40cc093272bbbe0f55d521cf67570060227109b5cdc20945a4489e"),
            ("tokenizer_config.json", "a1d6bc8734a6f635dc158508bef000f8e2e5a759c7d92f984b2c86e5ff53425b"),
            ("sentencepiece.bpe.model", "cfc8146abe2a0488e9e2a0c56de7952f7c11ab059eca145a0a727afce0db2865"),
        ]);
        await HuggingFaceFiles.DownloadAsync("mixedbread-ai/mxbai-rerank-xsmall-v1", DebertaRevision, Deberta,
        [
            ("tokenizer.json", "305674b4d785287feecfb5f73f24aa75e9b57c87c579cfe24fbd207987d4b4c4"),
            ("tokenizer_config.json", "aafc9f36a056307bf0cbfcbd42fe00d9df89083d23db6114466c8bfaedb09ce5"),
            ("spm.model", "c679fbf93643d19aab7ee10c0b99e460bdbc02fedf34b92b05af343b4af586fd"),
        ]);
    }

    public ValueTask DisposeAsync() => default;

    /// <summary>A new temporary folder with copies of some of the files of <paramref name="folder"/>.</summary>
    public static string CopyOf(string folder, params string[] names)
    {
        string copy = Path.Combine(Path.GetTempPath(), "dataretrieval-tokenizer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(copy);
        foreach (string name in names)
        {
            File.Copy(Path.Combine(folder, name), Path.Combine(copy, name));
        }

        return copy;
    }
}
