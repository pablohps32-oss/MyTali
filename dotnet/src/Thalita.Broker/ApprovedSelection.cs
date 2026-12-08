using System.Collections.Concurrent;
using Thalita.Core;
using Thalita.SecurityCore;
using Thalita.WindowsIntegration;

namespace Thalita.Broker;

public static partial class BrokerDispatcher
{
    public const int MaximumSelectedQuarantineItems = 256;
    private sealed record Plan(ApprovedOptimization Run, string Session, string Profile, DateTimeOffset Expires);
    private static readonly ConcurrentDictionary<string, Plan> Plans = new(StringComparer.Ordinal);
    public static IReadOnlyList<string> OptimizationTargets(string id)
    {
        if (IsHighPerformancePowerPlanItem(id)) return new[] { "power:high-performance" };
        if (CatalogRegistryMap.TryGetValue(id, out var target)) return new[] { target.Path + "\\" + target.Name };
        if (CatalogRegistryBatchMap.TryGetValue(id, out var targets)) return targets.Select(item => item.Path + "\\" + item.Name).ToArray();
        return new[] { "catalog:" + id };
    }

    public static bool CanSelectCatalogItemInBulk(CatalogEvaluation evaluation) =>
        GetCatalogActionReadiness(evaluation) == CatalogActionReadiness.ReadyForTest &&
        evaluation.Item.Risk < RiskLevel.Alto && !evaluation.Item.RequiresBenchmark &&
        evaluation.Item.Id is not ("GAM-04" or "NET-04" or "EXP-05" or "EXM-A1-MPO-FLIP" or "EXM-A1-BIOMETRICS") &&
        (!evaluation.Item.Id.StartsWith("EXM-", StringComparison.Ordinal) || evaluation.Item.Id == "EXM-A1-TRANSPARENCY");

    public static IReadOnlyList<string> SelectBulkOptimizationItems(IEnumerable<CatalogEvaluation> evaluations)
    {
        var selected = new List<string>();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var evaluation in evaluations.Where(CanSelectCatalogItemInBulk))
        {
            var itemTargets = OptimizationTargets(evaluation.Item.Id);
            if (itemTargets.Any(targets.Contains)) continue;
            selected.Add(evaluation.Item.Id);
            targets.UnionWith(itemTargets);
        }
        return selected;
    }

    private static bool IsSelectionCommand(BrokerCommandType command) => command is BrokerCommandType.PrepareOptimization or
        BrokerCommandType.ContinueOptimization or BrokerCommandType.StopOptimization or BrokerCommandType.PurgeQuarantineSelection;

    private static BrokerResponse ValidateSelectionRequest(BrokerRequest req, PreflightReport? preflight,
        SystemSnapshot? snapshot, bool userConsent)
    {
        if (req.TargetId is not null || req.OperationId is not null || req.StartupServiceStartMode is not null || req.ScheduledTaskEnabled is not null)
            return new(false, "A seleção não aceita parâmetros de outra operação.");
        if (req.Command is BrokerCommandType.ContinueOptimization or BrokerCommandType.StopOptimization)
        {
            if (req.SimulationOnly || req.SelectedCatalogIds is not null || req.SelectedQuarantine is not null || req.SessionId is not null ||
                req.Profile != "Essencial" || !Guid.TryParseExact(req.OptimizationPlanId, "N", out _) || req.ExpectedIndex is not >= 0)
                return new(false, "Identificação ou posição da execução inválida.");
            return new(userConsent, userConsent ? "Solicitação validada." : "A execução exige o Broker autorizado.");
        }
        if (!IsValidProfile(req.Profile) || req.OptimizationPlanId is not null || req.ExpectedIndex is not null)
            return new(false, "Parâmetros da seleção inválidos.");
        if (req.Command == BrokerCommandType.PurgeQuarantineSelection)
        {
            if (req.SessionId is not null || req.SelectedCatalogIds is not null || req.SelectedQuarantine is not { Count: > 0 and <= MaximumSelectedQuarantineItems } selected ||
                selected.Any(item => item is null || !IsValidSessionId(item.SessionId) || item.ItemId is not { Length: 64 } || !item.ItemId.All(Uri.IsHexDigit)) ||
                selected.Select(item => item.SessionId + ":" + item.ItemId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != selected.Count)
                return new(false, "Seleção de quarentena inválida.");
            return ValidateAndDispatch(new(BrokerCommandType.PurgeQuarantineAll, null, null, req.SimulationOnly, req.Profile), preflight, snapshot, userConsent);
        }
        if (req.SelectedQuarantine is not null || req.SelectedCatalogIds is not { Count: > 0 and <= 89 } ids ||
            ids.Any(string.IsNullOrWhiteSpace) || ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ids.Count)
            return new(false, "Selecione de 1 a 89 identificadores únicos do catálogo.");
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in ids)
        {
            var result = ValidateAndDispatch(new(BrokerCommandType.ApplyCatalogItem, id, req.SessionId, req.SimulationOnly, req.Profile), preflight, snapshot, userConsent);
            if (!result.Success && !GetBatchOutcome(id, result).CanContinue)
            {
                var item = CatalogRepository.AllItems.FirstOrDefault(entry => entry.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                return new(false, $"Seleção recusada em {item?.DisplayName() ?? id}: {result.Message}");
            }
            foreach (string target in OptimizationTargets(id))
                if (!targets.Add(target)) return new(false, "Há ajustes que alteram o mesmo alvo. Escolha uma opção para cada alvo antes de confirmar.");
        }
        return new(true, req.SimulationOnly ? "Seleção validada em simulação; nenhuma alteração foi feita." : "Seleção validada.");
    }

    public static OptimizationOutcome GetBatchOutcome(string id, BrokerResponse response) =>
        new(id, response.Success, response.Message, response.CatalogOutcome);

    private static async Task<BrokerResponse> ExecuteSelectionRequestAsync(BrokerRequest req)
    {
        if (!OperatingSystem.IsWindows()) return new(false, "O Broker requer Windows.");
        if (req.Command is BrokerCommandType.ContinueOptimization or BrokerCommandType.StopOptimization)
        {
            var validation = ValidateSelectionRequest(req, null, null, true);
            if (!validation.Success) return validation;
            if (!Plans.TryGetValue(req.OptimizationPlanId!, out var plan) || plan.Expires < DateTimeOffset.UtcNow)
                return new(false, "A autorização expirou ou não pertence a esta sessão do Broker. Revise a seleção novamente.");
            if (req.Command == BrokerCommandType.StopOptimization) plan.Run.RequestStop();
            try
            {
                var outcome = await plan.Run.ExecuteNextAsync(req.ExpectedIndex!.Value, async id =>
                {
                    var result = await ExecuteAuthorizedCoreAsync(new(BrokerCommandType.ApplyCatalogItem, id, plan.Session, false, plan.Profile), approvedSelection: true);
                    return GetBatchOutcome(id, result);
                });
                var receipt = new OptimizationReceipt(plan.Run.NextIndex, plan.Run.ItemIds.Count, plan.Run.State, outcome);
                if (plan.Run.State is OptimizationRunState.Completed or OptimizationRunState.Stopped or OptimizationRunState.Failed)
                    Plans.TryRemove(req.OptimizationPlanId!, out _);
                return new(outcome?.CanContinue ?? plan.Run.State == OptimizationRunState.Stopped,
                    outcome?.Message ?? "Execução interrompida entre ajustes; nenhuma nova alteração foi iniciada.", plan.Session,
                    OptimizationPlanId: req.OptimizationPlanId, Optimization: receipt);
            }
            catch (InvalidOperationException ex) { return new(false, ex.Message, plan.Session); }
        }
        try
        {
            req = req with { SelectedCatalogIds = req.SelectedCatalogIds?.ToArray(), SelectedQuarantine = req.SelectedQuarantine?.ToArray() };
            var preflight = WindowsCollectors.RunPreflightCheck();
            var snapshot = req.Command == BrokerCommandType.PrepareOptimization ? WindowsCollectors.CollectFullSnapshot(preflight) : null;
            var validation = ValidateSelectionRequest(req, preflight, snapshot, true);
            if (!validation.Success || req.SimulationOnly) return validation;
            if (req.Command == BrokerCommandType.PurgeQuarantineSelection)
                return await ExecuteSelectedQuarantineAsync(req, preflight);
            var items = req.SelectedCatalogIds!.Select(id => CatalogRepository.AllItems.First(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ForDisplay()).ToArray();
            string text = $"Aplicar os {items.Length} ajustes selecionados na prévia?\n\n" +
                string.Join("\n", items.GroupBy(item => item.Category).Select(group => group.Key + ": " + string.Join(", ", group.Select(item => item.Name)))) +
                $"\n\nAjustes de risco alto ou crítico: {items.Count(item => item.Risk >= RiskLevel.Alto)}. Ajustes que exigem reinicialização: {items.Count(item => item.RequiresReboot)}.\n" +
                string.Join("\n", items.Where(item => item.Risk >= RiskLevel.Alto).Select(item => $"Atenção: {item.Name}")) + "\n" +
                "Cada ajuste será revalidado. Itens já configurados ou sem pré-requisito serão pulados. Ajustes de alto risco exigem confirmação individual. Uma falha de aplicação interrompe a execução. Continuar?";
            if (ShowBrokerConfirmation(IntPtr.Zero, text, "My Tali — Otimização completa", MessageBoxYesNo | MessageBoxIconWarning | MessageBoxDefaultButtonNo | MessageBoxSetForeground | MessageBoxTopMost) != MessageBoxYes)
                return new(false, "Otimização cancelada antes de iniciar.");
            foreach (var old in Plans.Where(pair => pair.Value.Expires < DateTimeOffset.UtcNow).ToArray()) Plans.TryRemove(old.Key, out _);
            if (Plans.Count >= 8) return new(false, "Encerre a revisão anterior antes de iniciar outra execução.");
            string token = Guid.NewGuid().ToString("N");
            string session = req.SessionId ?? $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
            var run = new ApprovedOptimization(req.SelectedCatalogIds!);
            Plans[token] = new(run, session, req.Profile, DateTimeOffset.UtcNow.AddMinutes(30));
            return new(true, "Seleção autorizada para esta execução.", session, OptimizationPlanId: token,
                Optimization: new(0, items.Length, run.State, null));
        }
        catch (Exception ex) { return new(false, $"A operação foi interrompida ({ex.GetType().Name}). Confira o histórico e atualize o estado antes de tentar novamente; alterações anteriores podem ter sido concluídas."); }
    }

    private static async Task<BrokerResponse> ExecuteSelectedQuarantineAsync(BrokerRequest req, PreflightReport preflight)
    {
        SysRootAclGuard.InitializeSysRoot(SysRoot);
        var inventory = await new WalQuarantineManager(SysRoot).GetInventoryAsync();
        var wanted = req.SelectedQuarantine!.Select(item => item.SessionId + ":" + item.ItemId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = inventory.Where(item => wanted.Contains(item.SessionId + ":" + item.ItemId)).ToArray();
        if (selected.Length != wanted.Count || selected.Any(item => !item.IntegrityVerified))
            return new(false, "A seleção contém itens ausentes ou sem integridade confirmada. Atualize a lista e revise a seleção.", QuarantineItems: inventory);
        if (ShowBrokerConfirmation(IntPtr.Zero, BuildPurgeAllConfirmation(selected).Replace("todos os", "os selecionados:"),
            "My Tali — Excluir arquivos selecionados", MessageBoxYesNo | MessageBoxIconWarning | MessageBoxDefaultButtonNo | MessageBoxSetForeground | MessageBoxTopMost) != MessageBoxYes)
            return new(false, "Exclusão cancelada; nenhum arquivo foi apagado.");
        return await PurgeConfirmedSelectionAsync(selected, req.Profile, DpapiKeyStore.LoadOrCreateKey(SysRoot), preflight);
    }

    private static async Task<BrokerResponse> PurgeConfirmedSelectionAsync(IReadOnlyList<QuarantineFileSummary> items,
        string profile, byte[] key, PreflightReport preflight)
    {
        var results = new List<QuarantineActionResult>();
        foreach (var item in items)
        {
            BrokerResponse result;
            try { result = await ExecutePurgeQuarantineAsync(item, profile, key, preflight); }
            catch (Exception ex) { result = new(false, $"Arquivo preservado ou resultado não confirmado ({ex.GetType().Name}). Consulte o histórico."); }
            results.Add(new(item.ItemId, item.SessionId, result.Success, result.Message));
        }
        int deleted = results.Count(result => result.Success);
        IReadOnlyList<QuarantineFileSummary> remaining;
        try { remaining = await new WalQuarantineManager(SysRoot).GetInventoryAsync(); }
        catch (Exception ex)
        {
            return new(false, $"Exclusão: {deleted} concluída(s), {results.Count - deleted} com falha ou sem confirmação. A lista final não pôde ser atualizada ({ex.GetType().Name}); consulte os resultados individuais e atualize antes de repetir.",
                Preflight: preflight, QuarantineResults: results);
        }
        return new(results.Count > 0 && deleted == results.Count,
            $"Exclusão: {deleted} concluída(s), {results.Count - deleted} com falha ou sem confirmação. Confira os resultados individuais.",
            Preflight: preflight, QuarantineItems: remaining, QuarantineResults: results);
    }
}
