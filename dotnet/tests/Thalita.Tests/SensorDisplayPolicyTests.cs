using Thalita.Core;
using Thalita.PerformanceLab;
using Xunit;

namespace Thalita.Tests;

public sealed class SensorDisplayPolicyTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddMinutes(10);

    [Fact]
    public void CpuPackageTemperatureRejectsMotherboardChipletAndOldSamples()
    {
        HardwareSensorReading package = Sample("Cpu", "Temperature", "Core (Tctl/Tdie)", 59, "°C");
        HardwareSensorReading motherboard = Sample("Motherboard", "Temperature", "CPU", 83, "°C");
        HardwareSensorReading chiplet = Sample("Cpu", "Temperature", "CPU CCD1 (Tdie)", 65, "°C");
        HardwareSensorReading stale = Sample("Cpu", "Temperature", "CPU (Tdie)", 75, "°C") with { CapturedAtUtc = Now.AddSeconds(-30) };

        Assert.Equal(package, SensorDisplayPolicy.SelectCpuPackageTemperature([motherboard, chiplet, stale, package], Now));
        Assert.Null(SensorDisplayPolicy.SelectCpuPackageTemperature([motherboard, chiplet, stale], Now));
    }

    [Fact]
    public void DefaultClockGraphPrefersCoreClockAndNeverSelectsBusAsCore()
    {
        HardwareSensorReading bus = Sample("Cpu", "Clock", "Bus Speed", 100, "MHz");
        HardwareSensorReading effective = Sample("Cpu", "Clock", "Average Effective Clock", 2800, "MHz");
        HardwareSensorReading actual = Sample("Cpu", "Clock", "Core #1", 4400, "MHz");

        Assert.Equal(actual.Id, SensorDisplayPolicy.SelectDefaultGraphSensor([bus, effective, actual], Now));
        Assert.Equal(effective.Id, SensorDisplayPolicy.SelectDefaultGraphSensor([bus, effective], Now));
        Assert.Null(SensorDisplayPolicy.SelectDefaultGraphSensor([bus], Now));
    }

    [Fact]
    public void UnknownAndHotSpotGpuTemperaturesCannotReplaceCore()
    {
        HardwareSensorReading vrm = Sample("GpuNvidia", "Temperature", "GPU VRM", 91, "°C");
        HardwareSensorReading hotspot = Sample("GpuNvidia", "Temperature", "GPU Hot Spot", 83, "°C");
        HardwareSensorReading core = Sample("GpuNvidia", "Temperature", "GPU Core", 61, "°C");

        Assert.False(GpuTemperatureSelector.Select([vrm, hotspot], Now).Available);
        Assert.Equal(core.Id, GpuTemperatureSelector.Select([vrm, hotspot, core], Now).SensorId);
        Assert.Equal(core.Id, Assert.Single(OverlayGpuTelemetry.GetTemperatureReadings(new(Now, true, "", [vrm, hotspot, core]))).Id);
    }

    [Fact]
    public void LiveFrameReaderRecognizesCsvAfterStartupText()
    {
        var reader = new PresentMonLiveFrameAccumulator();
        Assert.Null(reader.AddLine("PresentMon starting capture", Now));
        Assert.Null(reader.AddLine("Application,ProcessID,FrameTime", Now));
        Assert.Null(reader.AddLine("game.exe,1234,10", Now));
        PresentMonLiveFrameMetrics frames = Assert.IsType<PresentMonLiveFrameMetrics>(
            reader.AddLine("game.exe,1234,10", Now.AddMilliseconds(10)));
        Assert.Equal(100, frames.ApproximateFps);
    }

    private static HardwareSensorReading Sample(string hardwareType, string type, string name, double value, string unit) =>
        new(name, hardwareType, hardwareType, name, type, value, null, null, unit, Now, "fixture");
}
