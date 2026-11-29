namespace Thalita.Core;

public sealed record CpuClockLiveReading(double CurrentMHz, int CoreSampleCount, string SensorName, string Source, DateTimeOffset CapturedAtUtc);

/// <summary>Selects current CPU clock telemetry and avoids static bus/base/maximum clock labels.</summary>
public static class CpuClockTelemetry
{
    public static CpuClockLiveReading? SelectCurrent(IEnumerable<HardwareSensorReading> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        HardwareSensorReading[] cpuClocks = source
            .Where(reading => string.Equals(reading.HardwareType, "Cpu", StringComparison.OrdinalIgnoreCase) &&
                              string.Equals(reading.SensorType, "Clock", StringComparison.OrdinalIgnoreCase) &&
                              reading.Value is double value && double.IsFinite(value) && value is > 0 and <= 10_000)
            .ToArray();

        HardwareSensorReading? packageAverage = cpuClocks
            .Where(reading => reading.SensorName.Contains("Average Effective", StringComparison.OrdinalIgnoreCase) &&
                              !HasPerCoreMarker(reading.SensorName))
            .OrderByDescending(reading => reading.CapturedAtUtc)
            .FirstOrDefault();
        if (packageAverage?.Value is double average)
            return new CpuClockLiveReading(average, 1, packageAverage.SensorName, packageAverage.Source, packageAverage.CapturedAtUtc);

        HardwareSensorReading[] effectiveCoreClocks = cpuClocks
            .Where(reading => reading.SensorName.Contains("Effective", StringComparison.OrdinalIgnoreCase) &&
                              HasPerCoreMarker(reading.SensorName) &&
                              !IsStaticClockLabel(reading.SensorName))
            .ToArray();
        if (effectiveCoreClocks.Length > 0)
            return SummarizeCores(effectiveCoreClocks, "clock efetivo por núcleo");

        HardwareSensorReading[] currentCoreClocks = cpuClocks
            .Where(reading => HasPerCoreMarker(reading.SensorName) &&
                              !reading.SensorName.Contains("Effective", StringComparison.OrdinalIgnoreCase) &&
                              !IsStaticClockLabel(reading.SensorName))
            .ToArray();
        return currentCoreClocks.Length > 0 ? SummarizeCores(currentCoreClocks, "clock atual por núcleo") : null;
    }

    public static CpuClockLiveReading? SummarizeWindowsCurrentFrequencies(IEnumerable<uint> frequenciesMHz,
        DateTimeOffset capturedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(frequenciesMHz);
        uint[] valid = frequenciesMHz.Where(value => value is > 0 and <= 10_000).ToArray();
        if (valid.Length == 0) return null;
        return new CpuClockLiveReading(valid.Average(value => (double)value), valid.Length,
            "frequência atual por processador lógico", "Windows Processor Power Information", capturedAtUtc);
    }

    /// <summary>Uses a recent hardware-sensor sample when available, otherwise a recent Windows power-API sample.</summary>
    public static CpuClockLiveReading? SelectFreshCurrent(IEnumerable<HardwareSensorReading> sensorReadings,
        CpuClockLiveReading? windowsReading, DateTimeOffset nowUtc, TimeSpan maximumAge)
    {
        ArgumentNullException.ThrowIfNull(sensorReadings);
        if (maximumAge < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(maximumAge));

        CpuClockLiveReading? sensorReading = SelectCurrent(sensorReadings);
        if (IsFresh(sensorReading?.CapturedAtUtc, nowUtc, maximumAge)) return sensorReading;
        return IsFresh(windowsReading?.CapturedAtUtc, nowUtc, maximumAge) ? windowsReading : null;
    }

    private static bool IsFresh(DateTimeOffset? capturedAtUtc, DateTimeOffset nowUtc, TimeSpan maximumAge) =>
        capturedAtUtc is DateTimeOffset captured && captured <= nowUtc && nowUtc - captured <= maximumAge;

    private static CpuClockLiveReading SummarizeCores(IReadOnlyList<HardwareSensorReading> readings, string label)
    {
        double averageMHz = readings.Average(reading => reading.Value!.Value);
        DateTimeOffset capturedAtUtc = readings.Max(reading => reading.CapturedAtUtc);
        return new CpuClockLiveReading(averageMHz, readings.Count, label, readings[0].Source, capturedAtUtc);
    }

    private static bool IsStaticClockLabel(string name) =>
        name.Contains("bus", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("bclk", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("base", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("max", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("maximum", StringComparison.OrdinalIgnoreCase);

    private static bool HasPerCoreMarker(string name)
    {
        int marker = name.IndexOf("core", StringComparison.OrdinalIgnoreCase);
        if (marker < 0) return false;
        int index = marker + "core".Length;
        while (index < name.Length && (char.IsWhiteSpace(name[index]) || name[index] == '#')) index++;
        return index < name.Length && char.IsDigit(name[index]);
    }
}
