// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#if NETFRAMEWORK
using System.Net.Http;
#endif
using System.Security.Cryptography;

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

/// <summary>
/// Files of a Hugging Face repository at a fixed revision, downloaded once and checked against their
/// SHA-256. They are kept in the temporary folder; set DATARETRIEVAL_MODELS to keep them in another one.
/// </summary>
internal static class HuggingFaceFiles
{
    public static string FolderOf(string name, string revision) => Path.Combine(
        Environment.GetEnvironmentVariable("DATARETRIEVAL_MODELS") is { Length: > 0 } root
            ? root
            : Path.Combine(Path.GetTempPath(), "CommunityToolkit.DataRetrieval.Models"),
        name,
        revision[..12]);

    public static async Task DownloadAsync(string repository, string revision, string folder, (string File, string Sha256)[] files)
    {
        using var http = new HttpClient();
        foreach (var (file, sha256) in files)
        {
            string path = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            // The test processes of the target frameworks run at the same time: one of them checks and downloads
            // the file, the others wait and find it.
            using var fileLock = await LockAsync(path + ".lock");
            if (File.Exists(path) && Sha256Of(path) == sha256)
            {
                continue;
            }

            string download = path + ".download";
            using (var response = await http.GetAsync(
                new Uri($"https://huggingface.co/{repository}/resolve/{revision}/{file}"),
                HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                using var stream = File.Create(download);
                await response.Content.CopyToAsync(stream);
            }

            if (Sha256Of(download) != sha256)
            {
                File.Delete(download);
                throw new InvalidOperationException($"{repository}/{file} at {revision} does not have the expected SHA-256.");
            }

            File.Delete(path);
            File.Move(download, path);
        }
    }

    /// <summary>
    /// Opens a lock file without sharing it: one process, or one caller, at a time holds it, until it disposes it.
    /// </summary>
    public static async Task<FileStream> LockAsync(string path, TimeSpan? timeout = null)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (waited.Elapsed < (timeout ?? TimeSpan.FromMinutes(10)))
            {
                await Task.Delay(100);
            }
        }
    }

    private static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha256 = SHA256.Create();
        return BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
    }
}
