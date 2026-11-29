namespace Thalita.Core;

/// <summary>One progress update. Percent is null when not measurable -> show "indeterminado" + current step; never invent %.</summary>
public sealed record OperationProgressReport(
    string Label,
    int? Step,
    int? TotalSteps,
    double? Percent,
    string Status,
    string? EstimateRemaining,
    DateTimeOffset AtUtc);

/// <summary>Snapshot for display next to elapsed time.</summary>
public sealed record OperationProgressSnapshot(
    string ElapsedText,
    string ProgressText,
    int? Step,
    int? TotalSteps,
    double? Percent,
    bool IsIndeterminate,
    bool Cancellable,
    bool Cancelled);

/// <summary>
/// C5: honest progress next to a cronometer. Indeterminate when % can't be measured; step X of N shown; no fake %;
/// cancellable; nothing hidden. Pure + testable.
/// </summary>
public sealed class OperationProgressTracker
{
    private readonly object _gate = new();
    private readonly DateTimeOffset _startedUtc;
    private readonly List<string> _log = new();
    private int? _totalSteps;
    private int _step;
    private double? _percent;
    private string _status = "preparando";
    private string? _estimateRemaining;
    private bool _cancellable;
    private bool _cancelled;

    public OperationProgressTracker(string label, int? totalSteps = null, bool cancellable = false, DateTimeOffset? startedUtc = null)
    {
        Label = label;
        _totalSteps = totalSteps is int t && t > 0 ? t : null;
        _cancellable = cancellable;
        _startedUtc = startedUtc ?? DateTimeOffset.UtcNow;
    }

    public string Label { get; }
    public event Action<OperationProgressReport>? ProgressChanged;

    public void SetTotalSteps(int total) { lock (_gate) _totalSteps = total > 0 ? total : null; Emit(); }

    /// <summary>Advance one step. percent optional; if null and total known, derive from step; if can't derive, indeterminate.</summary>
    public void Advance(string? status = null, double? percent = null, string? estimateRemaining = null)
    {
        lock (_gate)
        {
            _step++;
            _status = status ?? _status;
            _percent = percent ?? DerivePercentLocked();
            _estimateRemaining = estimateRemaining;
        }
        Emit();
    }

    public void Report(string status, double? percent = null, int? step = null, int? totalSteps = null, string? estimateRemaining = null)
    {
        lock (_gate)
        {
            _status = status;
            if (totalSteps is int t && t > 0) _totalSteps = t;
            if (step is int s && s >= 0) _step = s;
            _percent = percent ?? DerivePercentLocked();
            _estimateRemaining = estimateRemaining;
        }
        Emit();
    }

    public void Cancel()
    {
        lock (_gate) { _cancelled = true; _status = "cancelando…"; }
        Emit();
    }

    public IReadOnlyList<string> Log { get { lock (_gate) return _log.ToArray(); } }

    public OperationProgressSnapshot Snapshot(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            TimeSpan elapsed = nowUtc - _startedUtc;
            string elapsedText = elapsed.TotalSeconds < 60
                ? $"{elapsed.TotalSeconds:0} s"
                : $"{(int)elapsed.TotalMinutes:0}:{elapsed.Seconds:00}";
            bool indeterminate = _percent is null;
            string progress = indeterminate
                ? (_totalSteps is int tt
                    ? $"indeterminado · etapa {_step} de {tt}"
                    : $"indeterminado · etapa {_step}")
                : $"{_percent!.Value:0}%" + (_totalSteps is int t ? $" · etapa {_step} de {t}" : "");
            if (!string.IsNullOrWhiteSpace(_status)) progress += $" · {_status}";
            if (!string.IsNullOrWhiteSpace(_estimateRemaining)) progress += $" · restam ~{_estimateRemaining}";
            return new OperationProgressSnapshot(
                $"Tempo decorrido: {elapsedText}", progress, _step, _totalSteps, _percent, indeterminate, _cancellable, _cancelled);
        }
    }

    private double? DerivePercentLocked()
    {
        if (_totalSteps is int total && total > 0)
            return Math.Clamp(100.0 * _step / total, 0, 100);
        return null; // cannot measure -> indeterminate, never invented
    }

    private void Emit()
    {
        OperationProgressReport report;
        lock (_gate)
        {
            report = new OperationProgressReport(Label, _step, _totalSteps, _percent, _status, _estimateRemaining, DateTimeOffset.UtcNow);
            _log.Add($"[{report.AtUtc:HH:mm:ss}] {_status} " + (report.Percent is double p ? $"{p:0}%" : "indeterminado") +
                (report.TotalSteps is int t ? $" ({report.Step}/{t})" : ""));
        }
        ProgressChanged?.Invoke(report);
    }
}
