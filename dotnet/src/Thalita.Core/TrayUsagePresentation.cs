using System.Globalization;

namespace Thalita.Core;

/// <summary>Formats truthful, short resource summaries for the Windows notification-area tooltip.</summary>
public static class TrayUsagePresentation
{
    public const int MaximumNotifyIconTextLength = 63;
    private static readonly TimeSpan MaximumSensorAge = TimeSpan.FromSeconds(10);

    public static double? FindGpuUtilizationPercent(HardwareSensorSnapshot? snapshot, DateTimeOffset? nowUtc = null)
    {
        if (snapshot is null) return null;
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        TimeSpan age = now - snapshot.CapturedAtUtc;
        if (age < TimeSpan.Zero || age > MaximumSensorAge) return null;

        HardwareSensorReading[] readings = snapshot.Readings
            .Where(reading => IsGpuHardware(reading.HardwareType) &&
                              string.Equals(reading.SensorType, "Load", StringComparison.OrdinalIgnoreCase) &&
                              reading.Value is double value && double.IsFinite(value) && value is >= 0 and <= 100 &&
                              IsCoreOrOverallGpuLoad(reading.SensorName))
            .ToArray();

        return readings.Length == 0 ? null : readings.Max(reading => reading.Value!.Value);
    }

    public static string FormatTooltip(double? cpuPercent, double? memoryPercent, double? gpuPercent)
    {
        string text = $"My Tali · {FormatUsageSummary(cpuPercent, memoryPercent, gpuPercent)}";
        return text.Length <= MaximumNotifyIconTextLength ? text : text[..MaximumNotifyIconTextLength];
    }

    public static string FormatUsageSummary(double? cpuPercent, double? memoryPercent, double? gpuPercent) =>
        $"CPU {FormatPercent(cpuPercent)} · RAM {FormatPercent(memoryPercent)} · GPU {FormatPercent(gpuPercent)}";

    private static string FormatPercent(double? value) =>
        value is double number && double.IsFinite(number) && number is >= 0 and <= 100
            ? $"{Math.Round(number, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture)}%"
            : "n/d";

    private static bool IsGpuHardware(string hardwareType) => hardwareType is "GpuNvidia" or "GpuAmd" or "GpuIntel";

    private static bool IsCoreOrOverallGpuLoad(string? sensorName)
    {
        if (string.IsNullOrWhiteSpace(sensorName)) return false;
        string name = sensorName.Trim();
        if (name.Contains("memory", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("bus", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("controller", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("frame buffer", StringComparison.OrdinalIgnoreCase))
            return false;

        return name.Contains("core", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("3d", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("GPU", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("graphics", StringComparison.OrdinalIgnoreCase);
    }
}
