namespace Thalita.Core;

/// <summary>One catalog item reduced to what batch UX + Broker routing need. No per-item prompt list.</summary>
public sealed record BatchCatalogItemPlan(
    string Id,
    string Name,
    string Category,
    bool Applies,
    bool StateKnown,
    bool Needed,
    bool IsImplemented,
    bool IsBlockedBlk,
    bool IsHighRisk,
    bool RequiresReboot,
    string RiskLabel,
    string EvidenceLabel,
    string? Reason);

/// <summary>Outcome for one applied step (still executed through Broker; never a single global "all done" claim).</summary>
public enum BatchStepOutcome { Applied, Simulated, AlreadyAtTarget, Blocked, NotImplemented, Incompatible, Failed, Skipped }

public sealed record BatchStepResult(string Id, BatchStepOutcome Outcome, string Message);

/// <summary>Aggregate summary. NOT a claim that everything succeeded; per-step outcomes preserved.</summary>
public sealed record BatchOptimizationSummary(
    string Text,
    int Total,
    int Applied,
    int Simulated,
    int AlreadyAtTarget,
    int Blocked,
    int NotImplemented,
    int Incompatible,
    int Failed,
    int Skipped,
    bool AnyRequiresRestart,
    bool RestorePointCreated);

/// <summary>
/// C-UX: fluid, functional BATCH optimization wizard. Replaces "Etapa N de total" + one confirmation per item with
/// ONE batch confirmation listing impact. Does NOT weaken security: Modo Simulação padrão; real only via elevated
/// trusted Broker; per-operation confirmation inside Broker preserved (NOT removed); BLK-01..24; preflight; restore
/// point; BeforeState/Revert; HMAC. "Aplicar todas" applies only eligible items; NOT Applies=false; NOT implemented;
/// NOT BLK; high-impact flagged; still NOT "all permissions skip protection". No FPS promise.
/// </summary>
public static class BatchOptimizationPlanner
{
    public const int FullCatalogCount = 89; // informational; actual count from CatalogRepository.AllItems

    /// <summary>Universal blocks never applied. (CatalogRepository.BlockedUniversalTweaks BLK-01..24.)</summary>
    public static bool IsUniversalBlock(string id) =>
        id.StartsWith("BLK-", StringComparison.OrdinalIgnoreCase) ||
        CatalogRepository.BlockedUniversalTweaks.Any(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Build plan from catalog evaluation. <paramref name="isImplemented"/> = Broker route; nothing applied here.</summary>
    public static IReadOnlyList<BatchCatalogItemPlan> BuildPlan(
        IEnumerable<CatalogEvaluation> evaluations, Func<string, bool> isImplemented)
    {
        ArgumentNullException.ThrowIfNull(evaluations);
        ArgumentNullException.ThrowIfNull(isImplemented);
        return evaluations.Select(ev =>
        {
            return new BatchCatalogItemPlan(
                ev.Item.Id, ev.Item.Name, ev.Item.Category,
                ev.Applies, ev.StateKnown, ev.Needed,
                IsImplemented: isImplemented(ev.Item.Id) && !IsUniversalBlock(ev.Item.Id),
                IsBlockedBlk: IsUniversalBlock(ev.Item.Id),
                IsHighRisk: ev.Item.Risk >= RiskLevel.Alto,
                ev.Item.RequiresReboot,
                ev.Item.Risk.ToString(), ev.Item.FuncEvidence.ToString() + "/" + ev.Item.GainEvidence.ToString(),
                ev.ReasonIfNot);
        }).ToArray();
    }

    /// <summary>Which items "Aplicar todas" would actually send through Broker. Not Applies=false; not BLK; not unimplemented.</summary>
    public static IReadOnlyList<BatchCatalogItemPlan> SelectableForApplyAll(IEnumerable<BatchCatalogItemPlan> plan, bool includeAlreadyAtTarget = false)
        => plan.Where(p => p.Applies && p.IsImplemented && !p.IsBlockedBlk && (includeAlreadyAtTarget || p.Needed)).ToArray();

    /// <summary>ONE batch confirmation (NOT one per item). Lists impact + high-risk + blocked + reboot + safety. User accepts all. Nothing applied here.</summary>
    public static string BuildBatchConfirmation(IEnumerable<BatchCatalogItemPlan> plan, bool simulationOnly)
    {
        var items = plan.ToArray();
        var toApply = SelectableForApplyAll(items);
        int highRisk = toApply.Count(p => p.IsHighRisk);
        int blocked = items.Count(p => p.IsBlockedBlk || !p.Applies);
        int notImpl = items.Count(p => !p.IsImplemented);
        int reboot = toApply.Count(p => p.RequiresReboot);
        var sb = new System.Text.StringBuilder();
        sb.Append("APLICAR TUDO DE UMA VEZ (uma única confirmação, não ").Append(items.Length).Append(" avisos).").Append('\n');
        sb.Append(simulationOnly ? "Modo SIMULAÇÃO: nada será alterado.\n" : "Aplicação REAL via Broker elevado.\n");
        sb.Append("Itens elegíveis p/ aplicar: ").Append(toApply.Count).Append('/').Append(items.Length).Append('\n');
        sb.Append("Ações de IMPACTO (risco Alto/Crítico/Experimental): ").Append(highRisk).Append('\n');
        sb.Append("Requer reiniciar: ").Append(reboot).Append('\n');
        sb.Append("Não elegíveis (Applies=false / BLK-01..24): ").Append(blocked).Append("  ·  não implementados no Broker: ").Append(notImpl).Append('\n');
        sb.Append("SEGURANÇA NÃO afrouxada: Broker tipado + WinVerifyTrust + MyTali.PublisherThumbprint + MyTali.BrokerExpectedSha256 + %ProgramFiles% + UAC admin; ");
        sb.Append("não aplica nada proibido (Defender real-time, RpcSs, Winmgmt, TrustedInstaller, BLK-01..24, ameaça/crítico/gerenciado/UEFI Locked/HvciLocked, EXP-01 reduz segurança, apps protegidos); ");
        sb.Append("ponto de restauração; BeforeState + Revert; diário HMAC; não promete FPS. ");
        sb.Append("Mesmo aceitando todas, cada ação passa pelo Broker + suas proteções + bloqueios.").Append('\n');
        sb.Append("Você aceita todas as ações elegíveis acima?");
        return sb.ToString();
    }

    /// <summary>Aggregate honest summary from per-step results; never claims global success.</summary>
    public static BatchOptimizationSummary Summarize(IEnumerable<BatchStepResult> results, int total, bool anyRequiresRestart, bool restorePointCreated)
    {
        var r = results.ToArray();
        int applied = r.Count(x => x.Outcome == BatchStepOutcome.Applied);
        int simulated = r.Count(x => x.Outcome == BatchStepOutcome.Simulated);
        int already = r.Count(x => x.Outcome == BatchStepOutcome.AlreadyAtTarget);
        int blocked = r.Count(x => x.Outcome == BatchStepOutcome.Blocked);
        int notImpl = r.Count(x => x.Outcome == BatchStepOutcome.NotImplemented);
        int incompat = r.Count(x => x.Outcome == BatchStepOutcome.Incompatible);
        int failed = r.Count(x => x.Outcome == BatchStepOutcome.Failed);
        int skipped = r.Count(x => x.Outcome == BatchStepOutcome.Skipped);
        string text = $"Total {total} · aplicados {applied} · simulados {simulated} · já ok {already} · bloqueados {blocked} · não implementados {notImpl} · incompatíveis {incompat} · falhas {failed} · pulados {skipped}. " +
            (failed > 0 || blocked > 0 || notImpl > 0 ? "NÃO foi tudo aplicado; revise por etapa." : "Todos os elegíveis concluídos.") +
            (anyRequiresRestart ? " Reiniciar Windows." : "") + (restorePointCreated ? " Ponto de restauração criado." : "");
        return new BatchOptimizationSummary(text, total, applied, simulated, already, blocked, notImpl, incompat, failed, skipped, anyRequiresRestart, restorePointCreated);
    }
}
