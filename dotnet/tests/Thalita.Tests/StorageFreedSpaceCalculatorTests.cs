using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class StorageFreedSpaceCalculatorTests
{
    private const string Volume = @"\\.\C:";

    private static RemovedFileEntry File(string path, long logical, long allocated, bool reparse = false, long links = 1, string? id = null, bool quarantined = false)
        => new(path, logical, allocated, reparse, links, id, Volume, quarantined);

    [Fact]
    public void FreedByOperationIsBeforeAfterOnSameVolume_Nvme()
    {
        var m = StorageFreedSpaceCalculator.Measure(Volume, Volume, Volume,
            freeBytesBefore: 100_000_000, freeBytesAfter: 150_000_000,
            removedFiles: new[] { File(@"C:\Temp\a.tmp", 40_000_000, 40_000_000) });

        Assert.True(m.SameVolumeConfirmed);
        Assert.Equal(50_000_000, m.FreeSpaceDeltaBytes);
        Assert.Equal(50_000_000, m.FreedByOperationBytes);
        Assert.Equal(100_000_000, m.FreeBytesBefore); // free space separate from freed-by-operation
        Assert.Equal(150_000_000, m.FreeBytesAfter);
        Assert.Equal(40_000_000, m.AllocatedBytesRemoved); // summed size separate from measured free delta
    }

    [Fact]
    public void FreedByOperationOnHddSameAccounting()
    {
        const string hdd = @"\\.\D:";
        var m = StorageFreedSpaceCalculator.Measure(hdd, hdd, hdd,
            freeBytesBefore: 1_000, freeBytesAfter: 3_000,
            removedFiles: new[] { File(@"D:\x.bin", 2_000, 2_000) });

        Assert.True(m.SameVolumeConfirmed);
        Assert.Equal(2_000, m.FreedByOperationBytes);
    }

    [Fact]
    public void DifferentVolumesCannotClaimFreedByOperation()
    {
        var m = StorageFreedSpaceCalculator.Measure(Volume, @"\\.\D:", Volume,
            100, 200, Array.Empty<RemovedFileEntry>());

        Assert.False(m.SameVolumeConfirmed);
        Assert.Equal(0, m.FreedByOperationBytes);
        Assert.Equal(0, m.FreeSpaceDeltaBytes);
        Assert.NotNull(m.Note);
    }

    [Fact]
    public void HardlinkedFileNotCountedTwiceAndNotFreedWhileLinksRemain()
    {
        var links = new[]
        {
            File(@"C:\a\f.bin", 1_000, 1_000, links: 2, id: "dev1:inode5"),
            File(@"C:\b\f.bin", 1_000, 1_000, links: 2, id: "dev1:inode5")
        };

        // two hardlinks, same identity -> not double counted; still has remaining link -> not freed
        Assert.Equal(0, StorageFreedSpaceCalculator.SumAllocatedBytesNoDoubleCount(links));

        var lastLink = new[] { File(@"C:\a\f.bin", 1_000, 1_000, links: 1, id: "dev1:inode5") };
        Assert.Equal(1_000, StorageFreedSpaceCalculator.SumAllocatedBytesNoDoubleCount(lastLink));
    }

    [Fact]
    public void SymbolicLinksAndReparsePointsNotCountedAsContent()
    {
        var items = new[]
        {
            File(@"C:\real.bin", 500, 500),
            File(@"C:\link-to-real", 500, 500, reparse: true),
            File(@"C:\junction", 0, 0, reparse: true)
        };

        Assert.Equal(500, StorageFreedSpaceCalculator.SumAllocatedBytesNoDoubleCount(items));
    }

    [Fact]
    public void FilesAlreadyInQuarantineAreNotCountedAgain()
    {
        var items = new[]
        {
            File(@"C:\Temp\a.tmp", 100, 100),
            File(@"C:\ProgramData\ProjectThalita\quarantine\s\q1", 100, 100, quarantined: true)
        };

        Assert.Equal(100, StorageFreedSpaceCalculator.SumAllocatedBytesNoDoubleCount(items));
        Assert.Equal(100, StorageFreedSpaceCalculator.SumAllocatedBytesNoDoubleCount(items, quarantineRoot: @"C:\ProgramData\ProjectThalita\quarantine"));
    }

    [Fact]
    public void FullPrecisionKeptInternallyRoundOnlyForDisplay()
    {
        long freed = StorageFreedSpaceCalculator.SumAllocatedBytesNoDoubleCount(new[] { File(@"C:\a", 1, 1536, id: "x") });
        Assert.Equal(1536, freed); // not rounded internally
        Assert.Equal("1.5 KB", StorageFreedSpaceCalculator.FormatBytes(freed));
        Assert.Equal("2 KB", StorageFreedSpaceCalculator.FormatBytes(freed, 0));
    }

    [Fact]
    public void NegativeFreeDeltaReportedHonestlyFreedByOperationClamped()
    {
        var m = StorageFreedSpaceCalculator.Measure(Volume, Volume, Volume, 1000, 800, Array.Empty<RemovedFileEntry>());
        Assert.Equal(-200, m.FreeSpaceDeltaBytes); // raw truth: other activity used space
        Assert.Equal(0, m.FreedByOperationBytes);
    }
}



