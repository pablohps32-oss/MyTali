namespace Thalita.Core;

/// <summary>Classification of a GPU temperature sensor. Only <see cref="Core"/> is shown as the headline GPU temperature.</summary>
public enum GpuTemperatureSensorKind
{
    /// <summary>Unrecognized temperature sensor; not used as headline GPU temperature.</summary>
    Unknown,
    /// <summary>GPU core/die temperature; matches what drivers/MSI Afterburner report as "GPU temp".</summary>
    Core,
    /// <summary>GPU hot-spot temperature; hotter than core; never substituted for core temperature.</summary>
    HotSpot,
    /// <summary>GPU memory junction / VRAM temperature; separate; never shown as "GPU temp".</summary>
    MemoryJunction,
    /// <summary>A threshold/limit reading (warning/critical); not a current measurement.</summary>
    Threshold,
    /// <summary>Non-GPU temperature sensor (CPU, storage, motherboard).</summary>
    NonGpu
}

/// <summary>A selected GPU temperature with source, age, unit, kind and corroboration. Unavailable stays null, never zero.</summary>
public sealed record GpuTemperatureSelection(
    bool Available,
    double? TemperatureC,
    string Unit,
    GpuTemperatureSensorKind Kind,
    string SensorId,
    string SensorName,
    string HardwareName,
    string Source,
    DateTimeOffset? CapturedAtUtc,
    double? AgeSeconds,
    string? Note,
    bool CrossCheckOk,
    string? CrossCheckNote,
    GpuTemperatureSelection? MemoryJunction,
    GpuTemperatureSelection? HotSpot);

/// <summary>
/// Chooses the GPU core temperature to show, matching the sensor the driver/MSI Afterburner reports.
/// Never sums sensors, never treats VRAM/memory-junction as GPU temp, never invents a value, marks unavailable.
/// </summary>
public static class GpuTemperatureSelector
{
    public const string UnitCelsius = "°C";
    public const string UnavailableText = "indisponível";

    private static readonly string[] GpuHardwareTypes = ["GpuNvidia", "GpuAmd", "GpuIntel"];

    /// <summary>Reduced smoothing for GPU temperature: keep the most recent real sample; do not average away spikes.</summary>
    public const int RecommendedSampleWindow = 3;

    public static GpuTemperatureSelection Unavailable(string note) => new(
        Available: false, TemperatureC: null, Unit: UnitCelsius, Kind: GpuTemperatureSensorKind.Unknown,
        SensorId: string.Empty, SensorName: string.Empty, HardwareName: string.Empty, Source: string.Empty,
        CapturedAtUtc: null, AgeSeconds: null, Note: note, CrossCheckOk: false, CrossCheckNote: null,
        MemoryJunction: null, HotSpot: null);

    public static bool IsGpuHardware(HardwareSensorReading reading) =>
        GpuHardwareTypes.Contains(reading.HardwareType, StringComparer.OrdinalIgnoreCase);

    public static GpuTemperatureSensorKind Classify(HardwareSensorReading reading)
    {
        if (!IsGpuHardware(reading)) return GpuTemperatureSensorKind.NonGpu;
        if (!string.Equals(reading.SensorType, "Temperature", StringComparison.OrdinalIgnoreCase))
            return GpuTemperatureSensorKind.NonGpu;
        if (StorageTemperatureMatcher.IsTemperatureThresholdReading(reading)) return GpuTemperatureSensorKind.Threshold;

        string name = reading.SensorName ?? string.Empty;
        if (ContainsAny(name, "memory junction", "mem junction", "memory-junction", "vram", "mem temp", "memory temp", "hbm"))
            return GpuTemperatureSensorKind.MemoryJunction;
        if (ContainsAny(name, "hot spot", "hotspot", "hot-spot"))
            return GpuTemperatureSensorKind.HotSpot;
        // GPU core / GPU temperature / edge = the value drivers report as "GPU temp".
        return GpuTemperatureSensorKind.Core;
    }

    /// <summary>True when this sensor must never be presented as the headline GPU temperature.</summary>
    public static bool IsExcludedFromGpuTemperature(HardwareSensorReading reading) =>
        Classify(reading) is GpuTemperatureSensorKind.NonGpu
            or GpuTemperatureSensorKind.Threshold
            or GpuTemperatureSensorKind.MemoryJunction
            or GpuTemperatureSensorKind.HotSpot;

    /// <summary>
    /// Selects the GPU core temperature. <paramref name="preferredSensorId"/> lets the user pin a sensor.
    /// Memory-junction and hot-spot sensors are returned separately, never as GPU temperature.
    /// </summary>
    public static GpuTemperatureSelection Select(
        IEnumerable<HardwareSensorReading> readings,
        DateTimeOffset nowUtc,
        string? preferredSensorId = null,
        TimeSpan? maximumAge = null,
        string? hardwareName = null)
    {
        ArgumentNullException.ThrowIfNull(readings);
        TimeSpan maxAge = maximumAge ?? TimeSpan.FromSeconds(15);
        HardwareSensorReading[] gpu = readings
            .Where(IsGpuHardware)
            .Where(r => string.IsNullOrWhiteSpace(hardwareName) ||
                        string.Equals(r.HardwareName, hardwareName, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        // Separate, clearly-labelled secondary temperatures. Never merged into GPU temperature.
        GpuTemperatureSelection? memory = BestSecondary(gpu, GpuTemperatureSensorKind.MemoryJunction, nowUtc, maxAge);
        GpuTemperatureSelection? hotSpot = BestSecondary(gpu, GpuTemperatureSensorKind.HotSpot, nowUtc, maxAge);

        HardwareSensorReading[] coreCandidates = gpu
            .Where(r => Classify(r) == GpuTemperatureSensorKind.Core)
            .Where(IsValidCurrentTemperature)
            .OrderBy(r => PreferenceRank(r, preferredSensorId))
            .ThenByDescending(r => r.CapturedAtUtc)
            .ToArray();

        if (!string.IsNullOrWhiteSpace(preferredSensorId))
        {
            HardwareSensorReading? pinned = coreCandidates.FirstOrDefault(r =>
                string.Equals(r.Id, preferredSensorId, StringComparison.Ordinal));
            if (pinned is not null)
                return Build(pinned, nowUtc, maxAge, "Sensor escolhido pelo usuário.", memory, hotSpot, coreCandidates);
            // Fall through to best available; do not invent a value when the chosen sensor is absent.
        }

        if (coreCandidates.Length == 0)
            return Unavailable(gpu.Length == 0
                ? "Nenhuma GPU com sensor de temperatura confirmada."
                : "A GPU não expôs temperatura de núcleo válida; temperatura de memória (junction/VRAM) ou de hot-spot não é usada como 'GPU temp'.")
                with { MemoryJunction = memory, HotSpot = hotSpot };

        return Build(coreCandidates[0], nowUtc, maxAge, null, memory, hotSpot, coreCandidates);
    }

    private static GpuTemperatureSelection Build(
        HardwareSensorReading chosen, DateTimeOffset nowUtc, TimeSpan maxAge, string? note,
        GpuTemperatureSelection? memory, GpuTemperatureSelection? hotSpot, IReadOnlyList<HardwareSensorReading> corroborationPool)
    {
        double value = chosen.Value!.Value;
        double ageSeconds = Math.Max(0, (nowUtc - chosen.CapturedAtUtc).TotalSeconds);
        bool stale = ageSeconds > maxAge.TotalSeconds;

        (bool crossOk, string? crossNote) = CrossCheck(chosen, corroborationPool, hotSpot, memory);

        string? combinedNote = string.Join(" ", new[] { note, stale ? $"Leitura com {ageSeconds:0} s; pode estar desatualizada." : null }
            .Where(s => !string.IsNullOrWhiteSpace(s)));

        return new GpuTemperatureSelection(
            Available: !stale,
            TemperatureC: stale ? null : Math.Round(value, 1),
            Unit: UnitCelsius,
            Kind: GpuTemperatureSensorKind.Core,
            SensorId: chosen.Id,
            SensorName: chosen.SensorName,
            HardwareName: chosen.HardwareName,
            Source: chosen.Source,
            CapturedAtUtc: chosen.CapturedAtUtc,
            AgeSeconds: Math.Round(ageSeconds, 1),
            Note: string.IsNullOrWhiteSpace(combinedNote) ? null : combinedNote,
            CrossCheckOk: crossOk,
            CrossCheckNote: crossNote,
            MemoryJunction: memory,
            HotSpot: hotSpot);
    }

    /// <summary>Cross-checks the headline sensor against corroborating GPU sensors without inventing values.</summary>
    private static (bool Ok, string? Note) CrossCheck(
        HardwareSensorReading chosen, IReadOnlyList<HardwareSensorReading> pool,
        GpuTemperatureSelection? hotSpot, GpuTemperatureSelection? memory)
    {
        double chosenValue = chosen.Value!.Value;
        // Memory junction is legitimately hotter than core; do not flag it. Hot-spot hotter than core is expected.
        // Flag a core sensor that reads implausibly colder than a corroborating core sensor on the same GPU.
        HardwareSensorReading[] corroborating = pool
            .Where(r => !ReferenceEquals(r, chosen) && !string.Equals(r.Id, chosen.Id, StringComparison.Ordinal))
            .Where(r => string.Equals(r.HardwareName, chosen.HardwareName, StringComparison.OrdinalIgnoreCase))
            .Where(r => Classify(r) == GpuTemperatureSensorKind.Core)
            .Where(IsValidCurrentTemperature)
            .ToArray();
        if (corroborating.Length == 0) return (true, null);

        double maxCorroborating = corroborating.Max(r => r.Value!.Value);
        if (maxCorroborating - chosenValue > 15.0)
            return (false, $"Fonte informou {chosenValue:0.#} °C, mas outra fonte do mesmo sensor informou {maxCorroborating:0.#} °C; confirme com o driver.");
        return (true, null);
    }

    private static GpuTemperatureSelection? BestSecondary(
        IReadOnlyList<HardwareSensorReading> gpu, GpuTemperatureSensorKind kind, DateTimeOffset nowUtc, TimeSpan maxAge)
    {
        HardwareSensorReading? reading = gpu
            .Where(r => Classify(r) == kind && IsValidCurrentTemperature(r))
            .OrderByDescending(r => r.CapturedAtUtc)
            .FirstOrDefault();
        if (reading is null) return null;
        double ageSeconds = Math.Max(0, (nowUtc - reading.CapturedAtUtc).TotalSeconds);
        if (ageSeconds > maxAge.TotalSeconds) return null;
        return new GpuTemperatureSelection(
            Available: true, TemperatureC: Math.Round(reading.Value!.Value, 1), Unit: UnitCelsius, Kind: kind,
            SensorId: reading.Id, SensorName: reading.SensorName, HardwareName: reading.HardwareName,
            Source: reading.Source, CapturedAtUtc: reading.CapturedAtUtc, AgeSeconds: Math.Round(ageSeconds, 1),
            Note: kind == GpuTemperatureSensorKind.MemoryJunction
                ? "Temperatura da memória GPU (junction/VRAM); separada, não é 'GPU temp'."
                : "Temperatura de hot-spot; separada, normalmente mais alta que a de núcleo; não é 'GPU temp'.",
            CrossCheckOk: true, CrossCheckNote: null, MemoryJunction: null, HotSpot: null);
    }

    private static bool IsValidCurrentTemperature(HardwareSensorReading reading) =>
        reading.Value is double value && TemperatureSampleSummaryPolicy.IsValid(value) &&
        (string.IsNullOrWhiteSpace(reading.Unit) || reading.Unit.Contains("°C", StringComparison.OrdinalIgnoreCase) ||
         reading.Unit.Contains("C", StringComparison.OrdinalIgnoreCase));

    private static int PreferenceRank(HardwareSensorReading reading, string? preferredSensorId)
    {
        if (!string.IsNullOrWhiteSpace(preferredSensorId) && string.Equals(reading.Id, preferredSensorId, StringComparison.Ordinal))
            return -1;
        string name = reading.SensorName ?? string.Empty;
        if (ContainsAny(name, "gpu core", "core")) return 0;
        if (ContainsAny(name, "gpu temperature", "gpu temp", "edge")) return 1;
        if (ContainsAny(name, "gpu")) return 2;
        return 3;
    }

    private static bool ContainsAny(string value, params string[] needles) =>
        needles.Any(n => value.Contains(n, StringComparison.OrdinalIgnoreCase));
}
