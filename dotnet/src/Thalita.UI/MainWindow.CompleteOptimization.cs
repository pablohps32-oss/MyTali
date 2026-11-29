using Thalita.Broker;
using Thalita.Core;
using Thalita.SecurityCore;
using Thalita.WindowsIntegration;

namespace Thalita.UI;

public partial class MainWindow
{
    private bool _useCompleteOptimization = true;
    private bool _completeRunning;
    private bool _completeStop;
    private readonly Dictionary<string, bool> _completeChoices = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<OptimizationOutcome> _completeResults = new();
    private string _completeSummary = "";
    private readonly HashSet<string> _quarantineSelection = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _quarantineFailures = new(StringComparer.OrdinalIgnoreCase);

    private void RenderOptimizationModeSelector()
    {
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (bool complete in new[] { true, false })
        {
            var button = new Button { Content = complete ? "Otimização completa" : "Revisão manual",
                Style = (Style)FindResource(complete == _useCompleteOptimization ? "PrimaryBtn" : "SecondaryBtn"), Margin = new Thickness(0, 0, 8, 6) };
            button.Click += (_, _) => { _useCompleteOptimization = complete; RenderActiveSection(); };
            row.Children.Add(button);
        }
        WorkspacePanel.Children.Add(row);
    }

    private static bool CompleteEligible(CatalogEvaluation item) => item.Applies && item.Needed && BrokerDispatcher.IsCatalogOperationImplemented(item.Item.Id);
    private void RenderCompleteOptimization(SystemSnapshot snap)
    {
        AddSectionCard("Otimização completa", "Analise o computador, revise todos os ajustes e aprove sua seleção em uma única rodada. Os ajustes são verificados e registrados individualmente. Itens de risco alto começam desmarcados.");
        if (!_wizardActive)
        {
            AddSectionCard("Catálogo preservado", $"{CatalogRepository.AllItems.Count} otimizações disponíveis. A análise identifica compatibilidade, necessidade e executor de cada item.");
            AddActionButton("Analisar computador e preparar revisão", ShowIntegrityGateModal);
            return;
        }
        var evaluations = CatalogRepository.Evaluate(snap);
        var targetDefaults = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var evaluation in evaluations)
        {
            string id = evaluation.Item.Id;
            var targets = BrokerDispatcher.OptimizationTargets(id);
            if (!_completeChoices.ContainsKey(id))
                _completeChoices[id] = CompleteEligible(evaluation) && evaluation.StateKnown && evaluation.Item.Risk < RiskLevel.Alto && !targets.Any(targetDefaults.Contains);
            if (_completeChoices[id]) foreach (string target in targets) targetDefaults.Add(target);
        }
        if (_completeSummary.Length > 0) AddSectionCard("Resultado da execução", _completeSummary);
        if (_completeResults.Count > 0) AddExpandableSection("Ver resultados individuais", "Aplicados, simulados ou interrompidos.",
            string.Join("\n", _completeResults.Select(result => $"{result.ItemId}: {(result.Success ? "concluído" : "falhou")} — {result.Message}")));

        int compatible = evaluations.Count(item => item.Applies);
        int necessary = evaluations.Count(item => item.Applies && item.StateKnown && item.Needed);
        var summary = new TextBlock { Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        void UpdateSummary() => summary.Text = $"Catálogo: {evaluations.Count} | Compatíveis: {compatible} | Necessários confirmados: {necessary} | Estado a verificar: {evaluations.Count(item => item.Applies && !item.StateKnown)} | Elegíveis: {evaluations.Count(CompleteEligible)} | Selecionados: {evaluations.Count(item => CompleteEligible(item) && _completeChoices[item.Item.Id])} | Já configurados: {evaluations.Count(item => item.Applies && item.StateKnown && !item.Needed)}";
        UpdateSummary();
        WorkspacePanel.Children.Add(summary);
        var clear = new Button { Content = "Desmarcar todos", Style = (Style)FindResource("SecondaryBtn"), HorizontalAlignment = HorizontalAlignment.Left };
        clear.Click += (_, _) => { foreach (var item in evaluations) _completeChoices[item.Item.Id] = false; RenderActiveSection(); };
        WorkspacePanel.Children.Add(clear);
        foreach (var category in evaluations.GroupBy(item => item.Item.Category))
        {
            var categoryPanel = new StackPanel();
            foreach (var evaluation in category)
            {
                string id = evaluation.Item.Id;
                bool eligible = CompleteEligible(evaluation);
                string reason = !evaluation.Applies ? evaluation.ReasonIfNot ?? "Incompatível" : !evaluation.Needed ? "Já configurado" :
                    !BrokerDispatcher.IsCatalogOperationImplemented(id) ? "Aplicação/reversão não implementada nesta versão" : "Disponível para seleção";
                var check = new CheckBox { Content = $"{id} — {evaluation.Item.Name}", IsChecked = eligible && _completeChoices[id], IsEnabled = eligible,
                    Foreground = (Brush)FindResource("TextPrimary"), Margin = new Thickness(0, 8, 0, 4) };
                check.Checked += (_, _) => { _completeChoices[id] = true; UpdateSummary(); };
                check.Unchecked += (_, _) => { _completeChoices[id] = false; UpdateSummary(); };
                categoryPanel.Children.Add(check);
                categoryPanel.Children.Add(new TextBlock { Text = $"{reason} | Risco: {evaluation.Item.Risk}" + (evaluation.Item.RequiresReboot ? " | Requer reinicialização" : ""),
                    Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap, FontSize = 14 });
                categoryPanel.Children.Add(new Expander { Header = "Estado, mudança, riscos e reversão", Foreground = (Brush)FindResource("TextPrimary"), Margin = new Thickness(0, 4, 0, 8),
                    Content = new TextBlock { Text = $"Estado atual: {evaluation.CurrentStateText}\nMudança: {evaluation.Item.Objective}\nBenefício esperado: {evaluation.Item.ExpectedBenefit}\nEfeitos e riscos: {evaluation.Item.SideEffects}\nComo desfazer: {evaluation.Item.RollbackMethod}\nPré-requisitos: {evaluation.Item.Dependencies}",
                        TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(14, 6, 0, 8) } });
            }
            WorkspacePanel.Children.Add(new Expander { Header = $"{category.Key} ({category.Count()})", IsExpanded = true, Content = categoryPanel,
                Foreground = (Brush)FindResource("TextPrimary"), Margin = new Thickness(0, 12, 0, 12) });
        }
        AddAsyncActionButton(_modeLock.CurrentMode == OperationalMode.Simulacao ? "Simular seleção completa" : "Revisar e aplicar seleção completa", async () =>
        {
            string[] selected = evaluations.Where(item => CompleteEligible(item) && _completeChoices[item.Item.Id]).Select(item => item.Item.Id).ToArray();
            await RunCompleteOptimizationAsync(selected);
        });
        AddAsyncActionButton("Atualizar análise", async () => { await RefreshHardwareAsync(); RenderActiveSection(); });
    }

    private void StopCompleteOptimization_Click(object sender, RoutedEventArgs e)
    {
        if (!_completeRunning) return;
        _completeStop = true;
        BtnStopOptimization.IsEnabled = false;
        TxtOperationProgress.Text = "Parada solicitada; aguardando o ajuste atual terminar.";
    }

    private async Task RunCompleteOptimizationAsync(string[] selected)
    {
        if (_completeRunning || _modeLock.TransactionInProgress || selected.Length == 0) { AppendLog("[Otimização] Selecione pelo menos um ajuste disponível."); return; }
        if (_snapshotIsCached || _snapshotError is not null || _snapshot is null || _lastPreflight is null) { AppendLog("[Otimização] Atualize o diagnóstico antes de continuar."); return; }
        bool simulation = _modeLock.CurrentMode == OperationalMode.Simulacao;
        if (!simulation && !TermsRepository.CanExecuteProtectedOperation(_termsRecord)) { ShowTermsModal(); return; }
        var request = new BrokerRequest(BrokerCommandType.PrepareOptimization, null, _lastSessionId, simulation,
            _wizardGoal is WizardGoal.GamingCompetitivo or WizardGoal.BaixaLatencia ? "Competitivo" : "Essencial", SelectedCatalogIds: selected);
        var localValidation = BrokerDispatcher.ValidateAndDispatch(request with { SimulationOnly = true }, _lastPreflight, _snapshot);
        if (!localValidation.Success) { _completeSummary = localValidation.Message; RenderActiveSection(); return; }
        _modeLock.BeginTransactionSnapshot();
        _completeRunning = true; _completeStop = false; _completeResults.Clear(); _completeSummary = "";
        SetUiLocked(true, "Preparando a seleção aprovada.");
        BtnStopOptimization.Visibility = Visibility.Visible; BtnStopOptimization.IsEnabled = true;
        OperationProgressBar.Visibility = Visibility.Visible; OperationProgressBar.IsIndeterminate = false;
        string? planId = null;
        int index = 0;
        try
        {
            if (!simulation)
            {
                var prepared = await _broker.SendAsync(request, _lastPreflight, _snapshot);
                if (!prepared.Success || prepared.OptimizationPlanId is null) { _completeSummary = prepared.Message; return; }
                planId = prepared.OptimizationPlanId;
            }
            while (index < selected.Length && !_completeStop)
            {
                string id = selected[index];
                TxtLockStatus.Text = $"{(simulation ? "Simulando" : "Aplicando")} {index + 1} de {selected.Length}: {CatalogRepository.AllItems.First(item => item.Id == id).Name}";
                TxtOperationProgress.Text = $"{index} concluído(s) de {selected.Length}";
                OperationProgressBar.Value = index * 100d / selected.Length;
                BrokerResponse response = simulation
                    ? await _broker.SendAsync(new(BrokerCommandType.ApplyCatalogItem, id, _lastSessionId, true, request.Profile), _lastPreflight, _snapshot)
                    : await _broker.SendAsync(new(BrokerCommandType.ContinueOptimization, null, null, false, OptimizationPlanId: planId, ExpectedIndex: index));
                var outcome = simulation ? new OptimizationOutcome(id, response.Success, response.Message) : response.Optimization?.Outcome;
                if (outcome is null) { _completeSummary = response.Message; break; }
                _completeResults.Add(outcome);
                AppendLog($"[Otimização] {outcome.ItemId}: {outcome.Message}");
                index++;
                if (!simulation && response.SessionId is not null && outcome.Success)
                {
                    _lastSessionId = response.SessionId;
                    _completeChoices[id] = false;
                    TxtLastSession.Text = $"Última sessão: {_lastSessionId}";
                    _lastActivityCategory = "Otimização completa";
                    _lastActivityAtUtc = DateTimeOffset.UtcNow;
                    PersistUserSettings(); UpdateOperationalSummary();
                }
                if (!outcome.Success || !response.Success) break;
                await Task.Yield();
            }
            if (_completeStop && !simulation && planId is not null && index < selected.Length)
                await _broker.SendAsync(new(BrokerCommandType.StopOptimization, null, null, false, OptimizationPlanId: planId, ExpectedIndex: index));
            int successes = _completeResults.Count(item => item.Success);
            string detail = _completeSummary;
            _completeSummary = $"{(simulation ? "Simulação" : "Aplicação")}: {successes} concluída(s), {_completeResults.Count - successes} com falha, {selected.Length - index} não iniciada(s)." +
                (_completeStop ? " Interrompida por solicitação do usuário." : "") +
                (!simulation && _completeResults.Any(item => item.Success && CatalogRepository.AllItems.First(entry => entry.Id == item.ItemId).RequiresReboot) ? " Reinicialização pendente para ajustes aplicados." : "") +
                (detail.Length > 0 ? " " + detail : "");
        }
        catch (Exception ex) { _completeSummary = $"Execução interrompida ({ex.GetType().Name}). Confira os resultados e o histórico antes de repetir."; }
        finally
        {
            if (!simulation && _completeResults.Any(item => item.Success))
            {
                try
                {
                    _snapshot = await Task.Run(() => WindowsCollectors.CollectFullSnapshot(includeScheduledStartupTasks: true));
                    _wizardSteps = WizardEngine.BuildSequentialSteps(_snapshot, _wizardGoal);
                    _wizardIndex = 0;
                }
                catch { _snapshotIsCached = true; _snapshotError = "Atualize o inventário para confirmar o resultado das alterações."; }
            }
            _completeRunning = false; _modeLock.EndTransaction();
            BtnStopOptimization.Visibility = Visibility.Collapsed;
            OperationProgressBar.Visibility = Visibility.Collapsed; TxtOperationProgress.Text = "";
            SetUiLocked(false, _completeSummary);
            RenderActiveSection();
        }
    }

    private void RenderQuarantineSelectionActions()
    {
        foreach (var pair in _quarantineFailures) AddSectionCard("Item preservado ou sem confirmação", pair.Value);
        AddAsyncActionButton("Excluir arquivos selecionados", async () =>
        {
            var selected = _quarantineItems.Where(item => item.IntegrityVerified && _quarantineSelection.Contains(item.SessionId + ":" + item.ItemId))
                .Select(item => new QuarantineReference(item.ItemId, item.SessionId)).ToArray();
            if (selected.Length == 0) { AppendLog("[Quarentena] Selecione arquivos com integridade confirmada."); return; }
            if (selected.Length > BrokerDispatcher.MaximumSelectedQuarantineItems)
            { AppendLog("[Quarentena] Para excluir mais de 256 arquivos, use Excluir todos os itens confirmados ou reduza a seleção."); return; }
            if (_modeLock.CurrentMode != OperationalMode.AplicacaoReal || _lastPreflight is null || _snapshot is null || _snapshotIsCached || _snapshotError is not null)
            { AppendLog("[Quarentena] Ative Aplicação real e atualize o diagnóstico antes de excluir."); return; }
            if (!TermsRepository.CanExecuteProtectedOperation(_termsRecord)) { ShowTermsModal(); return; }
            _modeLock.BeginTransactionSnapshot(); SetUiLocked(true, "Conferindo os arquivos selecionados da quarentena.");
            try
            {
                var response = await _broker.SendAsync(new(BrokerCommandType.PurgeQuarantineSelection, null, null, false, SelectedQuarantine: selected), _lastPreflight, _snapshot);
                AppendLog(response.Message);
                RecordQuarantineResults(response);
                if (response.QuarantineItems is not null) { _quarantineItems = response.QuarantineItems; _quarantineError = null; }
                else await RefreshQuarantineInventoryWithActiveBrokerAsync();
            }
            catch (Exception ex) { AppendLog($"[Quarentena] Operação sem confirmação ({ex.GetType().Name}). Atualize a lista e confira o histórico antes de repetir."); }
            finally { _modeLock.EndTransaction(); SetUiLocked(false); RenderActiveSection(); }
        });
    }

    private void RecordQuarantineResults(BrokerResponse response)
    {
        _quarantineFailures.Clear();
        foreach (var result in response.QuarantineResults ?? Array.Empty<QuarantineActionResult>())
        {
            string key = result.SessionId + ":" + result.ItemId;
            if (result.Success) _quarantineSelection.Remove(key);
            else _quarantineFailures[key] = (_quarantineItems.FirstOrDefault(item => item.ItemId == result.ItemId && item.SessionId == result.SessionId)?.FileName ?? result.ItemId) + ": " + result.Message;
            AppendLog($"[Quarentena] {result.ItemId}: {result.Message}");
        }
        if (response.QuarantineResults is not null && response.QuarantineItems is null)
        {
            _quarantineItems = Array.Empty<QuarantineFileSummary>();
            _quarantineError = "A lista anterior foi retirada porque não foi possível confirmar o estado após a operação. Atualize a quarentena; os resultados individuais permanecem acima.";
        }
    }
}
