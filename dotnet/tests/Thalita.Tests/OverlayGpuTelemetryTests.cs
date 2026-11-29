using System.Globalization;
using Thalita.Core;
using Thalita.PerformanceLab;
using Xunit;

namespace Thalita.Tests;

public sealed class OverlayGpuTelemetryTests
{
    [Fact]
    public void MissingSnapshotOrUnsupportedGpuSensorsRemainUnavailable()
    {
        Assert.Contains("Indisponível", OverlayGpuTelemetry.Format(null), StringComparison.Ordinal);
        Assert.Contains("Indisponível", OverlayGpuTelemetry.Format(Snapshot(false)));
        Assert.Contains("Indisponível", OverlayGpuTelemetry.Format(Snapshot(true,
            Reading("CPU", "Cpu", "CPU Package", "Temperature", 58, "°C"))));
    }

    [Fact]
    public void FormatsOnlyRealFiniteGpuReadingsAndLeavesMissingMetricsUnavailable()
    {
        string summary = OverlayGpuTelemetry.Format(Snapshot(true,
            Reading("RTX 3050", "GpuNvidia", "GPU Core", "Load", 72.5, "%"),
            Reading("RTX 3050", "GpuNvidia", "GPU Core", "Temperature", 64, "°C"),
            Reading("RTX 3050", "GpuNvidia", "GPU Core", "Clock", double.NaN, "MHz"),
            Reading("RTX 3050", "GpuNvidia", "GPU Power", "Power", 110.25, "W"),
            Reading("CPU", "Cpu", "CPU Package", "Load", 50, "%")));

        Assert.Contains("RTX 3050", summary);
        Assert.Contains($"{72.5.ToString("0.#", CultureInfo.CurrentCulture)} %", summary);
        Assert.Contains("64 °C", summary);
        Assert.Contains("clock Indisponível", summary);
        Assert.Contains($"{110.25.ToString("0.#", CultureInfo.CurrentCulture)} W", summary);
        Assert.DoesNotContain("CPU", summary);
    }

    [Fact]
    public void KeepsMultipleGpuAdaptersDistinctAndHonorsDisplayLimit()
    {
        HardwareSensorSnapshot snapshot = Snapshot(true,
            Reading("GPU A", "GpuAmd", "GPU Core", "Load", 31, "%"),
            Reading("GPU B", "GpuIntel", "GPU Core", "Load", 42, "%"));

        Assert.Contains("GPU A", OverlayGpuTelemetry.Format(snapshot, maximumDevices: 1));
        Assert.Contains("+1 GPU(s)", OverlayGpuTelemetry.Format(snapshot, maximumDevices: 1));
        Assert.Contains("GPU B", OverlayGpuTelemetry.Format(snapshot, maximumDevices: 2));
    }

    [Fact]
    public void OverlayCanIncludeObservedTemperatureMaximumAndMean()
    {
        HardwareSensorReading first = Reading("RTX 3050", "GpuNvidia", "GPU Core", "Temperature", 60, "°C")
            with { CapturedAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(1) };
        HardwareSensorReading current = Reading("RTX 3050", "GpuNvidia", "GPU Core", "Temperature", 70, "°C")
            with { CapturedAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(2) };
        HardwareSensorSnapshot snapshot = Snapshot(true, current);
        TemperatureSampleSummary summary = Assert.IsType<TemperatureSampleSummary>(
            TemperatureSampleSummaryPolicy.Summarize([first.Value!.Value, current.Value!.Value]));
        var summaries = new Dictionary<string, TemperatureSampleSummary?> { [current.Id] = summary };

        string text = OverlayGpuTelemetry.FormatWithTemperatureSummaries(snapshot, summaries);

        Assert.Contains("temp 70 °C · máx 70 °C · média 65 °C (2 amostras)", text);
    }

    [Fact]
    public void OverlayTemperatureSelectionContainsOnlyRecentValidGpuTemperatureSensors()
    {
        HardwareSensorReading gpuTemperature = Reading("RTX", "GpuNvidia", "GPU Core", "Temperature", 64, "°C");
        HardwareSensorSnapshot snapshot = Snapshot(true,
            gpuTemperature,
            Reading("CPU", "Cpu", "Package", "Temperature", 80, "°C"),
            Reading("RTX", "GpuNvidia", "GPU Core", "Temperature", double.NaN, "°C"));

        HardwareSensorReading[] results = OverlayGpuTelemetry.GetTemperatureReadings(snapshot).ToArray();

        Assert.Single(results);
        Assert.Equal(gpuTemperature.Id, results[0].Id);
    }

    [Fact]
    public void OverlayIgnoresGpuTemperatureLimits()
    {
        HardwareSensorReading core = Reading("RTX", "GpuNvidia", "GPU Core", "Temperature", 64, "°C");
        HardwareSensorSnapshot snapshot = Snapshot(true,
            core,
            Reading("RTX", "GpuNvidia", "Critical Temperature", "Temperature", 95, "°C"));

        Assert.Equal(core.Id, Assert.Single(OverlayGpuTelemetry.GetTemperatureReadings(snapshot)).Id);
        Assert.Contains("64 °C", OverlayGpuTelemetry.Format(snapshot));
        Assert.DoesNotContain("95 °C", OverlayGpuTelemetry.Format(snapshot));
    }

    [Fact]
    public void RejectsUnsafeDeviceLimit()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => OverlayGpuTelemetry.Format(Snapshot(true), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => OverlayGpuTelemetry.Format(Snapshot(true), 5));
    }

    private static HardwareSensorSnapshot Snapshot(bool available, params HardwareSensorReading[] readings) =>
        new(DateTimeOffset.UtcNow, available, "test", readings);

    private static HardwareSensorReading Reading(string hardware, string type, string sensor, string sensorType,
        double? value, string unit) =>
        new($"{hardware}-{sensor}-{sensorType}", hardware, type, sensor, sensorType, value, null, null, unit,
            DateTimeOffset.UtcNow, "test");
}
