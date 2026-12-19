// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace CommunityToolkit.DataRetrieval.OnnxReranker.UnitTests;

public class CrossEncoderRerankerTests(RerankerModel model)
{
    private const string Query = "How do I reset my password?";
    private const string Answer = "To reset your password, open Settings, choose Security and select Reset password.";

    private CrossEncoderReranker CreateReranker(int batchSize = 1)
        => new(new CrossEncoderRerankerOptions { ModelPath = model.ModelPath, TokenizerPath = model.TokenizerPath, BatchSize = batchSize });

    private static List<RetrievalChunk> Chunks() =>
    [
        new("The cafeteria opens at 8 am and closes at 3 pm.", 0.9),
        new(Answer, 0.5),
        new("Invoices are sent by email at the end of every month.", 0.7),
    ];

    [Fact]
    public async Task RanksTheRelevantPassageFirst()
    {
        using var reranker = CreateReranker();

        var reranked = await reranker.RerankAsync(Query, Chunks());

        Assert.Equal(Answer, reranked[0].Content);
    }

    [Fact]
    public async Task ScoresAPassageTheSameWayWhateverTheOtherPassages()
    {
        using var reranker = CreateReranker();

        var alone = (await reranker.RerankAsync(Query, [new RetrievalChunk(Answer, 0.5)]))[0].RerankScore;
        var withOthers = (await reranker.RerankAsync(Query, Chunks())).Single(c => c.Content == Answer).RerankScore;

        Assert.Equal(alone, withOthers);
    }

    [Fact]
    public async Task KeepsTheSearchScoreAndSetsTheRerankScore()
    {
        using var reranker = CreateReranker();
        var chunks = Chunks();

        var reranked = await reranker.RerankAsync(Query, chunks);

        Assert.Equal([0.9, 0.5, 0.7], chunks.Select(c => c.Score));
        Assert.All(reranked, c => Assert.InRange(c.RerankScore!.Value, 0, 1));
        Assert.Equal(reranked.Select(c => c.RerankScore).OrderByDescending(score => score), reranked.Select(c => c.RerankScore));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task GivesEachPassageItsOwnScoreInBatches(int batchSize)
    {
        using var reranker = CreateReranker(batchSize);

        var reranked = await reranker.RerankAsync(Query, Chunks());

        Assert.Equal(Answer, reranked[0].Content);
        Assert.All(reranked, c => Assert.InRange(c.RerankScore!.Value, 0, 1));
    }

    [Fact]
    public async Task ScoresWhileTheGarbageCollectorRuns()
    {
        // Collections of the young generation while the model runs, to find what ONNX Runtime still uses during a run
        // but nothing keeps alive; a passage of the most tokens the model reads, so that each run lasts long enough.
        string passage = string.Join(" ", Enumerable.Repeat(Answer, 40));
        using var reranker = CreateReranker();
        double expected = (await reranker.RerankAsync(Query, [new RetrievalChunk(passage, 0.5)]))[0].RerankScore!.Value;

        using var stop = new CancellationTokenSource();
        var collector = new Thread(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                GC.Collect(0);
                GC.WaitForPendingFinalizers();
            }
        })
        { IsBackground = true };
        collector.Start();
        try
        {
            var scores = await Task.WhenAll(Enumerable.Range(0, 200).Select(async _ =>
                (await reranker.RerankAsync(Query, [new RetrievalChunk(passage, 0.5)]))[0].RerankScore!.Value));

            Assert.All(scores, score => Assert.Equal(expected, score));
        }
        finally
        {
            stop.Cancel();
            collector.Join();
        }
    }

    [Fact]
    public async Task ScoresTheSameWhenTheFirstCallsComeTogether()
    {
        // The first calls find the model not loaded yet: one loads it, the others wait for it.
        using var loaded = CreateReranker();
        double expected = (await loaded.RerankAsync(Query, [new RetrievalChunk(Answer, 0.5)]))[0].RerankScore!.Value;
        using var reranker = CreateReranker();

        var scores = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
            (await reranker.RerankAsync(Query, [new RetrievalChunk(Answer, 0.5)]))[0].RerankScore!.Value)));

        Assert.All(scores, score => Assert.Equal(expected, score));
    }

    // The tests reference the CPU build of ONNX Runtime, which has no CUDA execution provider.
    [Fact]
    public async Task RunsOnTheCpuWhenTheGpuCannotBeUsedAndFallbackToCpuIsOn()
    {
        using var cpu = CreateReranker();
        using var gpu = new CrossEncoderReranker(new CrossEncoderRerankerOptions
        {
            ModelPath = model.ModelPath,
            TokenizerPath = model.TokenizerPath,
            GpuDeviceId = 0,
            FallbackToCpu = true,
        });

        var expected = await cpu.RerankAsync(Query, Chunks());
        var reranked = await gpu.RerankAsync(Query, Chunks());

        Assert.Equal(expected.Select(c => (c.Content, c.RerankScore)), reranked.Select(c => (c.Content, c.RerankScore)));
    }

    [Fact]
    public async Task ThrowsWhenTheGpuCannotBeUsedAndFallbackToCpuIsOff()
    {
        using var gpu = new CrossEncoderReranker(new CrossEncoderRerankerOptions
        {
            ModelPath = model.ModelPath,
            TokenizerPath = model.TokenizerPath,
            GpuDeviceId = 0,
        });

        // The CPU build has no CUDA entry point; a CUDA build on a machine without CUDA fails in ONNX Runtime.
        var error = await Assert.ThrowsAnyAsync<Exception>(() => gpu.RerankAsync(Query, Chunks()));
        Assert.True(error is EntryPointNotFoundException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException, error.ToString());
    }

    [Fact]
    public void RequiresABatchSizeOfAtLeastOne()
    {
        Assert.Throws<ArgumentException>(() => CreateReranker(batchSize: 0));
    }

    [Fact]
    public async Task GivesTheRawLogitsWithoutTheSigmoid()
    {
        using var withSigmoid = CreateReranker();
        using var raw = new CrossEncoderReranker(new CrossEncoderRerankerOptions
        {
            ModelPath = model.ModelPath,
            TokenizerPath = model.TokenizerPath,
            ApplySigmoid = false,
        });

        var probabilities = await withSigmoid.RerankAsync(Query, Chunks());
        var logits = await raw.RerankAsync(Query, Chunks());

        Assert.Equal(probabilities.Select(c => c.Content), logits.Select(c => c.Content));
        Assert.Contains(logits, c => c.RerankScore < 0);
        for (int i = 0; i < logits.Count; i++)
        {
            Assert.Equal(probabilities[i].RerankScore!.Value, 1 / (1 + Math.Exp(-logits[i].RerankScore!.Value)), 5);
        }
    }
}
