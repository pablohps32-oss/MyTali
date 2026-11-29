using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class CpuClockTelemetryTests
{
    [Fact]
    public void PrefersCurrentPackageAverageEffectiveClock()
    {
        HardwareSensorReading[] readings =
        [
            Sensor("Core #1 Clock", 4200),
            Sensor("Average Effective Clock", 3650),
            Sensor("Bus Clock", 100)
        ];

        CpuClockLiveReading? result = CpuClockTelemetry.SelectCurrent(readings);

        Assert.NotNull(result);
        Assert.Equal(3650, result.CurrentMHz);
        Assert.Equal(1, result.CoreSampleCount);
        Assert.Equal("Average Effective Clock", result.SensorName);
        Assert.Equal("test", result.Source);
    }

    [Fact]
    public void AveragesOnlyCurrentPerCoreClockReadingsWhenNoPackageAverageExists()
    {
        HardwareSensorReading[] readings =
        [
            Sensor("Core #1 Effective Clock", 3500),
            Sensor("Core #2 Effective Clock", 3700),
            Sensor("Core #3 Effective Clock", 0),
            Sensor("Core #4 Maximum Clock", 4800),
            Sensor("Bus Clock", 100),
            Sensor("GPU Core", 1900, hardwareType: "GpuNvidia")
        ];

        CpuClockLiveReading? result = CpuClockTelemetry.SelectCurrent(readings);

        Assert.NotNull(result);
        Assert.Equal(3600, result.CurrentMHz);
        Assert.Equal(2, result.CoreSampleCount);
        Assert.Equal("clock efetivo por núcleo", result.SensorName);
    }

    [Fact]
    public void SummarizesOnlyValidLiveFrequenciesFromWindowsPowerInformation()
    {
        DateTimeOffset sampledAt = DateTimeOffset.UtcNow;

        CpuClockLiveReading? result = CpuClockTelemetry.SummarizeWindowsCurrentFrequencies(
            [3600, 3900, 0, 12_000], sampledAt);

        Assert.NotNull(result);
        Assert.Equal(3750, result.CurrentMHz);
        Assert.Equal(2, result.CoreSampleCount);
        Assert.Equal("Windows Processor Power Information", result.Source);
        Assert.Equal(sampledAt, result.CapturedAtUtc);
    }

    [Fact]
    public void MissingWindowsFrequenciesRemainUnavailable()
    {
        Assert.Null(CpuClockTelemetry.SummarizeWindowsCurrentFrequencies([0, 11_000], DateTimeOffset.UtcNow));
    }

    [Fact]
    public void FreshSensorReadingIsPreferredOverTheWindowsFallback()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        HardwareSensorReading[] sensors = [Sensor("Average Effective Clock", 3650) with { CapturedAtUtc = now.AddMilliseconds(-500) }];
        CpuClockLiveReading windows = new(3400, 12, "Windows frequency", "Windows", now);

        CpuClockLiveReading? result = CpuClockTelemetry.SelectFreshCurrent(sensors, windows, now, TimeSpan.FromSeconds(2));

        Assert.NotNull(result);
        Assert.Equal(3650, result.CurrentMHz);
        Assert.Equal("test", result.Source);
    }

    [Fact]
    public void StaleSensorReadingFallsBackToFreshWindowsSample()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        HardwareSensorReading[] sensors = [Sensor("Average Effective Clock", 3650) with { CapturedAtUtc = now.AddSeconds(-5) }];
        CpuClockLiveReading windows = new(3400, 12, "Windows frequency", "Windows", now);

        CpuClockLiveReading? result = CpuClockTelemetry.SelectFreshCurrent(sensors, windows, now, TimeSpan.FromSeconds(2));

        Assert.NotNull(result);
        Assert.Equal(3400, result.CurrentMHz);
        Assert.Equal("Windows", result.Source);
    }

    [Fact]
    public void StaleOrFutureSamplesAreNotPresentedAsCurrent()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        HardwareSensorReading[] sensors = [Sensor("Core #1 Clock", 3650) with { CapturedAtUtc = now.AddSeconds(1) }];
        CpuClockLiveReading staleWindows = new(3400, 12, "Windows frequency", "Windows", now.AddSeconds(-5));

        Assert.Null(CpuClockTelemetry.SelectFreshCurrent(sensors, staleWindows, now, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void ReturnsUnavailableInsteadOfUsingStaticOrGpuClocks()
    {
        HardwareSensorReading[] readings =
        [
            Sensor("Bus Clock", 100),
            Sensor("Maximum Clock", 4200),
            Sensor("GPU Core", 1900, hardwareType: "GpuNvidia")
        ];

        Assert.Null(CpuClockTelemetry.SelectCurrent(readings));
    }

    private static HardwareSensorReading Sensor(string name, double value, string hardwareType = "Cpu") =>
        new($"{hardwareType}|{name}", "Test CPU", hardwareType, name, "Clock", value,
            null, null, "MHz", DateTimeOffset.UtcNow, "test");
}
