using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class TrayUsagePresentationTests
{
    [Fact]
    public void FindsHighestCoreOrThreeDUsageAndIgnoresMemoryAndCpuSensors()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        HardwareSensorSnapshot snapshot = Snapshot(now,
            Reading("GpuNvidia", "GPU Core", 57),
            Reading("GpuNvidia", "GPU Memory", 98),
            Reading("GpuIntel", "3D", 72),
            Reading("Cpu", "Core 1", 100));

        Assert.Equal(72, TrayUsagePresentation.FindGpuUtilizationPercent(snapshot, now));
    }

    [Fact]
    public void ReturnsUnavailableWhenGpuUsageIsMissingInvalidOrStale()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;

        Assert.Null(TrayUsagePresentation.FindGpuUtilizationPercent(null, now));
        Assert.Null(TrayUsagePresentation.FindGpuUtilizationPercent(Snapshot(now, Reading("GpuNvidia", "GPU Memory", 90)), now));
        Assert.Null(TrayUsagePresentation.FindGpuUtilizationPercent(Snapshot(now,
            Reading("GpuNvidia", "GPU Core", double.NaN)), now));
        Assert.Null(TrayUsagePresentation.FindGpuUtilizationPercent(Snapshot(now.AddSeconds(-11),
            Reading("GpuNvidia", "GPU Core", 50)), now));
    }

    [Fact]
    public void FormatsMissingAndInvalidReadingsWithoutExceedingNotifyIconLimit()
    {
        string tooltip = TrayUsagePresentation.FormatTooltip(45.4, double.NaN, 101);

        Assert.Equal("My Tali · CPU 45% · RAM n/d · GPU n/d", tooltip);
        Assert.Equal("CPU 45% · RAM n/d · GPU n/d", TrayUsagePresentation.FormatUsageSummary(45.4, double.NaN, 101));
        Assert.True(tooltip.Length <= TrayUsagePresentation.MaximumNotifyIconTextLength);
        Assert.True(TrayUsagePresentation.FormatTooltip(null, null, null).Length <=
                    TrayUsagePresentation.MaximumNotifyIconTextLength);
    }

    private static HardwareSensorSnapshot Snapshot(DateTimeOffset capturedAtUtc, params HardwareSensorReading[] readings) =>
        new(capturedAtUtc, readings.Length > 0, "Test snapshot", readings);

    private static HardwareSensorReading Reading(string hardwareType, string name, double value) =>
        new($"{hardwareType}|{name}", "GPU", hardwareType, name, "Load", value, null, null, "%",
            DateTimeOffset.UtcNow, "test");
}
