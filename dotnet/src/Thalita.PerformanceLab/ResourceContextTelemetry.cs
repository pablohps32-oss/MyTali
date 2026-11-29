using Thalita.Core;

namespace Thalita.PerformanceLab;

public sealed record GpuResourceSample(
    string DeviceName,
    double? LoadPercent,
    double? TemperatureC,
    double? ClockMHz,
    double? PowerWatts)
{
    public ulong? DedicatedVideoMemoryBytes { get; init; }
    public ulong? LocalVideoMemoryBudgetBytes { get; init; }
    public ulong? LocalVideoMemoryUsageBytes { get; init; }
    public ulong? NonLocalVideoMemoryBudgetBytes { get; init; }
    public ulong? NonLocalVideoMemoryUsageBytes { get; init; }
    public string? VideoMemoryStatus { get; init; }
}

public sealed record GpuVideoMemoryReading(
    string AdapterDescription,
    ulong? DedicatedVideoMemoryBytes,
    ulong? LocalBudgetBytes,
    ulong? LocalUsageBytes,
    ulong? NonLocalBudgetBytes,
    ulong? NonLocalUsageBytes,
    string Status);

/// <summary>One local, timestamped context sample; it does not attribute system-wide values to a game process.</summary>
public sealed record ResourceTelemetrySample(
    DateTimeOffset CapturedAtUtc,
    double? CpuBusyPercent,
    double? PhysicalMemoryUsedPercent,
    IReadOnlyList<GpuResourceSample> Gpus);

public sealed record GpuResourceSummary(
    string DeviceName,
    int LoadSampleCount,
    double? AverageLoadPercent,
    double? HighLoadSamplePercent,
    int TemperatureSampleCount,
    double? MaximumTemperatureC,
    int ClockSampleCount,
    double? AverageClockMHz,
    int PowerSampleCount,
    double? AveragePowerWatts)
{
    public double? AverageTemperatureC { get; init; }
    public int VideoMemorySampleCount { get; init; }
    public double? AverageLocalVideoMemoryBudgetUsePercent { get; init; }
    public double? HighLocalVideoMemoryBudgetSamplePercent { get; init; }
    public ulong? DedicatedVideoMemoryBytes { get; init; }
    public ulong? LastLocalVideoMemoryBudgetBytes { get; init; }
    public ulong? LastLocalVideoMemoryUsageBytes { get; init; }
    public string? VideoMemoryStatus { get; init; }
}

/// <summary>Compact, bounded summary of one-second Windows and hardware sensor samples during a capture.</summary>
public sealed record ResourceContextSummary(
    int SampleCount,
    int CpuSampleCount,
    double? AverageCpuBusyPercent,
    double? HighCpuSamplePercent,
    int MemorySampleCount,
    double? AveragePhysicalMemoryUsedPercent,
    double? HighMemorySamplePercent,
    IReadOnlyList<GpuResourceSummary> Gpus,
    string SamplingSource);

/// <summary>Maps real Windows/LHM readings and summarizes observed sample fractions without inferring causation.</summary>
public static class ResourceContextTelemetry
{
    private static readonly string[] SupportedGpuHardwareTypes = ["GpuNvidia", "GpuAmd", "GpuIntel"];

    public static ResourceTelemetrySample FromReadings(
        DateTimeOffset capturedAtUtc,
        double? cpuBusyPercent,
        double? physicalMemoryUsedPercent,
        HardwareSensorSnapshot? sensors,
        IReadOnlyList<GpuVideoMemoryReading>? videoMemory = null)
    {
        HardwareSensorReading[] readings = sensors?.Readings?.ToArray() ?? [];
        GpuResourceSample[] sensorGpus = readings
            .Where(reading => SupportedGpuHardwareTypes.Contains(reading.HardwareType, StringComparer.OrdinalIgnoreCase))
            .GroupBy(reading => reading.HardwareName, StringComparer.OrdinalIgnoreCase)
            .Select(group => new GpuResourceSample(
                group.Key,
                Select(group, "Load", ["gpu core", "gpu", "core"], 0, 100),
                Select(group, "Temperature", ["gpu core", "gpu", "core"], -40, 200),
                Select(group, "Clock", ["gpu core", "gpu", "core"], 0, 100_000),
                Select(group, "Power", ["board power", "gpu", "total"], 0, 10_000)))
            .ToArray();

        GpuVideoMemoryReading[] validVideoMemory = (videoMemory ?? Array.Empty<GpuVideoMemoryReading>())
            .Where(reading => !string.IsNullOrWhiteSpace(reading.AdapterDescription))
            .GroupBy(reading => reading.AdapterDescription.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Last())
            .ToArray();
        var gpuSamples = sensorGpus.ToDictionary(gpu => gpu.DeviceName, StringComparer.OrdinalIgnoreCase);
        foreach (GpuVideoMemoryReading reading in validVideoMemory)
        {
            // Names are joined only on an exact match. Similar model names are ambiguous and stay separate.
            string key = gpuSamples.Keys.FirstOrDefault(name => string.Equals(name.Trim(), reading.AdapterDescription.Trim(),
                StringComparison.OrdinalIgnoreCase)) ?? reading.AdapterDescription.Trim();
            GpuResourceSample basis = gpuSamples.TryGetValue(key, out GpuResourceSample? existing)
                ? existing
                : new GpuResourceSample(key, null, null, null, null);
            gpuSamples[key] = basis with
            {
                DedicatedVideoMemoryBytes = PositiveBytes(reading.DedicatedVideoMemoryBytes),
                LocalVideoMemoryBudgetBytes = PositiveBytes(reading.LocalBudgetBytes),
                LocalVideoMemoryUsageBytes = ValidBytes(reading.LocalUsageBytes),
                NonLocalVideoMemoryBudgetBytes = PositiveBytes(reading.NonLocalBudgetBytes),
                NonLocalVideoMemoryUsageBytes = ValidBytes(reading.NonLocalUsageBytes),
                VideoMemoryStatus = reading.Status
            };
        }

        return new ResourceTelemetrySample(capturedAtUtc,
            ValidPercent(cpuBusyPercent), ValidPercent(physicalMemoryUsedPercent),
            gpuSamples.Values.OrderBy(gpu => gpu.DeviceName, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public static ResourceContextSummary Summarize(IEnumerable<ResourceTelemetrySample>? source)
    {
        ResourceTelemetrySample[] samples = (source ?? Array.Empty<ResourceTelemetrySample>())
            .Take(1800)
            .ToArray();
        double[] cpu = samples.Select(sample => ValidPercent(sample.CpuBusyPercent)).Where(value => value.HasValue)
            .Select(value => value!.Value).ToArray();
        double[] memory = samples.Select(sample => ValidPercent(sample.PhysicalMemoryUsedPercent)).Where(value => value.HasValue)
            .Select(value => value!.Value).ToArray();

        GpuResourceSummary[] gpuSummaries = samples
            .SelectMany(sample => sample.Gpus ?? Array.Empty<GpuResourceSample>())
            .Where(gpu => !string.IsNullOrWhiteSpace(gpu.DeviceName))
            .GroupBy(gpu => gpu.DeviceName, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => SummarizeGpu(group.Key, group.ToArray()))
            .ToArray();

        return new ResourceContextSummary(samples.Length, cpu.Length,
            Average(cpu), FractionAbove(cpu, 85), memory.Length,
            Average(memory), FractionAbove(memory, 90), gpuSummaries,
            "Amostragem aproximada de 1 s: GetSystemTimes/GlobalMemoryStatusEx, DXGI e LibreHardwareMonitorLib; valores globais não identificam o processo medido. Orçamento DXGI é dinâmico, não equivale à VRAM física instalada.");
    }

    private static GpuResourceSummary SummarizeGpu(string name, IReadOnlyList<GpuResourceSample> samples)
    {
        double[] loads = samples.Select(sample => ValidPercent(sample.LoadPercent)).Where(value => value.HasValue)
            .Select(value => value!.Value).ToArray();
        double[] temperatures = samples.Select(sample => ValidRange(sample.TemperatureC, -40, 200)).Where(value => value.HasValue)
            .Select(value => value!.Value).ToArray();
        double[] clocks = samples.Select(sample => ValidRange(sample.ClockMHz, 0, 100_000)).Where(value => value.HasValue)
            .Select(value => value!.Value).ToArray();
        double[] powers = samples.Select(sample => ValidRange(sample.PowerWatts, 0, 10_000)).Where(value => value.HasValue)
            .Select(value => value!.Value).ToArray();
        double[] videoMemoryUse = samples.Select(VideoMemoryBudgetUsePercent).Where(value => value.HasValue)
            .Select(value => value!.Value).ToArray();
        GpuResourceSample? latestVideoMemory = samples.LastOrDefault(sample =>
            sample.LocalVideoMemoryBudgetBytes.HasValue && sample.LocalVideoMemoryUsageBytes.HasValue);
        return new GpuResourceSummary(name, loads.Length, Average(loads), FractionAbove(loads, 90),
            temperatures.Length, temperatures.Length == 0 ? null : Math.Round(temperatures.Max(), 1),
            clocks.Length, Average(clocks), powers.Length, Average(powers))
        {
            AverageTemperatureC = Average(temperatures),
            VideoMemorySampleCount = videoMemoryUse.Length,
            AverageLocalVideoMemoryBudgetUsePercent = Average(videoMemoryUse),
            HighLocalVideoMemoryBudgetSamplePercent = FractionAbove(videoMemoryUse, 95),
            DedicatedVideoMemoryBytes = samples.Select(sample => sample.DedicatedVideoMemoryBytes).LastOrDefault(value => value.HasValue),
            LastLocalVideoMemoryBudgetBytes = latestVideoMemory?.LocalVideoMemoryBudgetBytes,
            LastLocalVideoMemoryUsageBytes = latestVideoMemory?.LocalVideoMemoryUsageBytes,
            VideoMemoryStatus = latestVideoMemory?.VideoMemoryStatus
        };
    }

    private static double? VideoMemoryBudgetUsePercent(GpuResourceSample sample)
    {
        if (sample.LocalVideoMemoryBudgetBytes is not ulong budget || budget == 0 ||
            sample.LocalVideoMemoryUsageBytes is not ulong usage) return null;
        double percent = (double)usage * 100d / budget;
        return double.IsFinite(percent) && percent is >= 0 and <= 1000 ? Math.Round(percent, 1) : null;
    }

    private static double? Select(
        IEnumerable<HardwareSensorReading> source,
        string sensorType,
        IReadOnlyList<string> preferredNames,
        double minimum,
        double maximum) => source
        .Where(reading => string.Equals(reading.SensorType, sensorType, StringComparison.OrdinalIgnoreCase) &&
            (!string.Equals(sensorType, "Temperature", StringComparison.OrdinalIgnoreCase) ||
                !StorageTemperatureMatcher.IsTemperatureThresholdReading(reading)) &&
            ValidRange(reading.Value, minimum, maximum).HasValue)
        .OrderBy(reading => PreferenceRank(reading.SensorName, preferredNames))
        .ThenBy(reading => reading.SensorName, StringComparer.OrdinalIgnoreCase)
        .Select(reading => ValidRange(reading.Value, minimum, maximum))
        .FirstOrDefault();

    private static int PreferenceRank(string sensorName, IReadOnlyList<string> preferredNames)
    {
        for (int index = 0; index < preferredNames.Count; index++)
            if (sensorName.Contains(preferredNames[index], StringComparison.OrdinalIgnoreCase)) return index;
        return preferredNames.Count;
    }

    private static double? ValidPercent(double? value) => ValidRange(value, 0, 100);

    private static ulong? ValidBytes(ulong? value) => value;

    private static ulong? PositiveBytes(ulong? value) => value is > 0 ? value : null;

    private static double? ValidRange(double? value, double minimum, double maximum) =>
        value is double number && double.IsFinite(number) && number >= minimum && number <= maximum ? number : null;

    private static double? Average(IReadOnlyCollection<double> values) => values.Count == 0
        ? null
        : Math.Round(values.Average(), 1);

    private static double? FractionAbove(IReadOnlyCollection<double> values, double threshold) => values.Count == 0
        ? null
        : Math.Round(values.Count(value => value >= threshold) * 100d / values.Count, 1);
}
