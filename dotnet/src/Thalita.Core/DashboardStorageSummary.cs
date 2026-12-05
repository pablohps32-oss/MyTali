namespace Thalita.Core;

public sealed record StorageCapacity(ulong TotalBytes, ulong FreeBytes)
{
    public double FreePercent => FreeBytes * 100d / TotalBytes;
}

public sealed record StorageCapacityByMedia(string Media, StorageCapacity Capacity);

public sealed record DashboardStorageSummary(
    StorageCapacity? Capacity,
    IReadOnlyList<StorageCapacityByMedia> ByMedia,
    bool IsPartial)
{
    public static DashboardStorageSummary From(
        IReadOnlyList<SystemVolumeInfo> volumes, IReadOnlyList<StorageDiskInfo> disks)
    {
        var mediaByDiskId = disks.ToLookup(disk => disk.Id, StringComparer.OrdinalIgnoreCase);
        var groups = new Dictionary<string, StorageCapacity>();
        ulong total = 0;
        ulong free = 0;
        bool partial = false;

        foreach (var volumeGroup in volumes.Where(volume => volume.DriveType == (int)DriveType.Fixed)
                     .GroupBy(volume => volume.DeviceId, StringComparer.OrdinalIgnoreCase))
        {
            SystemVolumeInfo volume = volumeGroup.First();
            if (string.IsNullOrWhiteSpace(volume.DeviceId) ||
                volume.TotalBytes is not ulong capacity || capacity == 0 ||
                volume.FreeBytes is not ulong available || available > capacity ||
                volumeGroup.Any(candidate => candidate.TotalBytes != capacity || candidate.FreeBytes != available) ||
                capacity > ulong.MaxValue - total)
            {
                partial = true;
                continue;
            }

            string[] diskIds = volumeGroup.SelectMany(candidate => candidate.PhysicalDiskIds)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string media = "Tipo não identificado";
            if (diskIds.Length == 1)
            {
                var matches = mediaByDiskId[diskIds[0]];
                if (matches.Count() == 1)
                    media = GetMedia(matches.First()) ?? media;
            }

            total += capacity;
            free += available;
            StorageCapacity? previous = groups.GetValueOrDefault(media);
            groups[media] = new((previous?.TotalBytes ?? 0) + capacity, (previous?.FreeBytes ?? 0) + available);
        }

        return new(total > 0 ? new(total, free) : null,
            groups.OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new StorageCapacityByMedia(group.Key, group.Value)).ToArray(), partial);
    }

    private static string? GetMedia(StorageDiskInfo disk)
    {
        if (disk.BusType.Equals("NVMe", StringComparison.OrdinalIgnoreCase)) return "NVMe";
        if (disk.MediaType.Equals("SSD", StringComparison.OrdinalIgnoreCase)) return "SSD";
        if (disk.MediaType.Equals("HDD", StringComparison.OrdinalIgnoreCase)) return "HDD";
        return null;
    }
}
