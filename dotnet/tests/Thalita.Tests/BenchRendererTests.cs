using Thalita.PerformanceLab;
using Xunit;

namespace Thalita.Tests;

public sealed class BenchRendererTests
{
    [Fact]
    public void TilesAreOrderedFromImageCenterOutward()
    {
        IReadOnlyList<RenderTile> tiles = BenchRenderer.BuildCenterOutTiles(96, 96);

        Assert.Equal(9, tiles.Count);
        Assert.Equal(new RenderTile(32, 32, 32, 32, 0), tiles[0]);
        Assert.Equal(tiles.OrderBy(x => x.DistanceFromCenterSquared).Select(x => x.DistanceFromCenterSquared),
            tiles.Select(x => x.DistanceFromCenterSquared));
    }

    [Fact]
    public async Task SmallSingleCorePassIsDeterministicAndUsesTheDeclaredScoreFormula()
    {
        var options = new CpuPathTracingOptions(CpuPathTracingMode.SingleCore, CpuPathTracingRunKind.SinglePass,
            WorkerThreads: 1, Width: 8, Height: 6, SamplesPerPixel: 2);

        CpuPathTracingResult first = await BenchRenderer.RenderAsync(options,
            cancellationToken: TestContext.Current.CancellationToken);
        CpuPathTracingResult second = await BenchRenderer.RenderAsync(options,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(first.Completed);
        Assert.False(first.Cancelled);
        Assert.Equal(8 * 6 * 2, first.SamplesProcessed);
        Assert.Equal(1, first.ActiveThreads);
        Assert.Equal(first.GrayscalePreview, second.GrayscalePreview);
        Assert.Equal(first.SamplesProcessed / first.DurationSeconds / 10_000d, first.Score!.Value, 8);
        Assert.Equal(BenchRenderer.Version, first.RendererVersion);
    }

    [Fact]
    public async Task MultiCoreModeUsesTheSelectedWorkerCount()
    {
        int workers = Math.Min(2, Math.Max(1, Environment.ProcessorCount));
        var options = new CpuPathTracingOptions(CpuPathTracingMode.MultiCore, CpuPathTracingRunKind.SinglePass,
            WorkerThreads: workers, Width: 8, Height: 6, SamplesPerPixel: 1);

        CpuPathTracingResult result = await BenchRenderer.RenderAsync(options,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Completed);
        Assert.Equal(workers, result.ActiveThreads);
        Assert.Equal(48, result.SamplesProcessed);
    }

    [Fact]
    public async Task PreCancelledRunReturnsWithoutPublishingAValidScore()
    {
        var options = new CpuPathTracingOptions(CpuPathTracingMode.SingleCore, CpuPathTracingRunKind.SinglePass,
            WorkerThreads: 1, Width: 8, Height: 6, SamplesPerPixel: 16);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();

        CpuPathTracingResult result = await BenchRenderer.RenderAsync(options, cancellationToken: cancellation.Token);

        Assert.True(result.Cancelled);
        Assert.False(result.Completed);
        Assert.Null(result.Score);
        Assert.Equal("Cancelado pelo usuário.", result.StopReason);
    }

    [Fact]
    public void EnforcesReferenceTilesSingleCoreAndTenMinuteSustainedMinimum()
    {
        Assert.Throws<ArgumentException>(() => BenchRenderer.Validate(
            new CpuPathTracingOptions(CpuPathTracingMode.SingleCore, CpuPathTracingRunKind.SinglePass, 2)));
        Assert.Throws<ArgumentOutOfRangeException>(() => BenchRenderer.Validate(
            new CpuPathTracingOptions(CpuPathTracingMode.MultiCore, CpuPathTracingRunKind.Sustained,
                1, SustainedDuration: TimeSpan.FromMinutes(2))));
        Assert.Throws<ArgumentOutOfRangeException>(() => BenchRenderer.Validate(
            new CpuPathTracingOptions(CpuPathTracingMode.SingleCore, CpuPathTracingRunKind.SinglePass,
                1, TileSize: 16)));
    }

    [Fact]
    public void ScoreRejectsInvalidRatesAndUsesSamplesPerSecondDividedByTenThousand()
    {
        Assert.Equal(12.5, BenchRenderer.ComputeScore(125_000), 8);
        Assert.Throws<ArgumentOutOfRangeException>(() => BenchRenderer.ComputeScore(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => BenchRenderer.ComputeScore(-1));
    }

    [Fact]
    public void HistoryAppendKeepsLatestHundredAndPreservesCorruptInput()
    {
        using var temp = new TemporaryDirectory();
        string historyPath = Path.Combine(temp.Path, "cpu-history.json");
        for (int index = 0; index < 102; index++)
        {
            var entry = new CpuPathTracingHistoryEntry(DateTimeOffset.UtcNow, "CPU test", 8,
                CpuPathTracingMode.MultiCore, CpuPathTracingRunKind.SinglePass, 960, 540, 1024,
                8, index + 1, 10, 1, 0.1, BenchRenderer.Version);
            Assert.True(CpuPathTracingHistoryStore.TryAppend(entry, out string? error, historyPath), error);
        }
        Assert.True(CpuPathTracingHistoryStore.TryLoad(out IReadOnlyList<CpuPathTracingHistoryEntry> saved,
            out string? loadError, historyPath), loadError);
        Assert.Equal(100, saved.Count);
        Assert.Equal(3, saved[0].SamplesProcessed);

        string corruptPath = Path.Combine(temp.Path, "corrupt.json");
        File.WriteAllText(corruptPath, "{ invalid");
        Assert.False(CpuPathTracingHistoryStore.TryLoad(out _, out _, corruptPath));
        Assert.False(CpuPathTracingHistoryStore.TryAppend(saved[^1], out _, corruptPath));
        Assert.Equal("{ invalid", File.ReadAllText(corruptPath));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private static string CreatePath()
        {
            string configuredRoot = Environment.GetEnvironmentVariable("THALITA_TEST_ROOT") ?? string.Empty;
            string root = string.IsNullOrWhiteSpace(configuredRoot)
                ? System.IO.Path.GetTempPath()
                : System.IO.Path.GetFullPath(configuredRoot);
            Directory.CreateDirectory(root);
            return System.IO.Path.Combine(root, "mytali-bench-tests-" + Guid.NewGuid().ToString("N"));
        }

        public string Path { get; } = CreatePath();
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
