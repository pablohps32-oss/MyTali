using Thalita.Core;
using Thalita.PerformanceLab;
using Xunit;

namespace Thalita.Tests;

public sealed class ResourceContextTelemetryTests
{
    [Fact]
    public void MapsOnlySupportedFiniteGpuSensorsAndSummarizesObservedHighSampleFractions()
    {
        ResourceTelemetrySample first = ResourceContextTelemetry.FromReadings(DateTimeOffset.UnixEpoch,
            80, 80, CreateSensors(load: 90, temperature: 72, clock: 1800, power: 120));
        ResourceTelemetrySample second = ResourceContextTelemetry.FromReadings(DateTimeOffset.UnixEpoch.AddSeconds(1),
            90, 95, CreateSensors(load: 95, temperature: 81, clock: 1900, power: 150));
        ResourceTelemetrySample third = ResourceContextTelemetry.FromReadings(DateTimeOffset.UnixEpoch.AddSeconds(2),
            null, 100, CreateSensors(load: double.NaN, temperature: 85, clock: -1, power: double.PositiveInfinity));

        ResourceContextSummary summary = ResourceContextTelemetry.Summarize([first, second, third]);

        Assert.Equal(3, summary.SampleCount);
        Assert.Equal(2, summary.CpuSampleCount);
        Assert.Equal(85, summary.AverageCpuBusyPercent);
        Assert.Equal(50, summary.HighCpuSamplePercent);
        Assert.Equal(3, summary.MemorySampleCount);
        Assert.Equal(91.7, summary.AveragePhysicalMemoryUsedPercent);
        Assert.Equal(66.7, summary.HighMemorySamplePercent);
        GpuResourceSummary gpu = Assert.Single(summary.Gpus);
        Assert.Equal("NVIDIA GeForce Example", gpu.DeviceName);
        Assert.Equal(2, gpu.LoadSampleCount);
        Assert.Equal(92.5, gpu.AverageLoadPercent);
        Assert.Equal(100, gpu.HighLoadSamplePercent);
        Assert.Equal(85, gpu.MaximumTemperatureC);
        Assert.Equal(79.3, gpu.AverageTemperatureC);
        Assert.Equal(2, gpu.ClockSampleCount);
        Assert.Equal(1850, gpu.AverageClockMHz);
        Assert.Equal(2, gpu.PowerSampleCount);
        Assert.Equal(135, gpu.AveragePowerWatts);
        Assert.Contains("não identificam o processo", summary.SamplingSource, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MissingMetricsRemainUnavailableAndDoNotCreateZeroReadings()
    {
        ResourceContextSummary summary = ResourceContextTelemetry.Summarize(
        [
            new ResourceTelemetrySample(DateTimeOffset.UnixEpoch, double.NaN, -2, [])
        ]);

        Assert.Equal(1, summary.SampleCount);
        Assert.Equal(0, summary.CpuSampleCount);
        Assert.Null(summary.AverageCpuBusyPercent);
        Assert.Null(summary.HighCpuSamplePercent);
        Assert.Equal(0, summary.MemorySampleCount);
        Assert.Null(summary.AveragePhysicalMemoryUsedPercent);
        Assert.Empty(summary.Gpus);
    }

    [Fact]
    public void GpuTemperatureContextIgnoresCriticalLimitSensors()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        HardwareSensorSnapshot snapshot = new(now, true, "test", new HardwareSensorReading[]
        {
            new("gpu-core", "NVIDIA GeForce Example", "GpuNvidia", "GPU Core", "Temperature", 62, null, null, "°C", now, "test"),
            new("gpu-limit", "NVIDIA GeForce Example", "GpuNvidia", "Critical Temperature", "Temperature", 95, null, null, "°C", now, "test")
        });

        ResourceTelemetrySample sample = ResourceContextTelemetry.FromReadings(now, null, null, snapshot);

        Assert.Equal(62, Assert.Single(sample.Gpus).TemperatureC);
    }

    [Fact]
    public void SummaryCapsInputAtThirtyMinutesOfOneSecondSamples()
    {
        ResourceTelemetrySample[] samples = Enumerable.Range(0, 1801)
            .Select(index => new ResourceTelemetrySample(DateTimeOffset.UnixEpoch.AddSeconds(index), 10, 20, []))
            .ToArray();

        ResourceContextSummary summary = ResourceContextTelemetry.Summarize(samples);

        Assert.Equal(1800, summary.SampleCount);
        Assert.Equal(10, summary.AverageCpuBusyPercent);
    }

    [Fact]
    public void DxgiVideoMemoryIsReportedAsDynamicBudgetContextNotPhysicalCapacity()
    {
        ResourceTelemetrySample sample = ResourceContextTelemetry.FromReadings(
            DateTimeOffset.UnixEpoch, null, null, null,
            [new GpuVideoMemoryReading("Example GPU", 8UL * 1024 * 1024 * 1024,
                6UL * 1024 * 1024 * 1024, 5UL * 1024 * 1024 * 1024,
                4UL * 1024 * 1024 * 1024, 512UL * 1024 * 1024, "OK")]);

        ResourceContextSummary summary = ResourceContextTelemetry.Summarize([sample]);
        GpuResourceSummary gpu = Assert.Single(summary.Gpus);

        Assert.Equal(8UL * 1024 * 1024 * 1024, gpu.DedicatedVideoMemoryBytes);
        Assert.Equal(6UL * 1024 * 1024 * 1024, gpu.LastLocalVideoMemoryBudgetBytes);
        Assert.Equal(5UL * 1024 * 1024 * 1024, gpu.LastLocalVideoMemoryUsageBytes);
        Assert.Equal(83.3, gpu.AverageLocalVideoMemoryBudgetUsePercent);
        Assert.Equal(0, gpu.HighLocalVideoMemoryBudgetSamplePercent);
        Assert.Contains("dinâmico", summary.SamplingSource, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void VideoMemoryAboveDynamicBudgetIsRetainedAndCountedAsHighSample()
    {
        ResourceTelemetrySample sample = ResourceContextTelemetry.FromReadings(
            DateTimeOffset.UnixEpoch, null, null, null,
            [new GpuVideoMemoryReading("Example GPU", 8UL * 1024 * 1024 * 1024,
                4UL * 1024 * 1024 * 1024, 5UL * 1024 * 1024 * 1024,
                null, null, "OK")]);

        GpuResourceSummary gpu = Assert.Single(ResourceContextTelemetry.Summarize([sample]).Gpus);

        Assert.Equal(125, gpu.AverageLocalVideoMemoryBudgetUsePercent);
        Assert.Equal(100, gpu.HighLocalVideoMemoryBudgetSamplePercent);
    }

    [Fact]
    public void ZeroVideoMemoryUsageIsAValidReadingWhenBudgetIsKnown()
    {
        ResourceTelemetrySample sample = ResourceContextTelemetry.FromReadings(
            DateTimeOffset.UnixEpoch, null, null, null,
            [new GpuVideoMemoryReading("Example GPU", 8UL * 1024 * 1024 * 1024,
                4UL * 1024 * 1024 * 1024, 0, null, null, "OK")]);

        GpuResourceSummary gpu = Assert.Single(ResourceContextTelemetry.Summarize([sample]).Gpus);

        Assert.Equal(1, gpu.VideoMemorySampleCount);
        Assert.Equal(0d, gpu.AverageLocalVideoMemoryBudgetUsePercent);
        Assert.Equal(0UL, gpu.LastLocalVideoMemoryUsageBytes);
    }

    private static HardwareSensorSnapshot CreateSensors(double load, double temperature, double clock, double power) =>
        new(DateTimeOffset.UnixEpoch, true, "sample", new HardwareSensorReading[]
        {
            new("gpu-load", "NVIDIA GeForce Example", "GpuNvidia", "GPU Core", "Load", load, null, null, "%", DateTimeOffset.UnixEpoch, "test"),
            new("gpu-temp", "NVIDIA GeForce Example", "GpuNvidia", "GPU Core", "Temperature", temperature, null, null, "°C", DateTimeOffset.UnixEpoch, "test"),
            new("gpu-clock", "NVIDIA GeForce Example", "GpuNvidia", "GPU Core", "Clock", clock, null, null, "MHz", DateTimeOffset.UnixEpoch, "test"),
            new("gpu-power", "NVIDIA GeForce Example", "GpuNvidia", "Board Power", "Power", power, null, null, "W", DateTimeOffset.UnixEpoch, "test"),
            new("cpu-load", "AMD Ryzen CPU", "Cpu", "CPU Total", "Load", 100, null, null, "%", DateTimeOffset.UnixEpoch, "test")
        });
}
