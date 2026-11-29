using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class BatchOptimizationPlannerTests
{
    private static CatalogEvaluation Ev(string id, bool applies = true, bool needed = true, bool stateKnown = true, RiskLevel risk = RiskLevel.Baixo)
    {
        var item = new CatalogItem(id, id, "c", "o", "t", "hw", "os", "a", "r", "d", risk, EvidenceGrade.A, EvidenceGrade.A, "b", "s", false, false);
        return new CatalogEvaluation(item, applies, null, needed, "x") { StateKnown = stateKnown };
    }

    [Fact]
    public void BuildsPlanWithoutApplying()
    {
        var evals = new[] { Ev("ESS-01"), Ev("BLK-03", applies: true), Ev("X", applies: false) };
        var plan = BatchOptimizationPlanner.BuildPlan(evals, _ => true);
        Assert.Equal(3, plan.Count);
        Assert.True(plan.Single(p => p.Id == "BLK-03").IsBlockedBlk);
    }

    [Fact]
    public void ApplyAllSelectsOnlyEligible_NotBlockedNotUnimplementedNotInapplicable()
    {
        var evals = new[] { Ev("ESS-01"), Ev("EXP-01", risk: RiskLevel.Alto), Ev("BLK-01"), Ev("NET-01"), Ev("Z", applies: false) };
        var plan = BatchOptimizationPlanner.BuildPlan(evals, id => id != "NET-01");
        var sel = BatchOptimizationPlanner.SelectableForApplyAll(plan);
        Assert.DoesNotContain(sel, p => p.IsBlockedBlk);
        Assert.DoesNotContain(sel, p => !p.IsImplemented);
        Assert.DoesNotContain(sel, p => !p.Applies);
        Assert.Contains(sel, p => p.Id == "EXP-01"); // high-risk eligible but flagged
    }

    [Fact]
    public void OneBatchConfirmationNot89Warnings_SecurityNotRelaxed()
    {
        var evals = Enumerable.Range(0, 89).Select(i => Ev($"X-{i}")).ToArray();
        var plan = BatchOptimizationPlanner.BuildPlan(evals, _ => true);
        string conf = BatchOptimizationPlanner.BuildBatchConfirmation(plan, simulationOnly: false);
        Assert.Contains("não 89 avisos", conf);
        Assert.Contains("uma única confirmação", conf);
        Assert.Contains("BLK-01..24", conf);
        Assert.Contains("WinVerifyTrust", conf);
        Assert.Contains("Broker", conf);
        Assert.Contains("restauração", conf, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SimulationModeNoted()
    {
        var plan = BatchOptimizationPlanner.BuildPlan(new[] { Ev("ESS-01") }, _ => true);
        Assert.Contains("SIMULAÇÃO", BatchOptimizationPlanner.BuildBatchConfirmation(plan, simulationOnly: true));
    }

    [Fact]
    public void SummaryIsHonest_NeverGlobalSuccessClaim()
    {
        var results = new[]
        {
            new BatchStepResult("a", BatchStepOutcome.Applied, ""),
            new BatchStepResult("b", BatchStepOutcome.Blocked, ""),
            new BatchStepResult("c", BatchStepOutcome.Failed, ""),
            new BatchStepResult("d", BatchStepOutcome.NotImplemented, "")
        };
        var s = BatchOptimizationPlanner.Summarize(results, total: 4, anyRequiresRestart: true, restorePointCreated: true);
        Assert.False(string.IsNullOrWhiteSpace(s.Text));
        Assert.Equal(1, s.Applied); Assert.Equal(1, s.Blocked); Assert.Equal(1, s.Failed); Assert.Equal(1, s.NotImplemented);
        Assert.Contains("NÃO foi tudo aplicado", s.Text);
    }
}
