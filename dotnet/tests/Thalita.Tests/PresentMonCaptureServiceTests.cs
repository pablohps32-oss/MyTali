using Thalita.PerformanceLab;
using Xunit;

namespace Thalita.Tests;

public sealed class PresentMonCaptureServiceTests
{
    [Fact]
    public void CaptureArgumentsKeepPathsWithSpacesAsSeparateArguments()
    {
        using var temp = new TemporaryDirectory();
        string executable = Path.Combine(temp.Path, "PresentMon console.exe");
        string output = Path.Combine(temp.Path, "capturas locais", "jogo teste.csv");
        File.WriteAllText(executable, string.Empty);

        var startInfo = PresentMonCaptureService.CreateStartInfo(new PresentMonCaptureOptions(
            executable, 1234, output, TimeSpan.FromSeconds(180)));

        Assert.Equal(Path.GetFullPath(executable), startInfo.FileName);
        Assert.False(startInfo.UseShellExecute);
        Assert.Contains("--process_id", startInfo.ArgumentList);
        Assert.Equal("1234", startInfo.ArgumentList[startInfo.ArgumentList.IndexOf("--process_id") + 1]);
        Assert.Equal(Path.GetFullPath(output), startInfo.ArgumentList[startInfo.ArgumentList.IndexOf("--output_file") + 1]);
        Assert.Equal("180", startInfo.ArgumentList[startInfo.ArgumentList.IndexOf("--timed") + 1]);
        Assert.Contains("--terminate_after_timed", startInfo.ArgumentList);
        Assert.Contains("--terminate_on_proc_exit", startInfo.ArgumentList);
        Assert.Contains("--no_console_stats", startInfo.ArgumentList);
        Assert.Contains("--session_name", startInfo.ArgumentList);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1801)]
    public void CaptureRejectsInvalidOrExcessiveDurations(int seconds)
    {
        using var temp = new TemporaryDirectory();
        string executable = Path.Combine(temp.Path, "PresentMon.exe");
        File.WriteAllText(executable, string.Empty);

        Assert.Throws<ArgumentOutOfRangeException>(() => PresentMonCaptureService.Validate(new PresentMonCaptureOptions(
            executable, 42, Path.Combine(temp.Path, "capture.csv"), TimeSpan.FromSeconds(seconds))));
    }

    [Fact]
    public void CaptureRejectsFractionalDuration()
    {
        using var temp = new TemporaryDirectory();
        string executable = Path.Combine(temp.Path, "PresentMon.exe");
        File.WriteAllText(executable, string.Empty);

        Assert.Throws<ArgumentOutOfRangeException>(() => PresentMonCaptureService.BuildArguments(new PresentMonCaptureOptions(
            executable, 42, Path.Combine(temp.Path, "capture.csv"), TimeSpan.FromMilliseconds(1500))));
    }

    [Fact]
    public void CaptureRequiresPositiveProcessIdAndCsvDestination()
    {
        using var temp = new TemporaryDirectory();
        string executable = Path.Combine(temp.Path, "PresentMon.exe");
        File.WriteAllText(executable, string.Empty);

        Assert.Throws<ArgumentOutOfRangeException>(() => PresentMonCaptureService.Validate(new PresentMonCaptureOptions(
            executable, 0, Path.Combine(temp.Path, "capture.csv"), TimeSpan.FromSeconds(60))));
        Assert.Throws<ArgumentException>(() => PresentMonCaptureService.Validate(new PresentMonCaptureOptions(
            executable, 42, Path.Combine(temp.Path, "capture.txt"), TimeSpan.FromSeconds(60))));
    }

    [Fact]
    public void CaptureRejectsExecutablesThatDoNotIdentifyAsPresentMon()
    {
        using var temp = new TemporaryDirectory();
        string executable = Path.Combine(temp.Path, "other-tool.exe");
        File.WriteAllText(executable, string.Empty);

        Assert.Throws<ArgumentException>(() => PresentMonCaptureService.Validate(new PresentMonCaptureOptions(
            executable, 42, Path.Combine(temp.Path, "capture.csv"), TimeSpan.FromSeconds(60))));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"mytali-presentmon-{Guid.NewGuid():N}");

        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
