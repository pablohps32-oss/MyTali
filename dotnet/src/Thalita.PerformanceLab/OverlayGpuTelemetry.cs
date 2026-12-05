using System.Globalization;
using Thalita.Core;

namespace Thalita.PerformanceLab;

/// <summary>Formats only real GPU sensor readings for the passive overlay.</summary>
public static class OverlayGpuTelemetry
{
    private static readonly string[] SupportedGpuTypes = ["GpuNvidia", "GpuAmd", "GpuIntel"];

    public static string Format(HardwareSensorSnapshot? snapshot, int maximumDevices = 2)
        => FormatCore(snapshot, null, maximumDevices);

    public static string FormatWithTemperatureSummaries(
        HardwareSensorSnapshot? snapshot,
        IReadOnlyDictionary<string, TemperatureSampleSummary?>? summariesBySensorId,
        int maximumDevices = 2) => FormatCore(snapshot, summariesBySensorId, maximumDevices);

    public static IReadOnlyList<HardwareSensorReading> GetTemperatureReadings(
        HardwareSensorSnapshot? snapshot, int maximumDevices = 2)
    {
        if (maximumDevices is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(maximumDevices));
        if (snapshot is null || !snapshot.IsAvailable) return [];

        return snapshot.Readings
            .Where(reading => SupportedGpuTypes.Contains(reading.HardwareType, StringComparer.OrdinalIgnoreCase))
            .GroupBy(reading => reading.HardwareName, StringComparer.OrdinalIgnoreCase)
            .Select(group => CreateReading(group.Key, group.ToArray(), null).Temperature)
            .Where(reading => reading?.Value is double value && TemperatureSampleSummaryPolicy.IsValid(value))
            .Take(maximumDevices)
            .Select(reading => reading!)
            .ToArray();
    }

    private static string FormatCore(HardwareSensorSnapshot? snapshot,
        IReadOnlyDictionary<string, TemperatureSampleSummary?>? summariesBySensorId, int maximumDevices)
    {
        if (maximumDevices is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(maximumDevices));

        if (snapshot is null || !snapshot.IsAvailable)
            return "GPU: Indisponível (sem leitura de sensor confirmada).";

        var gpus = snapshot.Readings
            .Where(reading => SupportedGpuTypes.Contains(reading.HardwareType, StringComparer.OrdinalIgnoreCase))
            .GroupBy(reading => reading.HardwareName, StringComparer.OrdinalIgnoreCase)
            .Select(group => CreateReading(group.Key, group.ToArray(), summariesBySensorId))
            .Where(reading => reading.HasAnyValue)
            .Take(maximumDevices)
            .ToArray();

        if (gpus.Length == 0)
            return "GPU: Indisponível (o hardware não forneceu sensores utilizáveis).";

        string summary = string.Join("  |  ", gpus.Select(FormatDevice));
        int omitted = snapshot.Readings
            .Where(reading => SupportedGpuTypes.Contains(reading.HardwareType, StringComparer.OrdinalIgnoreCase))
            .Select(reading => reading.HardwareName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count() - gpus.Length;
        return omitted > 0 ? $"{summary}  |  +{omitted} GPU(s)" : summary;
    }

    private static GpuReading CreateReading(string name, IReadOnlyList<HardwareSensorReading> readings,
        IReadOnlyDictionary<string, TemperatureSampleSummary?>? summariesBySensorId)
    {
        // Headline GPU temperature = GPU core; never memory-junction/VRAM or hot-spot; unavailable stays unavailable.
        HardwareSensorReading? temperature = SelectValue(readings, "Temperature", ["gpu core", "core", "gpu", "edge"]);
        TemperatureSampleSummary? summary = temperature is not null && summariesBySensorId is not null
            ? summariesBySensorId.GetValueOrDefault(temperature.Id)
            : null;
        return new GpuReading(name,
            SelectValue(readings, "Load", ["gpu core", "gpu", "core"]),
            temperature,
            summary,
            SelectValue(readings, "Clock", ["gpu core", "gpu", "core"]),
            SelectValue(readings, "Power", ["board power", "gpu", "total"]));
    }

    private static HardwareSensorReading? SelectValue(
        IReadOnlyList<HardwareSensorReading> readings,
        string sensorType,
        IReadOnlyList<string> preferredNames) => readings
        .Where(reading => string.Equals(reading.SensorType, sensorType, StringComparison.OrdinalIgnoreCase)
            && (!string.Equals(sensorType, "Temperature", StringComparison.OrdinalIgnoreCase)
                // Never present VRAM/memory-junction, hot-spot, or threshold readings as headline GPU temperature.
                || !GpuTemperatureSelector.IsExcludedFromGpuTemperature(reading))
            && reading.Value is double value && double.IsFinite(value)
            && (!string.Equals(sensorType, "Temperature", StringComparison.OrdinalIgnoreCase) ||
                (reading.Unit == "°C" && TemperatureSampleSummaryPolicy.IsValid(value))))
        .OrderBy(reading => PreferenceRank(reading.SensorName, preferredNames))
        .ThenBy(reading => reading.SensorName, StringComparer.OrdinalIgnoreCase)
        .FirstOrDefault();

    private static int PreferenceRank(string sensorName, IReadOnlyList<string> preferredNames)
    {
        for (int index = 0; index < preferredNames.Count; index++)
        {
            if (sensorName.Contains(preferredNames[index], StringComparison.OrdinalIgnoreCase))
                return index;
        }
        return preferredNames.Count;
    }

    private static string FormatDevice(GpuReading reading)
    {
        string name = reading.Name.Length > 28 ? reading.Name[..25] + "…" : reading.Name;
        string temperature = reading.Temperature?.Value is double current && double.IsFinite(current)
            ? reading.TemperatureSummary is TemperatureSampleSummary summary
                ? $"temp {Format(reading.Temperature, "°C")} · máx {summary.MaximumC:0.#} °C · média {summary.AverageC:0.#} °C ({TemperatureSampleSummaryPolicy.FormatSampleCount(summary.SampleCount)})"
                : $"temp {Format(reading.Temperature, "°C")}"
            : "temp Indisponível";
        if (reading.Temperature is { } sensor)
            temperature += $" · sensor {sensor.SensorName}";
        return string.Create(CultureInfo.CurrentCulture,
            $"{name}: uso {Format(reading.Load, "%")} · {temperature} · clock {Format(reading.Clock, "MHz")} · energia {Format(reading.Power, "W")}");
    }

    private static string Format(HardwareSensorReading? reading, string unit) =>
        reading?.Value is double value && double.IsFinite(value)
            ? $"{value:0.#} {unit}"
            : "Indisponível";

    private sealed record GpuReading(
        string Name,
        HardwareSensorReading? Load,
        HardwareSensorReading? Temperature,
        TemperatureSampleSummary? TemperatureSummary,
        HardwareSensorReading? Clock,
        HardwareSensorReading? Power)
    {
        public bool HasAnyValue => Load is not null || Temperature is not null || Clock is not null || Power is not null;
    }
}
