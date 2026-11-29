using System.Globalization;
using Thalita.Core;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class MemoryDiagnosticsTests
{
    [Fact]
    public void AvailablePhysicalPercentageUsesTotalPhysicalMemory()
    {
        Assert.Equal(25d, MemoryMetrics.AvailablePhysicalPercent(16UL * 1024 * 1024 * 1024, 4UL * 1024 * 1024 * 1024));
    }

    [Fact]
    public void CommitPercentageIsIndependentFromPhysicalMemoryPercentage()
    {
        Assert.Equal(50d, MemoryMetrics.CommitPercent(12UL, 24UL));
        Assert.Equal(25d, MemoryMetrics.AvailablePhysicalPercent(40UL, 10UL));
    }

    [Fact]
    public void PercentagesAreUnavailableForAnInvalidZeroDenominatorAndBounded()
    {
        Assert.Null(MemoryMetrics.AvailablePhysicalPercent(0, 0));
        Assert.Equal(100d, MemoryMetrics.CommitPercent(30, 20));
        Assert.Equal(0d, MemoryMetrics.CommitPercent(0, 20));
    }

    [Fact]
    public void ByteFormattingUsesReadableBinaryUnits() =>
        Assert.Equal("0 B", MemoryMetrics.FormatBytes(0));

    [Fact]
    public void ByteFormattingUsesTheCurrentLanguageDecimalSeparator()
    {
        string expected = $"1{CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator}0 KB";
        Assert.Equal(expected, MemoryMetrics.FormatBytes(1024));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void CollectorRejectsUnsafeOrExcessiveProcessLimits(int processLimit) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => MemoryDiagnosticsCollector.Collect(processLimit));

    [Fact]
    public void WorkingSetTrimAllowsASeparatelySelectedProcessWithVerifiedIdentity()
    {
        var candidate = new ProcessMemoryUsage(int.MaxValue, "example-app", 1024, 512)
        {
            CreationTimeFileTimeUtc = 1
        };

        Assert.True(MemoryDiagnosticsCollector.CanRequestWorkingSetTrim(candidate));
    }

    [Fact]
    public void WorkingSetTrimRejectsProcessWithoutVerifiedIdentity()
    {
        var candidate = new ProcessMemoryUsage(int.MaxValue, "example-app", 1024, 512);

        Assert.False(MemoryDiagnosticsCollector.CanRequestWorkingSetTrim(candidate));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void WorkingSetTrimRejectsInvalidProcessIds(int processId)
    {
        var candidate = new ProcessMemoryUsage(processId, "example-app", 1024, 512)
        {
            CreationTimeFileTimeUtc = 1
        };

        Assert.False(MemoryDiagnosticsCollector.CanRequestWorkingSetTrim(candidate));
    }

    [Fact]
    public void WorkingSetTrimRejectsTheMyTaliProcess()
    {
        var candidate = new ProcessMemoryUsage(Environment.ProcessId, "example-app", 1024, 512)
        {
            CreationTimeFileTimeUtc = 1
        };

        Assert.False(MemoryDiagnosticsCollector.CanRequestWorkingSetTrim(candidate));
    }

    [Theory]
    [InlineData("explorer")]
    [InlineData("csrss")]
    [InlineData("MsMpEng")]
    public void WorkingSetTrimRejectsProtectedProcessesCaseInsensitively(string processName)
    {
        var candidate = new ProcessMemoryUsage(int.MaxValue, processName, 1024, 512)
        {
            CreationTimeFileTimeUtc = 1
        };

        Assert.False(MemoryDiagnosticsCollector.CanRequestWorkingSetTrim(candidate));
    }

    [Fact]
    public void LocalSearchFindsMemoryDiagnosticsRoute()
    {
        Assert.Contains(LocalSearchService.Search("memória disponível"), result => result.Title == "Memória e RAM" && result.Subsection == "memory");
        Assert.Contains(LocalSearchService.Search("working set"), result => result.Title == "Memória e RAM");
    }

    [Fact]
    public void WindowsCollectorReturnsCurrentLocalSnapshotWithoutChangingProcesses()
    {
        MemorySnapshot snapshot = MemoryDiagnosticsCollector.Collect();

        Assert.True(snapshot.TotalPhysicalBytes > 0);
        Assert.True(snapshot.AvailablePhysicalBytes <= snapshot.TotalPhysicalBytes);
        Assert.True(snapshot.CommitLimitBytes > 0);
        Assert.True(snapshot.ProcessEnumerationAvailable);
        Assert.NotEmpty(snapshot.TopProcesses);
        Assert.True(snapshot.TopProcesses.Count <= 12);
        Assert.All(snapshot.TopProcesses, process => Assert.True(process.ProcessId > 0));
        Assert.InRange(snapshot.MemoryLoadPercent, 0u, 100u);
    }
}
