// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

public class HuggingFaceFilesTests
{
    [Fact]
    public async Task LockAsyncWaitsUntilTheLockIsReleased()
    {
        string path = Path.Combine(Path.GetTempPath(), "dataretrieval-lock-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = await HuggingFaceFiles.LockAsync(path);
            var second = HuggingFaceFiles.LockAsync(path);
            await Task.Delay(500);
            Assert.False(second.IsCompleted);

            first.Dispose();
            using (await second)
            {
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LockAsyncStopsWaitingAfterTheTimeout()
    {
        string path = Path.Combine(Path.GetTempPath(), "dataretrieval-lock-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var first = await HuggingFaceFiles.LockAsync(path);

            await Assert.ThrowsAsync<IOException>(() => HuggingFaceFiles.LockAsync(path, TimeSpan.FromMilliseconds(300)));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
