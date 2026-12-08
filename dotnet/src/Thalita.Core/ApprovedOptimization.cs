namespace Thalita.Core;

public sealed record OptimizationOutcome(string ItemId, bool Success, string Message, BatchStepOutcome? Disposition = null)
{
    public bool CanContinue => Success || Disposition is BatchStepOutcome.AlreadyAtTarget or BatchStepOutcome.Incompatible or BatchStepOutcome.Skipped;
}
public enum OptimizationRunState { Ready, Running, Completed, Failed, Stopped }

/// <summary>An immutable selection with an at-most-once cursor; cancellation takes effect between operations.</summary>
public sealed class ApprovedOptimization
{
    private readonly string[] _ids;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile bool _stop;
    public ApprovedOptimization(IEnumerable<string> ids)
    {
        _ids = ids.ToArray();
        if (_ids.Length is < 1 or > 89 || _ids.Any(string.IsNullOrWhiteSpace) ||
            _ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() != _ids.Length)
            throw new ArgumentException("A seleção precisa conter de 1 a 89 identificadores únicos.", nameof(ids));
        ItemIds = Array.AsReadOnly(_ids);
    }
    public IReadOnlyList<string> ItemIds { get; }
    public int NextIndex { get; private set; }
    public OptimizationRunState State { get; private set; } = OptimizationRunState.Ready;
    public void RequestStop() => _stop = true;
    public async Task<OptimizationOutcome?> ExecuteNextAsync(int expectedIndex, Func<string, Task<OptimizationOutcome>> execute)
    {
        await _gate.WaitAsync();
        try
        {
            if (expectedIndex != NextIndex) throw new InvalidOperationException("A etapa recebida já foi processada ou está fora de ordem.");
            if (State is OptimizationRunState.Completed or OptimizationRunState.Failed or OptimizationRunState.Stopped) return null;
            if (_stop) { State = OptimizationRunState.Stopped; return null; }
            State = OptimizationRunState.Running;
            string id = _ids[NextIndex];
            OptimizationOutcome result;
            try { result = await execute(id); }
            catch (Exception ex) { result = new(id, false, $"A operação foi interrompida ({ex.GetType().Name}); confira o histórico antes de repetir."); }
            if (result.ItemId != id) result = new(id, false, "Resposta não corresponde ao ajuste autorizado; execução interrompida.");
            NextIndex++;
            State = !result.CanContinue ? OptimizationRunState.Failed : _stop ? OptimizationRunState.Stopped :
                NextIndex == _ids.Length ? OptimizationRunState.Completed : OptimizationRunState.Ready;
            return result;
        }
        finally { _gate.Release(); }
    }
}
