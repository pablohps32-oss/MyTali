namespace Thalita.Core;

/// <summary>A point-in-time, local-only view of system and process memory.</summary>
public sealed record MemorySnapshot(
    DateTimeOffset CapturedAtUtc,
    ulong TotalPhysicalBytes,
    ulong AvailablePhysicalBytes,
    ulong CommitBytes,
    ulong CommitLimitBytes,
    ulong SystemCacheBytes,
    uint MemoryLoadPercent,
    uint SystemProcessCount,
    IReadOnlyList<ProcessMemoryUsage> TopProcesses,
    int ProcessesUnreadable,
    bool ProcessEnumerationAvailable);

/// <summary>Memory values reported for one process. Working set and private bytes are distinct measures.</summary>
public sealed record ProcessMemoryUsage(
    int ProcessId,
    string ProcessName,
    long WorkingSetBytes,
    long PrivateBytes)
{
    // Used to ensure a selected PID still belongs to the same process before trimming it.
    public long? CreationTimeFileTimeUtc { get; init; }
}

public static class MemoryMetrics
{
    public static double? AvailablePhysicalPercent(ulong totalPhysicalBytes, ulong availablePhysicalBytes) =>
        Percentage(availablePhysicalBytes, totalPhysicalBytes);

    public static double? CommitPercent(ulong commitBytes, ulong commitLimitBytes) =>
        Percentage(commitBytes, commitLimitBytes);

    public static string FormatBytes(ulong bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.0} {units[unit]}";
    }

    private static double? Percentage(ulong value, ulong total)
    {
        if (total == 0) return null;
        return Math.Clamp((double)value * 100d / total, 0d, 100d);
    }
}
