using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class OperationProgressTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IndeterminateWhenPercentNotMeasurable()
    {
        var t = new OperationProgressTracker("x", startedUtc: T0);
        t.Report("trabalhando");
        var snap = t.Snapshot(T0.AddSeconds(5));
        Assert.True(snap.IsIndeterminate);
        Assert.Null(snap.Percent);
        Assert.Contains("indeterminado", snap.ProgressText);
    }

    [Fact]
    public void StepXOfNShown()
    {
        var t = new OperationProgressTracker("x", totalSteps: 4, startedUtc: T0);
        t.Advance("etapa 1");
        var snap = t.Snapshot(T0.AddSeconds(2));
        Assert.Equal(1, snap.Step);
        Assert.Equal(4, snap.TotalSteps);
        Assert.Equal(25, snap.Percent);
        Assert.Contains("etapa 1 de 4", snap.ProgressText);
    }

    [Fact]
    public void NoFakePercentWhenTotalUnknown()
    {
        var t = new OperationProgressTracker("x", startedUtc: T0);
        t.Advance("a");
        t.Advance("b");
        var snap = t.Snapshot(T0);
        Assert.Null(snap.Percent);
        Assert.Equal(2, snap.Step);
    }

    [Fact]
    public void ElapsedShownNextToProgress()
    {
        var t = new OperationProgressTracker("x", totalSteps: 2, startedUtc: T0);
        var snap = t.Snapshot(T0.AddSeconds(90));
        Assert.StartsWith("Tempo decorrido:", snap.ElapsedText);
    }

    [Fact]
    public void CancellableFlagAndCancelState()
    {
        var t = new OperationProgressTracker("x", cancellable: true, startedUtc: T0);
        t.Cancel();
        var snap = t.Snapshot(T0);
        Assert.True(snap.Cancellable);
        Assert.True(snap.Cancelled);
    }

    [Fact]
    public void EverythingIsLogged()
    {
        var t = new OperationProgressTracker("x", startedUtc: T0);
        t.Report("um"); t.Advance("dois");
        Assert.NotEmpty(t.Log);
    }
}
