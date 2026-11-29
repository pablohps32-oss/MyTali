namespace Thalita.Core;

/// <summary>Observed current, maximum and arithmetic mean over a bounded set of valid temperature samples.</summary>
public sealed record TemperatureSampleSummary(double CurrentC, double MaximumC, double AverageC, int SampleCount);
public sealed record TemperatureAccumulatorSample(DateTimeOffset CapturedAtUtc, double TemperatureC, string Source);

/// <summary>Thread-safe, bounded collector that ignores invalid and duplicate/out-of-order temperature samples.</summary>
public sealed class TemperatureSampleAccumulator
{
    private readonly object _gate = new();
    private readonly Queue<TemperatureAccumulatorSample> _samples = new();
    private readonly int _maximumSamples;
    private DateTimeOffset _lastCapturedAtUtc;
    private double _sumC;
    private double? _maximumC;
    private double _currentC;

    public TemperatureSampleAccumulator(int maximumSamples)
    {
        if (maximumSamples < 1) throw new ArgumentOutOfRangeException(nameof(maximumSamples));
        _maximumSamples = maximumSamples;
    }

    public bool TryAdd(DateTimeOffset capturedAtUtc, double temperatureC, string? source = null)
    {
        if (!TemperatureSampleSummaryPolicy.IsValid(temperatureC)) return false;
        lock (_gate)
        {
            if (capturedAtUtc <= _lastCapturedAtUtc) return false;
            _lastCapturedAtUtc = capturedAtUtc;
            _samples.Enqueue(new TemperatureAccumulatorSample(capturedAtUtc, temperatureC, source ?? string.Empty));
            _sumC += temperatureC;
            _currentC = temperatureC;
            _maximumC = Math.Max(_maximumC ?? temperatureC, temperatureC);
            while (_samples.Count > _maximumSamples)
            {
                TemperatureAccumulatorSample removed = _samples.Dequeue();
                _sumC -= removed.TemperatureC;
                if (_maximumC == removed.TemperatureC)
                    _maximumC = _samples.Count == 0 ? null : _samples.Max(sample => sample.TemperatureC);
            }
            return true;
        }
    }

    public TemperatureSampleSummary? Summarize(double? currentC = null)
    {
        lock (_gate)
        {
            if (_samples.Count == 0 || _maximumC is not double maximum) return null;
            double current = currentC is double suppliedCurrent && TemperatureSampleSummaryPolicy.IsValid(suppliedCurrent)
                ? suppliedCurrent
                : _currentC;
            return new TemperatureSampleSummary(Math.Round(current, 1), Math.Round(maximum, 1),
                Math.Round(_sumC / _samples.Count, 1), _samples.Count);
        }
    }

    public IReadOnlyList<TemperatureAccumulatorSample> SnapshotSamples()
    {
        lock (_gate) return _samples.ToArray();
    }
}

public static class TemperatureSampleSummaryPolicy
{
    public static string FormatSampleCount(int sampleCount) =>
        $"{sampleCount} {(sampleCount == 1 ? "amostra" : "amostras")}";

    public static TemperatureSampleSummary? Summarize(IEnumerable<double> source, double? currentC = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        double[] values = source
            .Where(IsValid)
            .ToArray();
        if (values.Length == 0) return null;

        double current = currentC is double currentValue && IsValid(currentValue)
            ? currentValue
            : values[^1];
        return new TemperatureSampleSummary(
            Math.Round(current, 1),
            Math.Round(values.Max(), 1),
            Math.Round(values.Average(), 1),
            values.Length);
    }

    public static bool IsValid(double value) => double.IsFinite(value) && value is >= -40 and <= 200;
}
