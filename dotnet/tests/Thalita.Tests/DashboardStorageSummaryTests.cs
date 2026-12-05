using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class DashboardStorageSummaryTests
{
    [Fact]
    public void SumsFixedVolumesAndCalculatesPercentagesFromCapacity()
    {
        var summary = DashboardStorageSummary.From(
            [
                Volume("C:", 100, 10, "n1"), Volume("D:", 200, 100, "n1"),
                Volume("E:", 700, 350, "d1"),
                Volume("E:", 700, 350, "d1"),
                Volume("Z:", 500, 400, "d1") with { DriveType = (int)DriveType.Network }
            ],
            [Disk("n1", "NVMe", "SSD"), Disk("d1", "SATA", "HDD")]);

        Assert.False(summary.IsPartial);
        Assert.Equal(new StorageCapacity(1000, 460), summary.Capacity);
        Assert.Equal(46d, summary.Capacity!.FreePercent);
        Assert.Collection(summary.ByMedia,
            group => Assert.Equal(new StorageCapacityByMedia("HDD", new(700, 350)), group),
            group => Assert.Equal(new StorageCapacityByMedia("NVMe", new(300, 110)), group));
    }

    [Fact]
    public void KeepsUnmappedCapacityAndFlagsIncompleteSnapshot()
    {
        var summary = DashboardStorageSummary.From(
            [
                Volume("C:", 100, 20, "s1"), Volume("D:", 200, 100, "s1", "d1"),
                Volume("E:", 300, null, "d1"), Volume("F:", 300, 301, "d1")
            ],
            [Disk("s1", "SATA", "SSD"), Disk("d1", "SATA", "HDD")]);

        Assert.True(summary.IsPartial);
        Assert.Equal(new StorageCapacity(300, 120), summary.Capacity);
        Assert.Contains(new StorageCapacityByMedia("SSD", new(100, 20)), summary.ByMedia);
        Assert.Contains(new StorageCapacityByMedia("Tipo não identificado", new(200, 100)), summary.ByMedia);
    }

    [Fact]
    public void ConflictingVolumeReadingsDoNotImplyZeroFreeSpace()
    {
        var summary = DashboardStorageSummary.From(
            [Volume("C:", 100, 30, "s1"), Volume("c:", 100, 40, "s1")],
            [Disk("s1", "SATA", "SSD")]);

        Assert.True(summary.IsPartial);
        Assert.Null(summary.Capacity);
        Assert.Empty(summary.ByMedia);
    }

    private static SystemVolumeInfo Volume(string id, ulong capacity, ulong? free, params string[] diskIds) =>
        new(id, "", "NTFS", (int)DriveType.Fixed, "Local", capacity, free, false, null, diskIds);

    private static StorageDiskInfo Disk(string id, string bus, string media) =>
        new(id, "", bus, media, "", 0, "", null, false);
}
