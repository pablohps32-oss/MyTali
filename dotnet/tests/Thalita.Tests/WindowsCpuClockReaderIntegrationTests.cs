using Thalita.Core;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class WindowsCpuClockReaderIntegrationTests
{
    [Fact]
    [Trait("Category", "Integration")]
    public void CurrentFrequencyReaderReturnsValidDataOrAnExplicitUnavailableResult()
    {
        CpuClockLiveReading? reading = WindowsCpuClockReader.ReadCurrent();

        if (reading is null) return;
        Assert.InRange(reading.CurrentMHz, 1, 10_000);
        Assert.InRange(reading.CoreSampleCount, 1, 1024);
        Assert.True(reading.Source is "Contador de frequência do Windows" or "Windows Processor Power Information");
        Assert.NotEqual(default, reading.CapturedAtUtc);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RepeatedLiveSamplesReportTheirAvailabilityAndCaptureTimes()
    {
        var samples = new List<CpuClockLiveReading?>();
        for (int index = 0; index < 5; index++)
        {
            samples.Add(WindowsCpuClockReader.ReadCurrent());
            if (index < 4) await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        }

        CpuClockLiveReading[] available = samples.Where(sample => sample is not null).Select(sample => sample!).ToArray();
        Console.WriteLine($"CPU live clock probe: {available.Length}/5 amostras disponíveis; " +
            (available.Length == 0
                ? "frequência atual indisponível em todas as amostras."
                : string.Join(" | ", available.Select(sample => $"{sample.CapturedAtUtc.ToLocalTime():HH:mm:ss} {sample.CurrentMHz:0} MHz ({sample.CoreSampleCount} processadores lógicos; {sample.Source})"))));

        using var sensorCollector = new LibreHardwareSensorCollector();
        HardwareSensorSnapshot sensorSnapshot = sensorCollector.Read();
        HardwareSensorReading[] cpuClockSensors = sensorSnapshot.Readings
            .Where(reading => string.Equals(reading.HardwareType, "Cpu", StringComparison.OrdinalIgnoreCase) &&
                              string.Equals(reading.SensorType, "Clock", StringComparison.OrdinalIgnoreCase) &&
                              reading.Value.HasValue)
            .ToArray();
        CpuClockLiveReading? selectedSensorClock = CpuClockTelemetry.SelectCurrent(sensorSnapshot.Readings);
        Console.WriteLine($"CPU sensor clock probe: {(cpuClockSensors.Length == 0 ? "nenhum clock CPU disponível no LHM" :
            string.Join(" | ", cpuClockSensors.Select(reading => $"{reading.SensorName}={reading.Value:0} MHz")))}; selecionado: " +
            (selectedSensorClock is null ? "indisponível" : $"{selectedSensorClock.CurrentMHz:0} MHz ({selectedSensorClock.SensorName})"));

        Assert.All(available, sample =>
        {
            Assert.InRange(sample.CurrentMHz, 1, 10_000);
            Assert.InRange(sample.CoreSampleCount, 1, 1024);
            Assert.True(sample.Source is "Contador de frequência do Windows" or "Windows Processor Power Information");
        });
        Assert.True(available.Zip(available.Skip(1), (previous, next) => next.CapturedAtUtc > previous.CapturedAtUtc).All(increasing => increasing));
    }
}
