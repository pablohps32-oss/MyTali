using Thalita.Core;
using Thalita.PerformanceLab;
using Xunit;

namespace Thalita.Tests;

public sealed class GpuStressPolicyTests
{
    [Theory]
    [InlineData(GpuStressPreset.Normal, 1, 6_000, 32, 1)]
    [InlineData(GpuStressPreset.High, 3, 18_000, 96, 2)]
    [InlineData(GpuStressPreset.Extreme, 6, 36_000, 192, 4)]
    public void PresetsMapToDeterministicWorkloads(GpuStressPreset preset, int layers, int hairs, int shaderOps, int overdraw)
    {
        Assert.Equal(new GpuStressProfile(layers, hairs, shaderOps, overdraw), GpuStressPolicy.ProfileFor(preset));
    }

    [Fact]
    public void ValidationRejectsUnsupportedMsaaAndUnsafeOrUnboundedValues()
    {
        var options = new GpuStressOptions(GpuStressResolution.P1440, 8, GpuStressPreset.Extreme,
            TimeSpan.FromMinutes(31), 95);

        IReadOnlyList<string> errors = GpuStressPolicy.Validate(options, new HashSet<int> { 1, 4 });

        Assert.Equal(3, errors.Count);
        Assert.Contains(errors, x => x.Contains("não é suportado", StringComparison.Ordinal));
        Assert.Contains(errors, x => x.Contains("30 minutos", StringComparison.Ordinal));
        Assert.Contains(errors, x => x.Contains("65 °C e 90 °C", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidationAcceptsSupportedConfiguration()
    {
        var options = new GpuStressOptions(GpuStressResolution.P1080, 4, GpuStressPreset.High,
            TimeSpan.FromMinutes(3), 85);

        Assert.Empty(GpuStressPolicy.Validate(options, new HashSet<int> { 1, 4 }));
    }

    [Fact]
    public void ThermalWatchdogStopsAtLimitAndWhenTemperatureReadingsDisappear()
    {
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        var options = new GpuStressOptions(GpuStressResolution.P720, 1, GpuStressPreset.Normal,
            TimeSpan.FromMinutes(1), 85);
        var watchdog = new GpuStressWatchdog(options, start, TimeSpan.FromSeconds(2));

        Assert.Equal(GpuStressStopReason.Running, watchdog.Evaluate(start.AddSeconds(1), Snapshot(84), false, false));
        Assert.Equal(GpuStressStopReason.TemperatureLimit, watchdog.Evaluate(start.AddSeconds(2), Snapshot(85), false, false));
        Assert.Equal(GpuStressStopReason.TemperatureSensorLost, watchdog.Evaluate(start.AddSeconds(4), null, false, false));
    }

    [Fact]
    public void WatchdogHonorsUserCancelDeviceFailureAndDuration()
    {
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        var options = new GpuStressOptions(GpuStressResolution.Fullscreen, 1, GpuStressPreset.Normal,
            TimeSpan.FromSeconds(10), 85);
        var watchdog = new GpuStressWatchdog(options, start);

        Assert.Equal(GpuStressStopReason.Cancelled, watchdog.Evaluate(start, Snapshot(40), true, false));
        Assert.Equal(GpuStressStopReason.DeviceFailure, watchdog.Evaluate(start, Snapshot(40), false, true));
        Assert.Equal(GpuStressStopReason.Completed, watchdog.Evaluate(start.AddSeconds(10), Snapshot(40), false, false));
    }

    [Fact]
    public void MaximumTemperatureRequiresFreshGpuSensorAndIgnoresOtherComponents()
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch.AddSeconds(10);
        var snapshot = new HardwareSensorSnapshot(now, true, "ok", new[]
        {
            Reading("Cpu", "Temperature", 100, now),
            Reading("GpuNvidia", "Temperature", 60, now),
            Reading("GpuNvidia", "Temperature", 72, now),
            Reading("GpuNvidia", "Load", 98, now)
        });

        Assert.Equal(72, GpuStressPolicy.MaximumGpuTemperature(snapshot, now));
        Assert.Null(GpuStressPolicy.MaximumGpuTemperature(snapshot, now.AddSeconds(4)));
    }

    [Fact]
    public void MaximumGpuTemperatureIgnoresCriticalLimitReadings()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        HardwareSensorSnapshot snapshot = new(now, true, "ok",
        [
            new("gpu-core", "GPU", "GpuNvidia", "GPU Core", "Temperature", 64, null, null, "°C", now, "test"),
            new("gpu-limit", "GPU", "GpuNvidia", "Critical Temperature", "Temperature", 95, null, null, "°C", now, "test")
        ]);

        Assert.Equal(64, GpuStressPolicy.MaximumGpuTemperature(snapshot, now));
    }

    private static HardwareSensorSnapshot Snapshot(double temperature)
    {
        DateTimeOffset captured = DateTimeOffset.UnixEpoch;
        return new HardwareSensorSnapshot(captured, true, "ok", new[]
        {
            Reading("GpuAmd", "Temperature", temperature, captured)
        });
    }

    private static HardwareSensorReading Reading(string hardwareType, string sensorType, double value, DateTimeOffset captured) =>
        new($"{hardwareType}|{sensorType}", "Test GPU", hardwareType, sensorType, sensorType,
            value, null, null, "°C", captured, "test source");
}
