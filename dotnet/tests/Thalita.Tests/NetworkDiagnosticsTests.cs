using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class NetworkDiagnosticsTests
{
    [Fact]
    public void ProbeSummarySeparatesAverageJitterAndLoss()
    {
        NetworkProbeMetrics metrics = NetworkDiagnosticMetrics.Summarize([10, 14, null, 20]);

        Assert.Equal(4, metrics.Attempts);
        Assert.Equal(3, metrics.Replies);
        Assert.Equal(100d / 4, metrics.PacketLossPercent, 6);
        Assert.Equal(44d / 3, metrics.AverageMs!.Value, 6);
        Assert.Equal(5d, metrics.JitterMs);
        Assert.Equal(10d, metrics.MinimumMs);
        Assert.Equal(20d, metrics.MaximumMs);
    }

    [Fact]
    public void ProbeWithoutRepliesDoesNotInventZeroLatency()
    {
        NetworkProbeMetrics metrics = NetworkDiagnosticMetrics.Summarize([null, null, null]);

        Assert.Equal(100d, metrics.PacketLossPercent);
        Assert.Null(metrics.AverageMs);
        Assert.Null(metrics.JitterMs);
        Assert.Null(metrics.MinimumMs);
        Assert.Null(metrics.MaximumMs);
    }

    [Fact]
    public void InvalidMeasurementsAreCountedAsNoReply()
    {
        NetworkProbeMetrics metrics = NetworkDiagnosticMetrics.Summarize([5, double.NaN, -1]);

        Assert.Equal(1, metrics.Replies);
        Assert.Equal(200d / 3, metrics.PacketLossPercent, 6);
        Assert.Equal(5d, metrics.AverageMs);
    }

    [Fact]
    public void ProbeSampleCountIsBounded()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => NetworkDiagnosticMetrics.Summarize([]));
        Assert.Throws<ArgumentOutOfRangeException>(() => NetworkDiagnosticMetrics.Summarize(Enumerable.Repeat<double?>(1, 13).ToArray()));
    }

    [Fact]
    public void LoadedLatencyDeltaIsRelativeToTheMatchingBaseline()
    {
        var baseline = NetworkDiagnosticMetrics.Summarize([20, 22, 18]);
        var loaded = NetworkDiagnosticMetrics.Summarize([45, 48, 42]);

        Assert.Equal(25d, NetworkDiagnosticMetrics.CalculateLatencyDeltaMs(baseline, loaded));
        Assert.Equal(-25d, NetworkDiagnosticMetrics.CalculateLatencyDeltaMs(loaded, baseline));
    }

    [Fact]
    public void LatencyDeltaIsUnavailableWhenEitherPhaseHasNoReplies()
    {
        var baseline = NetworkDiagnosticMetrics.Summarize([null, null]);
        var loaded = NetworkDiagnosticMetrics.Summarize([40, 41]);

        Assert.Null(NetworkDiagnosticMetrics.CalculateLatencyDeltaMs(baseline, loaded));
    }
}
