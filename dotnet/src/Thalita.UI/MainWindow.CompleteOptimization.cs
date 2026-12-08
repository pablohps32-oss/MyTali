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

    private static bool CompleteEligible(CatalogEvaluation item) =>
        BrokerDispatcher.GetCatalogActionReadiness(item) == CatalogActionReadiness.ReadyForTest;

    private static string DescribeOptimizationOutcome(OptimizationOutcome item) => item.Disposition switch
    {
        BatchStepOutcome.AlreadyAtTarget => "já configurado",
        BatchStepOutcome.Incompatible or BatchStepOutcome.Skipped => "pulado",
        _ => item.Success ? "concluído" : "falhou"
    };

    private void RenderCompleteOptimization(SystemSnapshot snap)
    {
        AddSectionCard("Otimização completa", "Selecione os ajustes para executar em uma rodada. Preferências avançadas e testes A/B podem ser selecionados individualmente.");
        if (!_wizardActive)
        {
            AddSectionCard("Catálogo preservado", $"{CatalogRepository.AllItems.Count} otimizações disponíveis. A análise identifica compatibilidade, necessidade e executor de cada item.");
            AddActionButton("Analisar computador e preparar revisão", ShowIntegrityGateModal);
            return;
        }
        var evaluations = CatalogRepository.Evaluate(snap).Select(item => item.ForDisplay()).ToArray();
        var eligible = evaluations.Where(CompleteEligible).ToArray();
        var bulk = BrokerDispatcher.SelectBulkOptimizationItems(evaluations);
        var defaults = BrokerDispatcher.SelectBulkOptimizationItems(eligible.Where(item => item.StateKnown)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var evaluation in evaluations)
        {
            string id = evaluation.Item.Id;
            if (!CompleteEligible(evaluation)) _completeChoices[id] = false;
            else _completeChoices.TryAdd(id, defaults.Contains(id));
        }

        bool simulation = _modeLock.CurrentMode == OperationalMode.Simulacao;
        var summary = new TextBlock { Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        int configured = evaluations.Count(item => item.StateKnown && BrokerDispatcher.GetCatalogActionReadiness(item) == CatalogActionReadiness.AlreadyAtTarget);
        int toVerify = eligible.Count(item => !item.StateKnown);
        int unavailable = evaluations.Length - eligible.Length - configured;
        var checks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        var targetMap = eligible.ToDictionary(item => item.Item.Id,
            item => BrokerDispatcher.OptimizationTargets(item.Item.Id), StringComparer.OrdinalIgnoreCase);
        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        Button AddBatchButton(string label, string style)
        {
            var button = new Button { Content = label, Style = (Style)FindResource(style), Margin = new Thickness(0, 0, 8, 6) };
            actions.Children.Add(button);
            return button;
        }
        var applyAll = AddBatchButton(simulation ? "Simular todos em lote" : "Revisar e aplicar todos em lote", "PrimaryBtn");
        var applySelection = AddBatchButton(simulation ? "Simular seleção" : "Revisar e aplicar seleção", "SecondaryBtn");
        var selectAll = AddBatchButton("Selecionar todos do lote", "SecondaryBtn");
        var clear = AddBatchButton("Desmarcar todos", "SecondaryBtn");
        applyAll.IsEnabled = selectAll.IsEnabled = bulk.Count > 0;
        void UpdateSummary()
        {
            int selected = eligible.Count(item => _completeChoices[item.Item.Id]);
            applySelection.IsEnabled = clear.IsEnabled = selected > 0;
            summary.Text = $"Catálogo: {evaluations.Length} | Disponíveis: {eligible.Length} ({toVerify} a verificar) | No lote: {bulk.Count} | Selecionados: {selected} | Já configurados: {configured} | Indisponíveis: {unavailable}";
        }
        void MarkOnly(IReadOnlyList<string> ids)
        {
            var wanted = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (id, check) in checks) check.IsChecked = wanted.Contains(id);
        }
        applyAll.Click += async (_, _) =>
        {
            MarkOnly(bulk);
            await RunCompleteOptimizationAsync(bulk.ToArray());
        };
        applySelection.Click += async (_, _) =>
        {
            var selected = eligible.Where(item => _completeChoices[item.Item.Id]).Select(item => item.Item.Id)
                .OrderBy(id => id == "USB-01").ToArray();
            await RunCompleteOptimizationAsync(selected);
        };
        selectAll.Click += (_, _) => MarkOnly(bulk);
        clear.Click += (_, _) => MarkOnly(Array.Empty<string>());
        WorkspacePanel.Children.Add(summary);
        WorkspacePanel.Children.Add(actions);
        if (_completeSummary.Length > 0) AddSectionCard("Resultado da execução", _completeSummary);
        if (_completeResults.Count > 0) AddExpandableSection("Ver resultados individuais", "Resultado de cada ajuste processado.",
            string.Join("\n", _completeResults.Select(result =>
            {
                var item = evaluations.First(entry => entry.Item.Id == result.ItemId).Item;
                return $"{item.Name}: {DescribeOptimizationOutcome(result)}. {result.Message.Replace(item.Id, item.Name, StringComparison.OrdinalIgnoreCase)}";
            })));

        foreach (var category in evaluations.GroupBy(item => item.Item.Category))
        {
            var categoryPanel = new StackPanel();
            foreach (var evaluation in category)
            {
                string id = evaluation.Item.Id;
                var readiness = BrokerDispatcher.GetCatalogActionReadiness(evaluation);
                bool canSelect = readiness == CatalogActionReadiness.ReadyForTest;
                string reason = readiness switch
                {
                    CatalogActionReadiness.IncompatibleWithThisPc => evaluation.ReasonIfNot ?? "Incompatível com este computador",
                    CatalogActionReadiness.NotImplementedInThisBuild => "Sem executor verificável nesta versão",
                    CatalogActionReadiness.AlreadyAtTarget => evaluation.StateKnown ? "Já configurado" : "Sem ajuste indicado. Estado não confirmado",
                    _ when id == "NET-04" => "Diagnóstico de MTU, somente leitura",
                    _ => BrokerDispatcher.CanSelectCatalogItemInBulk(evaluation) ? "Disponível em lote" : "Seleção individual"
                };
                if (canSelect && !evaluation.StateKnown) reason += " · estado a verificar";
                var check = new CheckBox { Content = evaluation.Item.Name, IsChecked = canSelect && _completeChoices[id], IsEnabled = canSelect,
                    Foreground = (Brush)FindResource("TextPrimary"), Margin = new Thickness(0, 8, 0, 4) };
                checks.Add(id, check);
                check.Checked += (_, _) =>
                {
                    _completeChoices[id] = true;
                    var targets = targetMap[id];
                    foreach (var (other, otherTargets) in targetMap)
                        if (other != id && _completeChoices[other] && otherTargets.Intersect(targets, StringComparer.OrdinalIgnoreCase).Any())
                            checks[other].IsChecked = false;
                    UpdateSummary();
                };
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
        UpdateSummary();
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
        var catalog = CatalogRepository.AllItems.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        if (!simulation && !TermsRepository.CanExecuteProtectedOperation(_termsRecord)) { ShowTermsModal(); return; }
        var request = new BrokerRequest(BrokerCommandType.PrepareOptimization, null, null, simulation,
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
                string name = catalog[id].DisplayName();
                TxtLockStatus.Text = $"{(simulation ? "Simulando" : "Aplicando")} {index + 1} de {selected.Length}: {name}";
                TxtOperationProgress.Text = $"{index} concluído(s) de {selected.Length}";
                OperationProgressBar.Value = index * 100d / selected.Length;
                BrokerResponse response = simulation
                    ? await _broker.SendAsync(new(BrokerCommandType.ApplyCatalogItem, id, _lastSessionId, true, request.Profile), _lastPreflight, _snapshot)
                    : await _broker.SendAsync(new(BrokerCommandType.ContinueOptimization, null, null, false, OptimizationPlanId: planId, ExpectedIndex: index));
                var outcome = simulation ? BrokerDispatcher.GetBatchOutcome(id, response) : response.Optimization?.Outcome;
                if (outcome is null) { _completeSummary = response.Message; break; }
                _completeResults.Add(outcome);
                AppendLog($"[Otimização] {name}: {outcome.Message.Replace(id, name, StringComparison.OrdinalIgnoreCase)}");
                index++;
                if (!simulation && outcome.Disposition == BatchStepOutcome.AlreadyAtTarget)
                    _completeChoices[id] = false;
                if (!simulation && response.SessionId is not null && outcome.Success && outcome.Disposition is null && id != "NET-04")
                {
                    _lastSessionId = response.SessionId;
                    _completeChoices[id] = false;
                    TxtLastSession.Text = $"Última sessão: {_lastSessionId}";
                    _lastActivityCategory = "Otimização completa";
                    _lastActivityAtUtc = DateTimeOffset.UtcNow;
                    PersistUserSettings(); UpdateOperationalSummary();
                }
                if (!outcome.CanContinue) break;
                await Task.Yield();
            }
            if (_completeStop && !simulation && planId is not null && index < selected.Length)
                await _broker.SendAsync(new(BrokerCommandType.StopOptimization, null, null, false, OptimizationPlanId: planId, ExpectedIndex: index));
            int successes = _completeResults.Count(item => item.Success && item.Disposition is null);
            int alreadyConfigured = _completeResults.Count(item => item.Disposition == BatchStepOutcome.AlreadyAtTarget);
            int failed = _completeResults.Count(item => !item.CanContinue);
            int skipped = _completeResults.Count - successes - alreadyConfigured - failed;
            string detail = _completeSummary;
            _completeSummary = $"{(simulation ? "Simulação" : "Execução")}: {successes} concluído(s), {alreadyConfigured} já configurado(s), {skipped} pulado(s), {failed} com falha, {selected.Length - index} não iniciado(s)." +
                (_completeStop ? " Interrompida por solicitação do usuário." : "") +
                (!simulation && _completeResults.Any(item => item.Success && item.Disposition is null && catalog[item.ItemId].RequiresReboot) ? " Reinicialização pendente para ajustes aplicados." : "") +
                (detail.Length > 0 ? " " + detail : "");
        }
        catch (Exception ex) { _completeSummary = $"Execução interrompida ({ex.GetType().Name}). Confira os resultados e o histórico antes de repetir."; }
        finally
        {
            if (!simulation && _completeResults.Count > 0)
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
