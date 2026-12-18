// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#if NETFRAMEWORK
using System.Net.Http;
#endif
using System.Security.Cryptography;

[assembly: AssemblyFixture(typeof(CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests.RerankerModel))]

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

/// <summary>
/// A small cross-encoder for the tests: christianengel/rerank-mini-32m (Apache 2.0, ModernBERT, 32M
/// parameters), int8 ONNX, at a fixed revision. The files are downloaded once from Hugging Face and
/// checked against their SHA-256; set DATARETRIEVAL_MODELS to keep them in another folder.
/// </summary>
public sealed class RerankerModel : IAsyncLifetime
{
    private const string Repository = "christianengel/rerank-mini-32m";
    private const string Revision = "fd56083720395487e5d53c23a1aad61f7738bba8";

    private static readonly (string File, string Sha256)[] Files =
    [
        ("onnx/model_int8.onnx", "ba8473624edd7eb8d629e43e211587cba5d871676728a64d72970e589980f551"),
        ("tokenizer.json", "6c8aaa9a542084f2457eab775d4eeb51f92a70c0fd9de28d5edb0ddec3c08d30"),
        ("tokenizer_config.json", "5926e6ec4294f80294bd98d9176defa9fbae7f140525d06a1da987488e74a973"),
        ("config.json", "6dc563b6ff1faebb5164f2350efd8a1caff1aef499683a33635c9dba38e71846"),
    ];

    public string Folder { get; } = Path.Combine(
        Environment.GetEnvironmentVariable("DATARETRIEVAL_MODELS") is { Length: > 0 } root
            ? root
            : Path.Combine(Path.GetTempPath(), "CommunityToolkit.DataRetrieval.Models"),
        "rerank-mini-32m",
        Revision[..12]);

    public string ModelPath => Path.Combine(Folder, "onnx", "model_int8.onnx");

    public string TokenizerPath => Folder;

    public async ValueTask InitializeAsync()
    {
        using var http = new HttpClient();
        foreach (var (file, sha256) in Files)
        {
            string path = Path.Combine(Folder, file);
            if (File.Exists(path) && Sha256Of(path) == sha256)
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string download = path + ".download";
            using (var response = await http.GetAsync(
                new Uri($"https://huggingface.co/{Repository}/resolve/{Revision}/{file}"),
                HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                using var stream = File.Create(download);
                await response.Content.CopyToAsync(stream);
            }

            if (Sha256Of(download) != sha256)
            {
                File.Delete(download);
                throw new InvalidOperationException($"{Repository}/{file} at {Revision} does not have the expected SHA-256.");
            }

            File.Delete(path);
            File.Move(download, path);
        }
    }

    public ValueTask DisposeAsync() => default;

    private static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha256 = SHA256.Create();
        return BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
    }
}
