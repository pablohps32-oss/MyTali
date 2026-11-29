using Thalita.Core;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class HardwareSensorPresentationTests
{
    [Fact]
    public void SensorSourceLabelMatchesThePinnedPackageVersion()
    {
        Assert.Equal("LibreHardwareMonitorLib 0.9.7-pre785", LibreHardwareSensorCollector.SourceLabel);
    }

    [Fact]
    public void FilterMatchesHardwareAndSensorTypeWithoutChangingSnapshot()
    {
        HardwareSensorSnapshot snapshot = CreateSnapshot();

        IReadOnlyList<HardwareSensorReading> filtered = HardwareSensorPresentation.Filter(snapshot, "GPU", "Temperature");

        Assert.Single(filtered);
        Assert.Equal("GPU Temp", filtered[0].SensorName);
        Assert.Equal(3, snapshot.Readings.Count);
    }

    [Fact]
    public void TemperatureThresholdsAreNotPresentedAsMeasuredTemperatures()
    {
        DateTimeOffset capturedAt = DateTimeOffset.UtcNow;
        HardwareSensorSnapshot snapshot = new(capturedAt, true, "ok",
        [
            new("gpu-core", "GPU", "GpuNvidia", "GPU Core", "Temperature", 61, null, null, "°C", capturedAt, "test"),
            new("ssd-critical", "SSD", "Storage", "Critical Temperature", "Temperature", 75, null, null, "°C", capturedAt, "test"),
            new("ssd-warning", "SSD", "Storage", "Warning Temperature", "Temperature", 70, null, null, "°C", capturedAt, "test")
        ]);

        IReadOnlyList<HardwareSensorReading> all = HardwareSensorPresentation.Filter(snapshot);
        IReadOnlyList<HardwareSensorReading> temperatures = HardwareSensorPresentation.Filter(snapshot, sensorType: "Temperature");

        Assert.Equal(new[] { "GPU Core" }, all.Select(reading => reading.SensorName));
        Assert.Equal(new[] { "GPU Core" }, temperatures.Select(reading => reading.SensorName));
    }

    [Fact]
    public void MissingOrNonFiniteValueIsPresentedAsUnavailable()
    {
        Assert.Equal("Indisponível", HardwareSensorPresentation.FormatValue(null, "°C"));
        Assert.Equal("Indisponível", HardwareSensorPresentation.FormatValue(double.NaN, "%"));
        Assert.Equal("Indisponível", HardwareSensorPresentation.FormatValue(double.PositiveInfinity, "W"));
    }

    [Fact]
    public void ZeroClockSamplesKeepTheirRealSummaryAndUseANonNegativePlotAxis()
    {
        HardwareSensorGraphRange range = Assert.IsType<HardwareSensorGraphRange>(
            HardwareSensorPresentation.CreateGraphRange([0d, 0d, 0d], "Clock"));

        Assert.Equal(0d, range.DataMinimum);
        Assert.Equal(0d, range.DataMaximum);
        Assert.Equal(0d, range.AxisMinimum);
        Assert.True(range.AxisMaximum > range.AxisMinimum);
    }

    [Fact]
    public void GraphRangeSeparatesObservedBoundsFromPlotPadding()
    {
        HardwareSensorGraphRange range = Assert.IsType<HardwareSensorGraphRange>(
            HardwareSensorPresentation.CreateGraphRange([100d, 110d], "Clock"));

        Assert.Equal(100d, range.DataMinimum);
        Assert.Equal(110d, range.DataMaximum);
        Assert.True(range.AxisMinimum < range.DataMinimum);
        Assert.True(range.AxisMaximum > range.DataMaximum);
    }

    [Fact]
    public void TemperatureGraphMayRepresentNegativeValuesAndMissingValuesStayUnavailable()
    {
        HardwareSensorGraphRange range = Assert.IsType<HardwareSensorGraphRange>(
            HardwareSensorPresentation.CreateGraphRange([-5d, 5d], "Temperature"));

        Assert.True(range.AxisMinimum < 0d);
        Assert.Null(HardwareSensorPresentation.CreateGraphRange([double.NaN, double.PositiveInfinity], "Clock"));
    }

    [Fact]
    public void SensorDiagnosticsAreOptionalAndDoNotAlterReadings()
    {
        HardwareSensorSnapshot snapshot = CreateSnapshot() with
        {
            Diagnostics = ["CPU · dispositivo: atualização falhou (UnauthorizedAccessException)."]
        };

        Assert.Single(snapshot.Diagnostics);
        Assert.Equal(3, snapshot.Readings.Count);
        Assert.True(snapshot.IsAvailable);
    }

    [Fact]
    public void SensorQualityPolicyFlagsZeroCpuReadingsOnlyWhenCpuLoadConfirmsActivity()
    {
        DateTimeOffset capturedAt = DateTimeOffset.UtcNow;
        HardwareSensorReading[] readings =
        [
            new("cpu-load", "AMD Ryzen", "Cpu", "CPU Total", "Load", 8.33, null, null, "%", capturedAt, "test"),
            new("cpu-temp", "AMD Ryzen", "Cpu", "Core (Tctl/Tdie)", "Temperature", 0, null, null, "°C", capturedAt, "test"),
            new("cpu-power", "AMD Ryzen", "Cpu", "Package", "Power", 0, null, null, "W", capturedAt, "test"),
            new("cpu-effective", "AMD Ryzen", "Cpu", "Cores (Average Effective)", "Clock", 0, null, null, "MHz", capturedAt, "test"),
            new("cpu-core-effective", "AMD Ryzen", "Cpu", "Core #1 (Effective)", "Clock", 0, null, null, "MHz", capturedAt, "test"),
            new("cpu-core-load", "AMD Ryzen", "Cpu", "CPU Core #1", "Load", 3.12, null, null, "%", capturedAt, "test"),
            new("gpu-temp", "RTX", "GpuNvidia", "GPU Temp", "Temperature", 0, null, null, "°C", capturedAt, "test")
        ];

        HardwareSensorQualityEvaluation result = HardwareSensorQualityPolicy.Evaluate(readings);

        Assert.Equal(7, result.Readings.Count);
        Assert.Null(result.Readings.Single(x => x.Id == "cpu-temp").Value);
        Assert.Equal(0d, result.Readings.Single(x => x.Id == "cpu-temp").ReportedValue);
        Assert.Null(result.Readings.Single(x => x.Id == "cpu-power").Value);
        Assert.Null(result.Readings.Single(x => x.Id == "cpu-effective").Value);
        Assert.Null(result.Readings.Single(x => x.Id == "cpu-core-effective").Value);
        Assert.Contains("uso da CPU", result.Readings.Single(x => x.Id == "cpu-temp").QualityNote);
        Assert.Contains("uso da CPU", result.Readings.Single(x => x.Id == "cpu-power").QualityNote);
        Assert.Contains("uso da CPU", result.Readings.Single(x => x.Id == "cpu-effective").QualityNote);
        Assert.Contains("uso da CPU", result.Readings.Single(x => x.Id == "cpu-core-effective").QualityNote);
        Assert.Null(result.Readings.Single(x => x.Id == "gpu-temp").QualityNote);
        Assert.NotEmpty(result.Diagnostics);
    }

    [Fact]
    public void SensorQualityPolicyPreservesUncorroboratedZeroAndFlagsZeroNvmeSparePair()
    {
        DateTimeOffset capturedAt = DateTimeOffset.UtcNow;
        HardwareSensorReading[] readings =
        [
            new("cpu-temp", "AMD Ryzen", "Cpu", "Core (Tctl/Tdie)", "Temperature", 0, null, null, "°C", capturedAt, "test"),
            new("spare", "Ember SSD", "Storage", "Available Spare", "Level", 0, null, null, "%", capturedAt, "test"),
            new("spare-threshold", "Ember SSD", "Storage", "Available Spare Threshold", "Level", 0, null, null, "%", capturedAt, "test")
        ];

        HardwareSensorQualityEvaluation result = HardwareSensorQualityPolicy.Evaluate(readings);

        Assert.Null(result.Readings.Single(x => x.Id == "cpu-temp").QualityNote);
        Assert.Equal(0d, result.Readings.Single(x => x.Id == "spare").Value);
        Assert.Contains("0% de reserva", result.Readings.Single(x => x.Id == "spare").QualityNote);
        Assert.Null(result.Readings.Single(x => x.Id == "spare-threshold").QualityNote);
    }

    [Theory]
    [InlineData("Temperature", "°C")]
    [InlineData("Load", "%")]
    [InlineData("Voltage", "V")]
    [InlineData("Power", "W")]
    [InlineData("Fan", "RPM")]
    [InlineData("Unknown", "")]
    public void UnitMappingOnlyReturnsKnownUnits(string type, string expected) =>
        Assert.Equal(expected, HardwareSensorPresentation.UnitForSensorType(type));

    [Fact]
    public void UnknownSensorTypeDoesNotPretendToKnowItsUnit()
    {
        Assert.Equal("42", HardwareSensorPresentation.FormatValue(42d, string.Empty));
        Assert.Equal("Clock", HardwareSensorPresentation.SensorTypeLabel("Clock"));
    }

    private static HardwareSensorSnapshot CreateSnapshot()
    {
        DateTimeOffset capturedAt = DateTimeOffset.UtcNow;
        return new HardwareSensorSnapshot(capturedAt, true, "ok", new[]
        {
            new HardwareSensorReading("cpu-temp", "CPU", "Cpu", "CPU Package", "Temperature", 55, 45, 70, "°C", capturedAt, "test"),
            new HardwareSensorReading("gpu-temp", "GPU", "GpuNvidia", "GPU Temp", "Temperature", 60, 40, 80, "°C", capturedAt, "test"),
            new HardwareSensorReading("gpu-load", "GPU", "GpuNvidia", "GPU Load", "Load", 80, 2, 99, "%", capturedAt, "test")
        });
    }
}
