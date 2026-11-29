using System.Diagnostics;
using Thalita.PerformanceLab;
using Xunit;

namespace Thalita.Tests;

public sealed class PresentMonLiveCaptureTests
{
    [Fact]
    public void LiveCaptureUsesStdoutForOneProcessAndDoesNotRequestElevation()
    {
        using var temp = new TemporaryDirectory();
        string executable = Path.Combine(temp.Path, "PresentMon console.exe");
        File.WriteAllText(executable, string.Empty);

        ProcessStartInfo startInfo = PresentMonLiveCaptureService.CreateStartInfo(Options(executable));

        Assert.Equal(Path.GetFullPath(executable), startInfo.FileName);
        Assert.False(startInfo.UseShellExecute);
        Assert.True(startInfo.RedirectStandardOutput);
        Assert.Contains("--output_stdout", startInfo.ArgumentList);
        Assert.Contains("--process_id", startInfo.ArgumentList);
        Assert.Equal("1234", startInfo.ArgumentList[startInfo.ArgumentList.IndexOf("--process_id") + 1]);
        Assert.Contains("--terminate_on_proc_exit", startInfo.ArgumentList);
        Assert.Contains("--no_track_gpu", startInfo.ArgumentList);
        Assert.DoesNotContain("--restart_as_admin", startInfo.ArgumentList);
        Assert.DoesNotContain("--output_file", startInfo.ArgumentList);
        Assert.DoesNotContain("--timed", startInfo.ArgumentList);
    }

    [Fact]
    public void LiveCaptureRejectsNonPresentMonExecutableAndInvalidProcessIdentity()
    {
        using var temp = new TemporaryDirectory();
        string executable = Path.Combine(temp.Path, "tool.exe");
        File.WriteAllText(executable, string.Empty);
        string validNameExecutable = Path.Combine(temp.Path, "PresentMon.exe");
        File.WriteAllText(validNameExecutable, string.Empty);

        Assert.Throws<ArgumentException>(() => PresentMonLiveCaptureService.Validate(Options(executable)));
        Assert.Throws<ArgumentOutOfRangeException>(() => PresentMonLiveCaptureService.Validate(Options(validNameExecutable, processId: 0)));
        Assert.Throws<ArgumentException>(() => PresentMonLiveCaptureService.Validate(Options(validNameExecutable, processName: " ")));
    }

    [Fact]
    public void LiveAccumulatorReadsModernPresentMonRowsAndComputesApproximateFps()
    {
        var accumulator = new PresentMonLiveFrameAccumulator();
        DateTimeOffset start = DateTimeOffset.Parse("2026-11-20T12:00:00Z");
        Assert.Null(accumulator.AddLine("Application,ProcessID,MsBetweenPresents", start));

        PresentMonLiveFrameMetrics? latest = null;
        for (int frame = 0; frame < 60; frame++)
        {
            DateTimeOffset capturedAt = start.AddMilliseconds(frame * (1000d / 60d));
            latest = accumulator.AddLine("\"Game, Deluxe.exe\",1234,16.6667", capturedAt);
        }

        Assert.NotNull(latest);
        Assert.Equal(60d, latest!.ApproximateFps, 1);
        Assert.Equal(16.67d, latest.LastFrameTimeMs);
        Assert.Equal(60, latest.FramesInWindow);
        Assert.Equal(latest, accumulator.GetCurrent(start.AddSeconds(1.1)));
    }

    [Fact]
    public void LiveAccumulatorSupportsSemicolonCsvAndWaitsForEnoughFrames()
    {
        var accumulator = new PresentMonLiveFrameAccumulator();
        DateTimeOffset start = DateTimeOffset.Parse("2026-11-20T12:00:00Z");

        Assert.Null(accumulator.AddLine("Application;ProcessID;FrameTime", start));
        Assert.Null(accumulator.AddLine("game.exe;1234;20", start.AddMilliseconds(20)));
        PresentMonLiveFrameMetrics? metrics = accumulator.AddLine("game.exe;1234;20", start.AddMilliseconds(40));

        Assert.NotNull(metrics);
        Assert.Equal(50d, metrics!.ApproximateFps);
        Assert.Equal(2, metrics.FramesInWindow);
    }

    [Fact]
    public void LiveAccumulatorRejectsInvalidRowsAndMarksStaleDataUnavailable()
    {
        var accumulator = new PresentMonLiveFrameAccumulator();
        DateTimeOffset start = DateTimeOffset.Parse("2026-11-20T12:00:00Z");
        accumulator.AddLine("Application,ProcessID,MsBetweenPresents", start);
        Assert.Null(accumulator.AddLine("game.exe,1234,0", start.AddMilliseconds(10)));
        Assert.Null(accumulator.AddLine("game.exe,1234,NaN", start.AddMilliseconds(20)));
        accumulator.AddLine("game.exe,1234,16.7", start.AddMilliseconds(30));
        accumulator.AddLine("game.exe,1234,16.7", start.AddMilliseconds(47));

        Assert.Null(accumulator.GetCurrent(start.AddSeconds(3)));
    }

    [Fact]
    public void FullCsvParserKeepsQuotedCommasInProcessNames()
    {
        var csv = new System.Text.StringBuilder("Application,ProcessID,MsBetweenPresents\n");
        for (int frame = 0; frame < 12; frame++)
            csv.AppendLine("\"Game, Deluxe.exe\",1234,16.6667");

        FrameRunStats result = PresentMonCsvParser.Parse(csv.ToString());

        Assert.Equal("Game, Deluxe.exe", result.ProcessName);
        Assert.Equal(60d, result.AvgFps, 1);
    }

    private static PresentMonLiveCaptureOptions Options(
        string executable,
        int processId = 1234,
        string processName = "game",
        long creationTime = 1) =>
        new(executable, processId, processName, creationTime);

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"mytali-presentmon-live-{Guid.NewGuid():N}");

        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
