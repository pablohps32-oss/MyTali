using Thalita.PerformanceLab;
using Xunit;

namespace Thalita.Tests;

public sealed class PresentMonHistoryCsvExporterTests
{
    [Fact]
    public void ExportIncludesBothLowPercentilesAndEscapesTextFields()
    {
        var run = new FrameRunStats(
            "capture, one.csv", 10_000, 100, 120, 8.33, 10, 12, 100, 100, 99.11, 0.5, 7.2,
            DateTimeOffset.UnixEpoch, "game.exe", "Depois", "abc123");

        string csv = PresentMonHistoryCsvExporter.Serialize([run]);
        string[] lines = csv.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);

        Assert.Contains("one_percent_low_fps,point_one_percent_low_fps", lines[0]);
        Assert.Contains("\"capture, one.csv\"", lines[1]);
        Assert.Contains(",100,99.11,10,12,0.5,7.2", lines[1]);
    }

    [Theory]
    [InlineData("=HYPERLINK(\"https://example.invalid\",\"open\")")]
    [InlineData("  +SUM(1,1)")]
    [InlineData("\t@SUM(1,1)")]
    public void ExportNeutralizesSpreadsheetFormulaPrefixesInImportedText(string processName)
    {
        var run = new FrameRunStats(
            "safe.csv", 100, 1, 60, 16.67, 20, 30, 50, 45, 40, 0, null,
            DateTimeOffset.UnixEpoch, processName, "Depois", "abc123");

        string csv = PresentMonHistoryCsvExporter.Serialize([run]);
        string[] lines = csv.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);

        string expectedField = "\"'" + processName.Replace("\"", "\"\"") + "\"";
        Assert.Contains(expectedField, lines[1]);
    }
}
