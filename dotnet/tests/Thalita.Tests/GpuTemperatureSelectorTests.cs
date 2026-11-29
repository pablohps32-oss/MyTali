using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class GpuTemperatureSelectorTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    private static HardwareSensorReading Gpu(string sensorType, string sensorName, double? value, string hardware = "RTX 4070", string id = "")
        => new(id.Length > 0 ? id : $"GpuNvidia|{hardware}|{sensorType}|{sensorName}|0", hardware, "GpuNvidia", sensorName, sensorType,
            value, null, null, "°C", Now.AddSeconds(-1), "LibreHardwareMonitorLib test");

    [Fact]
    public void MemoryJunctionIsNotReportedAsGpuTemperature()
    {
        var readings = new[]
        {
            Gpu("Temperature", "GPU Core", 58),
            Gpu("Temperature", "GPU Memory Junction", 87)
        };

        GpuTemperatureSelection sel = GpuTemperatureSelector.Select(readings, Now);

        Assert.True(sel.Available);
        Assert.Equal(58, sel.TemperatureC);
        Assert.Equal(GpuTemperatureSensorKind.Core, sel.Kind);
        Assert.NotNull(sel.MemoryJunction);
        Assert.Equal(87, sel.MemoryJunction!.TemperatureC);
        Assert.Equal(GpuTemperatureSensorKind.MemoryJunction, sel.MemoryJunction.Kind);
        // headline temp is core, not memory junction
        Assert.Equal(58, sel.TemperatureC);
    }

    [Fact]
    public void HotSpotIsSeparateAndNotHeadlineTemperature()
    {
        var readings = new[]
        {
            Gpu("Temperature", "GPU Core", 60),
            Gpu("Temperature", "GPU Hot Spot", 78)
        };

        GpuTemperatureSelection sel = GpuTemperatureSelector.Select(readings, Now);

        Assert.Equal(60, sel.TemperatureC);
        Assert.NotNull(sel.HotSpot);
        Assert.Equal(78, sel.HotSpot!.TemperatureC);
        Assert.Equal(GpuTemperatureSensorKind.HotSpot, sel.HotSpot.Kind);
    }

    [Fact]
    public void WhenOnlyMemoryJunctionExistsTemperatureIsUnavailableNotZero()
    {
        var readings = new[] { Gpu("Temperature", "GPU Memory Junction", 90) };

        GpuTemperatureSelection sel = GpuTemperatureSelector.Select(readings, Now);

        Assert.False(sel.Available);
        Assert.Null(sel.TemperatureC);
        Assert.NotEqual(0, sel.TemperatureC);
        Assert.Equal(GpuTemperatureSensorKind.MemoryJunction, sel.MemoryJunction?.Kind);
    }

    [Fact]
    public void ThresholdReadingsAreNotCurrentTemperature()
    {
        var readings = new[]
        {
            Gpu("Temperature", "GPU Core", 55),
            Gpu("Temperature", "GPU Core Critical", 105)
        };

        GpuTemperatureSelection sel = GpuTemperatureSelector.Select(readings, Now);

        Assert.Equal(55, sel.TemperatureC);
        Assert.Equal(GpuTemperatureSensorKind.Threshold, GpuTemperatureSelector.Classify(readings[1]));
    }

    [Fact]
    public void UnitIsCelsiusAndSourceAndAgeAreExposed()
    {
        var readings = new[] { Gpu("Temperature", "GPU Core", 61) };

        GpuTemperatureSelection sel = GpuTemperatureSelector.Select(readings, Now);

        Assert.Equal("°C", sel.Unit);
        Assert.False(string.IsNullOrWhiteSpace(sel.Source));
        Assert.NotNull(sel.CapturedAtUtc);
        Assert.Equal(1, sel.AgeSeconds);
    }

    [Fact]
    public void StaleReadingIsMarkedUnavailableNotShownAsCurrent()
    {
        var readings = new[] { Gpu("Temperature", "GPU Core", 61) };

        GpuTemperatureSelection sel = GpuTemperatureSelector.Select(readings, Now.AddSeconds(60), maximumAge: TimeSpan.FromSeconds(15));

        Assert.False(sel.Available);
        Assert.Null(sel.TemperatureC);
    }

    [Fact]
    public void UserCanPinASpecificSensor()
    {
        var a = Gpu("Temperature", "GPU Core", 50, id: "sensor-a");
        var b = Gpu("Temperature", "GPU Core", 64, id: "sensor-b");
        var readings = new[] { a, b };

        GpuTemperatureSelection pinned = GpuTemperatureSelector.Select(readings, Now, preferredSensorId: "sensor-b");

        Assert.True(pinned.Available);
        Assert.Equal("sensor-b", pinned.SensorId);
        Assert.Equal(64, pinned.TemperatureC);
    }

    [Fact]
    public void PrefersCoreOverGpuNamedSensors()
    {
        var readings = new[]
        {
            Gpu("Temperature", "GPU", 70),
            Gpu("Temperature", "GPU Core", 59)
        };

        GpuTemperatureSelection sel = GpuTemperatureSelector.Select(readings, Now);

        Assert.Equal(59, sel.TemperatureC);
    }

    [Fact]
    public void InvalidValuesAreUnavailableNotZero()
    {
        var readings = new[] { Gpu("Temperature", "GPU Core", double.NaN) };

        GpuTemperatureSelection sel = GpuTemperatureSelector.Select(readings, Now);

        Assert.False(sel.Available);
        Assert.Null(sel.TemperatureC);
    }

    [Fact]
    public void NonGpuTemperatureIsIgnored()
    {
        var cpu = new HardwareSensorReading("c", "CPU", "Cpu", "CPU Package", "Temperature", 45, null, null, "°C", Now, "test");
        var readings = new[] { cpu };

        GpuTemperatureSelection sel = GpuTemperatureSelector.Select(readings, Now);

        Assert.False(sel.Available);
        Assert.Equal(GpuTemperatureSensorKind.NonGpu, GpuTemperatureSelector.Classify(cpu));
    }

    [Fact]
    public void ReducedSmoothingWindowIsSmall()
    {
        Assert.True(GpuTemperatureSelector.RecommendedSampleWindow <= 5);
    }
}
