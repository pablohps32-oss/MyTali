namespace Thalita.Core;

public sealed record NetworkProbeMetrics(int Attempts, int Replies, double? AverageMs, double? JitterMs,
    double? MinimumMs, double? MaximumMs, double PacketLossPercent);

public sealed record NetworkDiagnosticReport(DateTimeOffset StartedAtUtc, NetworkProbeMetrics Gateway,
    NetworkProbeMetrics PublicEndpoint, double? DnsResolutionMs, string DnsResult);

public sealed record NetworkLoadPhaseMetrics(DateTimeOffset CapturedAtUtc, NetworkProbeMetrics Gateway,
    NetworkProbeMetrics PublicEndpoint);

public sealed record NetworkLoadDiagnosticReport(DateTimeOffset StartedAtUtc, NetworkLoadPhaseMetrics Idle,
    NetworkLoadPhaseMetrics Loaded, NetworkLoadPhaseMetrics? Recovery);

public static class NetworkDiagnosticMetrics
{
    public static double? CalculateLatencyDeltaMs(NetworkProbeMetrics baseline, NetworkProbeMetrics comparison)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(comparison);
        return baseline.AverageMs is double baselineMs && comparison.AverageMs is double comparisonMs
            ? Math.Round(comparisonMs - baselineMs, 2)
            : null;
    }

    /// <summary>Summarizes five or fewer observed ping samples. Jitter is the mean absolute delta between adjacent replies.</summary>
    public static NetworkProbeMetrics Summarize(IReadOnlyList<double?> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(samples), "A amostra precisa conter de 1 a 12 tentativas.");

        double[] replies = samples.Where(value => value.HasValue && double.IsFinite(value.Value) && value.Value >= 0)
            .Select(value => value!.Value).ToArray();
        double? average = replies.Length == 0 ? null : replies.Average();
        double? jitter = replies.Length < 2
            ? null
            : replies.Zip(replies.Skip(1), (current, next) => Math.Abs(next - current)).Average();
        double? minimum = replies.Length == 0 ? null : replies.Min();
        double? maximum = replies.Length == 0 ? null : replies.Max();
        double loss = (samples.Count - replies.Length) * 100d / samples.Count;
        return new NetworkProbeMetrics(samples.Count, replies.Length, average, jitter, minimum, maximum, loss);
    }
}
