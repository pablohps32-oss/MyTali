using Thalita.Core;

namespace Thalita.PerformanceLab;

public enum GpuStressResolution
{
    P720,
    P1080,
    P1440,
    Fullscreen
}

public enum GpuStressPreset
{
    Normal,
    High,
    Extreme
}

public enum GpuStressStopReason
{
    Running,
    Completed,
    Cancelled,
    TemperatureLimit,
    TemperatureSensorLost,
    DeviceFailure
}

public sealed record GpuStressOptions(
    GpuStressResolution Resolution,
    int MsaaSamples,
    GpuStressPreset Preset,
    TimeSpan Duration,
    double MaximumTemperatureC);

public sealed record GpuStressProfile(
    int HairLayers,
    int HairStrands,
    int PixelShaderIterations,
    int OverdrawPasses);

public static class GpuStressPolicy
{
    public static GpuStressProfile ProfileFor(GpuStressPreset preset) => preset switch
    {
        GpuStressPreset.Normal => new(1, 6_000, 32, 1),
        GpuStressPreset.High => new(3, 18_000, 96, 2),
        GpuStressPreset.Extreme => new(6, 36_000, 192, 4),
        _ => throw new ArgumentOutOfRangeException(nameof(preset))
    };

    public static IReadOnlyList<string> Validate(GpuStressOptions options, IReadOnlySet<int> supportedMsaaSamples)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(supportedMsaaSamples);
        var errors = new List<string>();
        if (!Enum.IsDefined(options.Resolution)) errors.Add("Resolução inválida.");
        if (!Enum.IsDefined(options.Preset)) errors.Add("Nível inválido.");
        if (options.MsaaSamples is not (1 or 4 or 8)) errors.Add("MSAA deve ser Off, 4x ou 8x.");
        else if (!supportedMsaaSamples.Contains(options.MsaaSamples)) errors.Add($"MSAA {options.MsaaSamples}x não é suportado pelo adaptador ativo.");
        if (options.Duration < TimeSpan.FromSeconds(10) || options.Duration > TimeSpan.FromMinutes(30))
            errors.Add("A duração deve estar entre 10 segundos e 30 minutos.");
        if (!double.IsFinite(options.MaximumTemperatureC) || options.MaximumTemperatureC is < 65 or > 90)
            errors.Add("O limite térmico deve estar entre 65 °C e 90 °C.");
        return errors;
    }

    public static double? MaximumGpuTemperature(HardwareSensorSnapshot? snapshot, DateTimeOffset nowUtc)
    {
        if (snapshot is null || nowUtc - snapshot.CapturedAtUtc > TimeSpan.FromSeconds(3) ||
            snapshot.CapturedAtUtc - nowUtc > TimeSpan.FromSeconds(1))
            return null;

        double[] readings = snapshot.Readings
            .Where(x => x.HardwareType is "GpuNvidia" or "GpuAmd" or "GpuIntel")
            .Where(x => string.Equals(x.SensorType, "Temperature", StringComparison.OrdinalIgnoreCase))
            .Where(x => !StorageTemperatureMatcher.IsTemperatureThresholdReading(x))
            .Select(x => x.Value)
            .Where(x => x is double value && double.IsFinite(value) && value >= 0 && value <= 150)
            .Select(x => x!.Value)
            .ToArray();

        return readings.Length == 0 ? null : readings.Max();
    }
}

/// <summary>Fail-closed thermal and lifetime watchdog for one GPU stress run.</summary>
public sealed class GpuStressWatchdog
{
    private readonly GpuStressOptions _options;
    private readonly DateTimeOffset _startedAtUtc;
    private readonly TimeSpan _sensorLossTolerance;
    private DateTimeOffset _lastValidTemperatureAtUtc;

    public GpuStressWatchdog(
        GpuStressOptions options,
        DateTimeOffset startedAtUtc,
        TimeSpan? sensorLossTolerance = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _startedAtUtc = startedAtUtc;
        _lastValidTemperatureAtUtc = startedAtUtc;
        _sensorLossTolerance = sensorLossTolerance ?? TimeSpan.FromSeconds(3);
        if (_sensorLossTolerance < TimeSpan.Zero || _sensorLossTolerance > TimeSpan.FromSeconds(10))
            throw new ArgumentOutOfRangeException(nameof(sensorLossTolerance));
    }

    public GpuStressStopReason Evaluate(
        DateTimeOffset nowUtc,
        HardwareSensorSnapshot? snapshot,
        bool cancelled = false,
        bool deviceFailure = false)
    {
        if (cancelled) return GpuStressStopReason.Cancelled;
        if (deviceFailure) return GpuStressStopReason.DeviceFailure;
        if (nowUtc - _startedAtUtc >= _options.Duration) return GpuStressStopReason.Completed;

        double? temperature = GpuStressPolicy.MaximumGpuTemperature(snapshot, nowUtc);
        if (temperature is double validTemperature)
        {
            _lastValidTemperatureAtUtc = nowUtc;
            return validTemperature >= _options.MaximumTemperatureC
                ? GpuStressStopReason.TemperatureLimit
                : GpuStressStopReason.Running;
        }

        return nowUtc - _lastValidTemperatureAtUtc >= _sensorLossTolerance
            ? GpuStressStopReason.TemperatureSensorLost
            : GpuStressStopReason.Running;
    }
}
