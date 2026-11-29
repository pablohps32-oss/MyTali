using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class WindowsDiskBenchmarkTests
{
    [Fact]
    public void StatisticsUseMedianAndMedianAbsoluteDeviation()
    {
        DiskBenchmarkMetric metric = DiskBenchmarkStatistics.Summarize([100, 105, 110], "MiB/s");

        Assert.Equal(105, metric.Median);
        Assert.Equal(5, metric.Mad);
        Assert.Equal(100, metric.LowerDispersionBound);
        Assert.Equal(110, metric.UpperDispersionBound);
        Assert.False(metric.Inconclusive);
    }

    [Fact]
    public void StatisticsMarkHighVariationAsInconclusive()
    {
        DiskBenchmarkMetric metric = DiskBenchmarkStatistics.Summarize([50, 100, 200], "IOPS");

        Assert.Equal(100, metric.Median);
        Assert.Equal(50, metric.Mad);
        Assert.True(metric.Inconclusive);
    }

    [Fact]
    public void StatisticsRejectInsufficientOrNonFiniteMeasurements()
    {
        Assert.Throws<ArgumentException>(() => DiskBenchmarkStatistics.Summarize([10, 20], "MiB/s"));
        Assert.Throws<ArgumentException>(() => DiskBenchmarkStatistics.Summarize([double.NaN, double.PositiveInfinity, -1], "MiB/s"));
    }
}
