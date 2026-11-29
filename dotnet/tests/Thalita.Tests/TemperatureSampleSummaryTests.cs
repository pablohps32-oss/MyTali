using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class TemperatureSampleSummaryTests
{
    [Fact]
    public void SummaryUsesOnlyFiniteInRangeSamplesAndReportsCurrentMaximumMeanAndCount()
    {
        TemperatureSampleSummary summary = Assert.IsType<TemperatureSampleSummary>(
            TemperatureSampleSummaryPolicy.Summarize([40, 50, double.NaN, 250, 60], currentC: 55));

        Assert.Equal(55, summary.CurrentC);
        Assert.Equal(60, summary.MaximumC);
        Assert.Equal(50, summary.AverageC);
        Assert.Equal(3, summary.SampleCount);
    }

    [Fact]
    public void AccumulatorRejectsDuplicateOutOfOrderAndInvalidSamplesAndKeepsBoundedWindow()
    {
        var accumulator = new TemperatureSampleAccumulator(maximumSamples: 2);
        DateTimeOffset start = DateTimeOffset.UnixEpoch;

        Assert.True(accumulator.TryAdd(start.AddSeconds(1), 40));
        Assert.True(accumulator.TryAdd(start.AddSeconds(2), 50));
        Assert.False(accumulator.TryAdd(start.AddSeconds(2), 70));
        Assert.False(accumulator.TryAdd(start.AddSeconds(1), 70));
        Assert.False(accumulator.TryAdd(start.AddSeconds(3), double.PositiveInfinity));
        Assert.True(accumulator.TryAdd(start.AddSeconds(3), 60));

        TemperatureSampleSummary summary = Assert.IsType<TemperatureSampleSummary>(accumulator.Summarize());
        Assert.Equal(60, summary.CurrentC);
        Assert.Equal(60, summary.MaximumC);
        Assert.Equal(55, summary.AverageC);
        Assert.Equal(2, summary.SampleCount);
    }
}
