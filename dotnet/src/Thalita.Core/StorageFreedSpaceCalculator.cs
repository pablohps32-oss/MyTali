namespace Thalita.Core;

/// <summary>A removed file's identity and size for double-count-safe summation. Sizes are full precision; round only for display.</summary>
public sealed record RemovedFileEntry(
    string FullPath,
    long LogicalBytes,
    long AllocatedBytesOnDisk,
    bool IsReparsePoint,
    long LinkCount,
    string? FileIdentity,
    string? VolumeDeviceId,
    bool AlreadyInQuarantine = false);

/// <summary>
/// Result separating "space currently free" from "space freed by this operation".
/// Freed-by-operation is measured before/after on the SAME volume, not inferred from summing file sizes.
/// </summary>
public sealed record FreedSpaceMeasurement(
    string? VolumeDeviceId,
    bool SameVolumeConfirmed,
    long FreeBytesBefore,
    long FreeBytesAfter,
    long FreeSpaceDeltaBytes,
    long FreedByOperationBytes,
    long LogicalBytesRemoved,
    long AllocatedBytesRemoved,
    string? Note);

/// <summary>
/// Correct freed-space accounting for cleanup. Rules: measure before/after on the same disk; never count files already
/// in quarantine; never double-count hardlinks/symbolic links; don't count a link removal as freed if links remain;
/// keep full precision and round only for display; separate free-space vs freed-by-operation. Works for NVMe and HDD.
/// </summary>
public static class StorageFreedSpaceCalculator
{
    /// <summary>Build a measurement from before/after free bytes on the same volume plus removed-file sizes.</summary>
    public static FreedSpaceMeasurement Measure(
        string? volumeDeviceId,
        string? beforeVolumeDeviceId,
        string? afterVolumeDeviceId,
        long freeBytesBefore,
        long freeBytesAfter,
        IEnumerable<RemovedFileEntry> removedFiles,
        string? quarantineRoot = null)
    {
        ArgumentNullException.ThrowIfNull(removedFiles);
        bool sameVolume = SameVolume(volumeDeviceId, beforeVolumeDeviceId) && SameVolume(volumeDeviceId, afterVolumeDeviceId);

        RemovedFileEntry[] files = removedFiles.ToArray();
        long logicalRemoved = 0, allocatedRemoved = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string normalizedQuarantine = Normalize(quarantineRoot);

        foreach (RemovedFileEntry f in files)
        {
            // Never count symbolic links / junctions / reparse points as removed content.
            if (f.IsReparsePoint) continue;
            // Never re-count files already moved into quarantine (not freed) nor files inside quarantine root.
            if (f.AlreadyInQuarantine) continue;
            if (!string.IsNullOrEmpty(normalizedQuarantine) && Normalize(f.FullPath).StartsWith(normalizedQuarantine, StringComparison.OrdinalIgnoreCase))
                continue;
            // Never count hardlinked content twice; a shared file only frees space when its last link is removed.
            string identity = string.IsNullOrWhiteSpace(f.FileIdentity)
                ? "path:" + Normalize(f.FullPath)
                : "id:" + f.FileIdentity;
            if (!seen.Add(identity)) continue;
            logicalRemoved += Math.Max(0, f.LogicalBytes);
            // A hardlinked file still has remaining links elsewhere -> its bytes are not actually freed.
            long effectiveLinks = Math.Max(1, f.LinkCount);
            allocatedRemoved += effectiveLinks > 1 ? 0 : Math.Max(0, f.AllocatedBytesOnDisk);
        }

        // Freed-by-operation is the real free-space delta on the SAME volume. Other processes can shift it;
        // we expose the raw delta too and never silently equate summed file sizes with measured free space.
        long delta = sameVolume ? freeBytesAfter - freeBytesBefore : 0;
        string? note = null;
        if (!sameVolume)
            note = "Antes/depois não confirmados no mesmo volume; 'espaço liberado pela operação' fica indisponível; 'espaço livre' é separado.";
        else if (delta < 0)
            note = "Outros processos podem ter usado espaço durante a operação; o espaço livre após é menor que antes.";

        return new FreedSpaceMeasurement(
            VolumeDeviceId: volumeDeviceId,
            SameVolumeConfirmed: sameVolume,
            FreeBytesBefore: freeBytesBefore,
            FreeBytesAfter: freeBytesAfter,
            FreeSpaceDeltaBytes: delta,
            FreedByOperationBytes: sameVolume ? Math.Max(0, delta) : 0,
            LogicalBytesRemoved: logicalRemoved,
            AllocatedBytesRemoved: allocatedRemoved,
            Note: note);
    }

    /// <summary>Sum allocated bytes once per file; skip reparse points, already-quarantined, and duplicate hardlinks.</summary>
    public static long SumAllocatedBytesNoDoubleCount(IEnumerable<RemovedFileEntry> files, string? quarantineRoot = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        string normalizedQuarantine = Normalize(quarantineRoot);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (RemovedFileEntry f in files)
        {
            if (f.IsReparsePoint || f.AlreadyInQuarantine) continue;
            if (!string.IsNullOrEmpty(normalizedQuarantine) && Normalize(f.FullPath).StartsWith(normalizedQuarantine, StringComparison.OrdinalIgnoreCase)) continue;
            string identity = string.IsNullOrWhiteSpace(f.FileIdentity) ? "path:" + Normalize(f.FullPath) : "id:" + f.FileIdentity;
            if (!seen.Add(identity)) continue;
            if (Math.Max(1, f.LinkCount) > 1) continue; // shared file not fully freed
            total += Math.Max(0, f.AllocatedBytesOnDisk);
        }
        return total;
    }

    private static bool SameVolume(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        return string.Equals(NormalizeVolume(a), NormalizeVolume(b), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeVolume(string v) => v.Trim().TrimEnd('\\', '/').ToUpperInvariant();

    private static string Normalize(string? p) =>
        string.IsNullOrWhiteSpace(p) ? string.Empty : p.Replace('/', '\\').TrimEnd('\\').ToUpperInvariant();

    // ----- Display rounding ONLY (internal math keeps full precision). -----
    public static string FormatBytes(long bytes, int decimals = 1)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value.ToString("0." + new string('#', Math.Max(0, decimals)), System.Globalization.CultureInfo.InvariantCulture)} {units[unit]}";
    }
}
