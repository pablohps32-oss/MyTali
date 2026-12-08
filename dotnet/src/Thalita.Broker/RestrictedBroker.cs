using System.Diagnostics;
using System.IO.Pipes;
using System.Net.NetworkInformation;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Microsoft.Win32;
using Thalita.Core;
using Thalita.SecurityCore;
using Thalita.WindowsIntegration;

namespace Thalita.Broker;

/// <summary>
/// Privileged helper process accepting ONLY typed, allowlisted operations.
/// Never accepts arbitrary PowerShell/CMD strings or untrusted paths.
/// </summary>
public enum BrokerCommandType
{
    PingStatus,
    RunPreflight,
    VerifySystemHealth,
    ApplyCatalogItem,
    RevertSession,
    QuarantineSafePaths,
    PurgeQuarantine,
    PurgeQuarantineAll,
    ExportDriversPnputil,
    RepairSystemHealth,
    ApplyLegacyRepair,
    ListQuarantine,
    ListSessionOperations,
    RevertOperation,
    ManageStartupService,
    ManageScheduledTask,
    ReadStorageTelemetry,
    PrepareOptimization,
    ContinueOptimization,
    StopOptimization,
    PurgeQuarantineSelection
}

public sealed record BrokerRequest(
    BrokerCommandType Command,
    string? TargetId,
    string? SessionId,
    bool SimulationOnly,
    string Profile = "Essencial",
    string? OperationId = null,
    string? StartupServiceStartMode = null,
    bool? ScheduledTaskEnabled = null,
    IReadOnlyList<string>? SelectedCatalogIds = null,
    string? OptimizationPlanId = null,
    int? ExpectedIndex = null,
    IReadOnlyList<QuarantineReference>? SelectedQuarantine = null
);

public sealed record SessionOperationSummary(
    string OperationId,
    string Title,
    string Status,
    bool CanRevert,
    string? BlockReason = null
);

public sealed record BrokerResponse(
    bool Success,
    string Message,
    string? SessionId = null,
    PreflightReport? Preflight = null,
    IReadOnlyList<QuarantineFileSummary>? QuarantineItems = null,
    HealthCheckSummary? HealthCheck = null,
    IReadOnlyList<SessionOperationSummary>? SessionOperations = null,
    WindowsStorageInventory? StorageInventory = null,
    string? OptimizationPlanId = null,
    OptimizationReceipt? Optimization = null,
    IReadOnlyList<QuarantineActionResult>? QuarantineResults = null,
    BatchStepOutcome? CatalogOutcome = null
);

public sealed record OptimizationReceipt(int NextIndex, int Total, OptimizationRunState State, OptimizationOutcome? Outcome);
public sealed record QuarantineReference(string ItemId, string SessionId);
public sealed record QuarantineActionResult(string ItemId, string SessionId, bool Success, string Message);

public enum CatalogActionReadiness
{
    IncompatibleWithThisPc,
    AlreadyAtTarget,
    NotImplementedInThisBuild,
    ReadyForTest
}

public static partial class BrokerDispatcher
{
    private const string PipePrefix = "ProjectThalitaBrokerPipe";
    private const uint MessageBoxYesNo = 0x00000004;
    private const uint MessageBoxIconWarning = 0x00000030;
    private const uint MessageBoxDefaultButtonNo = 0x00000100;
    private const uint MessageBoxSetForeground = 0x00010000;
    private const uint MessageBoxTopMost = 0x00040000;
    private const int MessageBoxYes = 6;
    private const uint WindowMessageClose = 0x0010;
    private const uint SystemParameterUpdateIniFile = 0x0001;
    private const uint SystemParameterSendChange = 0x0002;
    private const uint AccessibilityHotkeyActive = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct StickyKeysNative { public uint Size; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FilterKeysNative
    {
        public uint Size; public uint Flags; public uint WaitMs; public uint DelayMs; public uint RepeatMs; public uint BounceMs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ToggleKeysNative { public uint Size; public uint Flags; public uint DurationMs; }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfoSticky(uint action, uint uiParam, ref StickyKeysNative data, uint flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfoFilter(uint action, uint uiParam, ref FilterKeysNative data, uint flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfoToggle(uint action, uint uiParam, ref ToggleKeysNative data, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW", SetLastError = true)]
    private static extern int ShowBrokerConfirmationNative(IntPtr window, string text, string caption, uint type);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW", SetLastError = true)]
    private static extern IntPtr FindWindowByCaption(string? className, string? windowName);

    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    private static extern bool PostWindowMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    private static int ShowBrokerConfirmation(IntPtr window, string text, string caption, uint type)
    {
        using var timeout = new CancellationTokenSource();
        Task closeIfUnanswered = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(BrokerTimeoutPolicy.ConfirmationPrompt, timeout.Token);
                IntPtr dialog = FindWindowByCaption("#32770", caption);
                if (dialog == IntPtr.Zero) return;
                _ = GetWindowThreadProcessId(dialog, out uint ownerProcessId);
                if (ownerProcessId != (uint)Environment.ProcessId) return;
                _ = PostWindowMessage(dialog, WindowMessageClose, IntPtr.Zero, IntPtr.Zero);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                // The user responded before the safe default timeout.
            }
            catch
            {
                // A failed watchdog must never convert a missing response into approval.
            }
        });

        try
        {
            return ShowBrokerConfirmationNative(window, text, caption, type);
        }
        finally
        {
            timeout.Cancel();
            _ = closeIfUnanswered;
        }
    }

    private static readonly string SysRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "ProjectThalita");

    private static readonly HashSet<string> AllowedCatalogIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "ESS-01", "ESS-02", "ESS-03",
        "GAM-01", "GAM-02", "GAM-03", "GAM-04",
        "PRI-01", "PRI-02", "PRI-03", "PRI-04", "PRI-05",
        "EXP-01", "EXP-02", "EXP-03", "EXP-04", "EXP-05",
        "NET-01", "NET-02", "NET-03", "NET-04", "NET-05", "NET-06", "NET-07",
        "USB-01"
    };

    // EXM + remove-apps ids are allowlisted; mutation still requires an implemented Broker path + confirmation + BLK.
    static BrokerDispatcher()
    {
        foreach (Thalita.Core.CatalogItem item in Thalita.Core.ExmCatalog.Items)
            AllowedCatalogIds.Add(item.Id);
    }

    private static readonly HashSet<string> SpecializedCatalogIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "ESS-03", "NET-07", "EXP-03", "NET-01", "NET-06", "NET-02", "NET-03", "NET-04",
        "GAM-04", "PRI-04", "USB-01", "EXM-A2-POWER-APPLY"
    };

    private static readonly OneTimeRestorePointFallbackConsent RestorePointFallbackConsent = new();

    private static readonly HashSet<string> AlwaysConfirmCatalogIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "ESS-03", "GAM-04", "PRI-03", "PRI-04", "PRI-05", "EXP-01", "EXP-02", "EXP-03", "EXP-04", "EXP-05",
        "NET-01", "NET-02", "NET-03", "NET-05", "NET-06", "NET-07", "USB-01", "EXM-A2-POWER-APPLY"
    };

    private static readonly HashSet<string> AllowedLegacyRepairs = new(StringComparer.OrdinalIgnoreCase)
    {
        "L01", "L02"
    };

    private sealed record CatalogRegistryTarget(string Path, string Name, object Value, string Kind);

    private static readonly Dictionary<string, CatalogRegistryTarget> CatalogRegistryMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ESS-01"] = new(@"HKCU\Software\Microsoft\GameBar", "AutoGameModeEnabled", 1, "DWord"),
        ["ESS-02"] = new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled", 0, "DWord"),
        ["GAM-01"] = new(@"HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2, "DWord"),
        ["GAM-02"] = new(@"HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 1, "DWord"),
        ["GAM-03"] = new(@"HKCU\Control Panel\Mouse", "MouseSpeed", "0", "String"),
        ["PRI-01"] = new(@"HKLM\SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0, "DWord"),
        ["PRI-02"] = new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 0, "DWord"),
        ["PRI-05"] = new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "ExcludeWUDriversInQualityUpdate", 1, "DWord"),
        ["EXP-01"] = new(@"HKLM\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled", 0, "DWord"),
        ["EXP-02"] = new(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", 10, "DWord"),
        ["EXP-04"] = new(@"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 0, "DWord"),
        ["EXP-05"] = new(@"HKLM\SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode", 5, "DWord"),
        ["NET-05"] = new(@"HKLM\SYSTEM\CurrentControlSet\Services\NlaSvc\Parameters\Internet", "EnableActiveProbing", 1, "DWord"),
        // ---- Otimizacoes EXM (reversible; registry-backed subset; rest remain catalog/NotImplementedInThisBuild) ----
        ["EXM-A1-WIN32PRIO"] = new(@"HKLM\SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", 38, "DWord"),
        ["EXM-A1-TRANSPARENCY"] = new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0, "DWord"),
        ["EXM-A1-MPO-FLIP"] = new(@"HKLM\SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode", 5, "DWord"),
        ["EXM-A1-BIOMETRICS"] = new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\Biometrics", "Enabled", 0, "DWord"),
        ["EXM-A1-DRIVER-SEARCH"] = new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching", "SearchOrderConfig", 0, "DWord"),
        ["EXM-A2-NV-PREFER-SYSTEM-MEM"] = new(@"HKLM\SYSTEM\CurrentControlSet\Services\nvlddmkm", "PreferSystemMemoryContiguous", 1, "DWord"),
        ["EXM-A2-AMD-FRT"] = new(@"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", "KMD_FRTEnabled", 0, "DWord"),
        ["EXM-A2-AMD-BLOCKWRITE"] = new(@"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", "DisableBlockWrite", 0, "DWord"),
        ["EXM-A2-AMD-STUTTER"] = new(@"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", "StutterMode", 0, "DWord"),
        ["EXM-A2-AMD-FLIPQUEUE"] = new(@"HKLM\SYSTEM\CurrentControlSet\Services\amdkmdag", "FlipQueueSize", 1, "DWord"),
        ["EXM-A2-INTEL-DEDICATED"] = new(@"HKLM\SOFTWARE\Intel\GMM", "DedicatedSegmentSize", 512, "DWord"),
        ["EXM-A2-POWER-HIBERNATION"] = new(@"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 0, "DWord"),
        ["EXM-B-CORTANA-DISABLE"] = new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\Windows Search", "AllowCortana", 0, "DWord"),
        ["EXM-B-COPILOT-DISABLE"] = new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, "DWord")
    };

    private static readonly Dictionary<string, IReadOnlyList<CatalogRegistryTarget>> CatalogRegistryBatchMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PRI-03"] = new CatalogRegistryTarget[]
        {
            new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SilentInstalledAppsEnabled", 0, "DWord"),
            new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SystemPaneSuggestionsEnabled", 0, "DWord"),
            new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SoftLandingEnabled", 0, "DWord"),
            new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338388Enabled", 0, "DWord"),
            new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338389Enabled", 0, "DWord"),
            new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-353694Enabled", 0, "DWord")
        }
    };

    public static bool IsCatalogOperationImplemented(string? id) =>
        !string.IsNullOrWhiteSpace(id) &&
        !NetworkMutationPolicy.IsCatalogMutationBlocked(id) &&
        (CatalogRegistryMap.ContainsKey(id) || CatalogRegistryBatchMap.ContainsKey(id) || SpecializedCatalogIds.Contains(id));

    public static bool IsLegacyRepairImplemented(string? id) =>
        !string.IsNullOrWhiteSpace(id) && !NetworkMutationPolicy.IsLegacyRepairBlocked(id) && AllowedLegacyRepairs.Contains(id);

    public static CatalogActionReadiness GetCatalogActionReadiness(CatalogEvaluation evaluation)
    {
        if (!evaluation.Applies) return CatalogActionReadiness.IncompatibleWithThisPc;
        if (!IsCatalogOperationImplemented(evaluation.Item.Id)) return CatalogActionReadiness.NotImplementedInThisBuild;
        bool explicitAction = evaluation.Item.Id == "NET-04" ||
            (evaluation.Item.Id == "GAM-02" && evaluation.CurrentStateText.Contains("Padrão do sistema", StringComparison.OrdinalIgnoreCase)) ||
            (evaluation.Item.Id == "EXP-05" && !evaluation.CurrentStateText.Equals("OverlayTestMode=5", StringComparison.OrdinalIgnoreCase));
        if (!evaluation.Needed && !explicitAction) return CatalogActionReadiness.AlreadyAtTarget;
        return CatalogActionReadiness.ReadyForTest;
    }

    public static bool RequiresPerOperationConfirmation(BrokerRequest req)
    {
        if (req.SimulationOnly) return false;

        return req.Command switch
        {
            BrokerCommandType.VerifySystemHealth => false,
            BrokerCommandType.ApplyCatalogItem => RequiresCatalogConfirmation(req.TargetId),
            BrokerCommandType.ExportDriversPnputil => false,
            BrokerCommandType.ApplyLegacyRepair or BrokerCommandType.RevertSession or BrokerCommandType.RevertOperation or BrokerCommandType.ManageStartupService or BrokerCommandType.ManageScheduledTask or
                BrokerCommandType.PurgeQuarantine or BrokerCommandType.PurgeQuarantineAll or
                BrokerCommandType.RepairSystemHealth => true,
            BrokerCommandType.QuarantineSafePaths => false,
            BrokerCommandType.ListQuarantine or BrokerCommandType.ListSessionOperations => false,
            BrokerCommandType.ReadStorageTelemetry => false,
            _ => true
        };
    }

    private static bool RequiresCatalogConfirmation(string? itemId)
    {
        var item = CatalogRepository.Items.FirstOrDefault(x =>
            x.Id.Equals(itemId, StringComparison.OrdinalIgnoreCase));
        if (item is null) return true;

        return item.Risk >= RiskLevel.Alto || AlwaysConfirmCatalogIds.Contains(itemId ?? string.Empty);
    }

    public static BrokerResponse ValidateAndDispatch(BrokerRequest req, PreflightReport? preflight, SystemSnapshot? snapshot = null, bool userConsent = false)
    {
        if (IsSelectionCommand(req.Command)) return ValidateSelectionRequest(req, preflight, snapshot, userConsent);
        if (req.SelectedCatalogIds is not null || req.OptimizationPlanId is not null || req.ExpectedIndex is not null || req.SelectedQuarantine is not null)
            return new(false, "Este comando não aceita parâmetros de seleção.");
        if (!Enum.IsDefined(req.Command))
            return new BrokerResponse(false, "Comando desconhecido recusado.");

        if (req.Command == BrokerCommandType.PingStatus)
        {
            if (req.TargetId is not null || req.SessionId is not null || req.SimulationOnly || req.OperationId is not null || req.StartupServiceStartMode is not null)
                return new BrokerResponse(false, "Ping recusado: a verificação do canal não aceita parâmetros nem modo de simulação.");
            return new BrokerResponse(true, "Broker autenticado pronto.", Preflight: preflight);
        }

        if (req.Command == BrokerCommandType.RunPreflight)
        {
            return new BrokerResponse(
                preflight is not null,
                preflight is not null ? $"Pre-flight concluído: {preflight.Severity}" : "Falha ao executar pre-flight.",
                Preflight: preflight);
        }

        if (req.Command == BrokerCommandType.ReadStorageTelemetry)
        {
            if (req.SimulationOnly || req.TargetId is not null || req.SessionId is not null ||
                req.OperationId is not null || req.StartupServiceStartMode is not null ||
                req.ScheduledTaskEnabled is not null || req.Profile != "Essencial")
                return new BrokerResponse(false, "Consulta de armazenamento recusada: o comando aceita somente uma solicitação de leitura vazia na sessão autorizada.");
            return new BrokerResponse(true, "Consulta somente leitura de armazenamento validada; nenhuma alteração ou ponto de restauração é necessário.");
        }

        if (req.Command == BrokerCommandType.ListQuarantine)
            return new BrokerResponse(true, "Consulta somente leitura da quarentena autorizada pelo Broker.", Preflight: preflight);

        if (req.Command == BrokerCommandType.ListSessionOperations)
        {
            if (req.TargetId is not null || req.OperationId is not null || !IsValidSessionId(req.SessionId))
                return new BrokerResponse(false, "Consulta recusada: informe apenas o identificador válido da sessão.");
            return new BrokerResponse(true, "Consulta somente leitura das operações registradas no diário da sessão.", req.SessionId);
        }

        if (req.Command == BrokerCommandType.VerifySystemHealth)
        {
            if (req.TargetId is not null || req.SessionId is not null)
                return new BrokerResponse(false, "Verificação recusada: este comando não aceita caminhos nem identificadores fornecidos pela interface.");
            return new BrokerResponse(true, "Verificação somente leitura do Windows validada; nenhum reparo ou alteração foi solicitado.", Preflight: preflight);
        }

        if (req.Command == BrokerCommandType.ApplyCatalogItem)
        {
            if (string.IsNullOrWhiteSpace(req.TargetId) || !AllowedCatalogIds.Contains(req.TargetId))
                return new BrokerResponse(false, $"ID de catálogo não autorizado no broker: {req.TargetId}");

            if (NetworkMutationPolicy.IsCatalogMutationBlocked(req.TargetId))
                return new BrokerResponse(false, NetworkMutationPolicy.BlockMessage);

            if (!IsCatalogOperationImplemented(req.TargetId))
                return new BrokerResponse(false, $"Ação {req.TargetId} bloqueada: ainda não há aplicação e reversão verificadas para este item.");

            if (!IsValidProfile(req.Profile))
                return new BrokerResponse(false, "Perfil de uso inválido.");

            if (preflight is null)
                return new BrokerResponse(false, "Verificação de segurança indisponível; atualize o diagnóstico antes de continuar.");

            if (preflight.Severity == PreflightSeverity.Threat)
                return new BrokerResponse(false, "Mutação recusada: ameaça ativa detectada no pre-flight.");

            if (preflight.Severity == PreflightSeverity.Critical)
                return new BrokerResponse(false, "Mutação recusada: o diagnóstico encontrou uma condição crítica no Windows.");

            if (snapshot is null)
                return new BrokerResponse(false, "Inventário atualizado indisponível; a compatibilidade do hardware não pôde ser confirmada.");

            var evaluation = CatalogRepository.Evaluate(snapshot).FirstOrDefault(x => x.Item.Id.Equals(req.TargetId, StringComparison.OrdinalIgnoreCase));
            if (evaluation is null)
                return new BrokerResponse(false, "Item não encontrado no catálogo.");
            var readiness = GetCatalogActionReadiness(evaluation);
            if (readiness == CatalogActionReadiness.IncompatibleWithThisPc)
                return new BrokerResponse(false, $"Ação incompatível com este computador: {evaluation.ReasonIfNot ?? "pré-requisito ausente"}.",
                    CatalogOutcome: BatchStepOutcome.Incompatible);
            if (readiness == CatalogActionReadiness.AlreadyAtTarget)
                return new BrokerResponse(false, "Nenhuma alteração necessária: o estado atual já atende a esta recomendação.",
                    CatalogOutcome: evaluation.StateKnown ? BatchStepOutcome.AlreadyAtTarget : BatchStepOutcome.Skipped);
        }

        if (req.Command == BrokerCommandType.ApplyLegacyRepair)
        {
            if (string.IsNullOrWhiteSpace(req.TargetId) || !AllowedLegacyRepairs.Contains(req.TargetId))
                return new BrokerResponse(false, $"Reparo legado fora da allowlist: {req.TargetId}");

            if (NetworkMutationPolicy.IsLegacyRepairBlocked(req.TargetId))
                return new BrokerResponse(false, NetworkMutationPolicy.BlockMessage);

            if (preflight is null || preflight.Severity is PreflightSeverity.Threat or PreflightSeverity.Critical)
                return new BrokerResponse(false, "Reparo bloqueado: verificação de segurança ausente ou em estado crítico.");
            if (!IsValidProfile(req.Profile))
                return new BrokerResponse(false, "Perfil de uso inválido.");
        }

        if (req.Command == BrokerCommandType.PurgeQuarantine)
        {
            if (string.IsNullOrWhiteSpace(req.TargetId) || req.TargetId.Length != 64 || !req.TargetId.All(Uri.IsHexDigit))
                return new BrokerResponse(false, "Exclusão recusada: identificador opaco do item de quarentena inválido.");
            if (!IsValidSessionId(req.SessionId))
                return new BrokerResponse(false, "Exclusão recusada: sessão de quarentena inválida ou ausente.");
            if (!IsValidProfile(req.Profile))
                return new BrokerResponse(false, "Exclusão recusada: perfil de operação inválido.");
        }

        if (req.Command == BrokerCommandType.PurgeQuarantineAll &&
            (req.TargetId is not null || req.SessionId is not null || !IsValidProfile(req.Profile)))
            return new BrokerResponse(false, "Exclusão em lote recusada: a solicitação deve ser global e usar um perfil válido.");

        if (req.Command is BrokerCommandType.QuarantineSafePaths or BrokerCommandType.PurgeQuarantine
            or BrokerCommandType.PurgeQuarantineAll or BrokerCommandType.ExportDriversPnputil or BrokerCommandType.RepairSystemHealth)
        {
            if (preflight is null || preflight.Severity is PreflightSeverity.Threat or PreflightSeverity.Critical)
                return new BrokerResponse(false, "Ação bloqueada: verificação de segurança ausente ou em estado crítico.");
            if (req.Command == BrokerCommandType.QuarantineSafePaths && !IsValidProfile(req.Profile))
                return new BrokerResponse(false, "Perfil de uso inválido.");
        }

        if (req.Command == BrokerCommandType.RevertSession && !IsValidSessionId(req.SessionId))
            return new BrokerResponse(false, "Sessão de reversão inválida ou ausente.");

        if (req.Command == BrokerCommandType.RevertSession && (req.TargetId is not null || req.OperationId is not null))
            return new BrokerResponse(false, "Reversão de sessão recusada: a solicitação não aceita identificador de operação.");

        if (req.Command == BrokerCommandType.RevertOperation &&
            (req.TargetId is not null || !IsValidSessionId(req.SessionId) || !IsValidOperationId(req.OperationId)))
            return new BrokerResponse(false, "Reversão individual recusada: sessão ou identificador de operação inválido.");

        if (req.Command == BrokerCommandType.ManageStartupService)
        {
            if (!WindowsServiceStartupManager.IsValidServiceName(req.TargetId) || req.SessionId is not null && !IsValidSessionId(req.SessionId) ||
                req.OperationId is not null || req.StartupServiceStartMode is not ("Automatic" or "Manual" or "Disabled") || !IsValidProfile(req.Profile))
                return new BrokerResponse(false, "Alteração de serviço recusada: informe somente um nome válido e modo permitido.");
            if (WindowsServiceStartupManager.IsAlwaysProtectedServiceName(req.TargetId!))
                return new BrokerResponse(false, "Alteração bloqueada: este serviço essencial é protegido pelo My Tali.");
            if (preflight is null || preflight.Severity is PreflightSeverity.Threat or PreflightSeverity.Critical)
                return new BrokerResponse(false, "Alteração de serviço bloqueada: diagnóstico de segurança ausente ou crítico.");
        }

        if (req.Command == BrokerCommandType.ManageScheduledTask)
        {
            if (!ScheduledTaskStartupManager.IsValidTaskPath(req.TargetId) ||
                req.SessionId is not null && !IsValidSessionId(req.SessionId) || req.OperationId is not null ||
                req.ScheduledTaskEnabled is null || !IsValidProfile(req.Profile) || req.StartupServiceStartMode is not null)
                return new BrokerResponse(false, "Alteração de tarefa recusada: informe somente um caminho válido e o estado habilitado/desabilitado.");
            if (preflight is null || preflight.Severity is PreflightSeverity.Threat or PreflightSeverity.Critical)
                return new BrokerResponse(false, "Alteração de tarefa bloqueada: diagnóstico de segurança ausente ou crítico.");
        }

        if (req.Command != BrokerCommandType.ManageStartupService && req.StartupServiceStartMode is not null)
            return new BrokerResponse(false, "Comando recusado: modo de inicialização de serviço não é aceito por esta operação.");
        if (req.Command != BrokerCommandType.ManageScheduledTask && req.ScheduledTaskEnabled is not null)
            return new BrokerResponse(false, "Comando recusado: estado de tarefa agendada não é aceito por esta operação.");

        if (req.Command is not (BrokerCommandType.RevertOperation or BrokerCommandType.ListSessionOperations) &&
            req.OperationId is not null)
            return new BrokerResponse(false, "Comando recusado: este tipo de operação não aceita identificador individual.");

        if (!string.IsNullOrWhiteSpace(req.SessionId) && !IsValidSessionId(req.SessionId))
            return new BrokerResponse(false, "Identificador de sessão inválido.");

        if (req.Command is not (BrokerCommandType.VerifySystemHealth or BrokerCommandType.ApplyCatalogItem or BrokerCommandType.ApplyLegacyRepair
            or BrokerCommandType.RevertSession or BrokerCommandType.QuarantineSafePaths
            or BrokerCommandType.PurgeQuarantine or BrokerCommandType.PurgeQuarantineAll or BrokerCommandType.ExportDriversPnputil
            or BrokerCommandType.RepairSystemHealth or BrokerCommandType.ListQuarantine
            or BrokerCommandType.ListSessionOperations or BrokerCommandType.RevertOperation or BrokerCommandType.ManageStartupService or BrokerCommandType.ManageScheduledTask
            or BrokerCommandType.ReadStorageTelemetry))
            return new BrokerResponse(false, "Comando não permitido.");

        if (req.SimulationOnly)
            return new BrokerResponse(true, $"[Simulação] {req.Command} validado pelas mesmas regras e sem alterações.", Preflight: preflight);

        if (!userConsent)
            return new BrokerResponse(false, "A operação real exige consentimento confirmado pelo Broker elevado.", Preflight: preflight);

        return new BrokerResponse(true, $"Autorizado: {req.Command} ({req.TargetId ?? req.SessionId})", Preflight: preflight);
    }

    private static bool IsValidProfile(string profile) => profile is "Essencial" or "Gamer" or "Competitivo";

    private static bool IsValidSessionId(string? sessionId) =>
        !string.IsNullOrWhiteSpace(sessionId) && sessionId.Length <= 96 &&
        sessionId != "." && sessionId != ".." &&
        sessionId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool IsValidOperationId(string? operationId) =>
        !string.IsNullOrWhiteSpace(operationId) && operationId.Length <= 64 &&
        ((operationId.StartsWith("op-", StringComparison.Ordinal) && operationId.Length > 3 && operationId[3..].All(char.IsAsciiDigit)) ||
         (operationId.StartsWith("legacy-", StringComparison.Ordinal) && operationId.Length > 7 && operationId[7..].All(char.IsAsciiDigit)) ||
         (operationId.StartsWith("q-", StringComparison.Ordinal) && operationId.Length == 8 && operationId[2..].All(Uri.IsHexDigit)));

    public static Task<BrokerResponse> ExecuteAuthorizedAsync(BrokerRequest req) => ExecuteAuthorizedCoreAsync(req);

    private static async Task<BrokerResponse> ExecuteAuthorizedCoreAsync(BrokerRequest req, bool approvedSelection = false)
    {
        if (IsSelectionCommand(req.Command)) return await ExecuteSelectionRequestAsync(req);
        if (!OperatingSystem.IsWindows())
            return new BrokerResponse(false, "Execução privilegiada requer Windows 11.");

        // The readiness handshake must prove the authenticated pipe is responsive
        // without running pre-flight collectors or touching protected state.
        if (req.Command == BrokerCommandType.PingStatus)
            return ValidateAndDispatch(req, preflight: null);

        if (req.Command == BrokerCommandType.ReadStorageTelemetry)
        {
            BrokerResponse validation = ValidateAndDispatch(req, preflight: null, userConsent: true);
            if (!validation.Success) return validation;
            try
            {
                WindowsStorageInventory storage = WindowsCollectors.CollectStorageInventory(includeFullSmartData: false);
                return new BrokerResponse(true,
                    $"Leitura somente leitura concluída: {storage.Disks.Count} disco(s) físico(s), {storage.CurrentTemperatures.Count(sample => sample.TemperatureC is not null)} temperatura(s) atual(is).",
                    StorageInventory: storage);
            }
            catch (Exception ex)
            {
                return new BrokerResponse(false, $"A leitura de armazenamento não foi concluída ({ex.GetType().Name}); nenhuma alteração foi feita.");
            }
        }

        if (req.Command == BrokerCommandType.ListSessionOperations)
        {
            if (!IsValidSessionId(req.SessionId) || req.TargetId is not null || req.OperationId is not null)
                return new BrokerResponse(false, "Consulta recusada: sessão inválida.");
            try
            {
                SysRootAclGuard.InitializeSysRoot(SysRoot);
                byte[] key = DpapiKeyStore.LoadOrCreateKey(SysRoot);
                return ListSessionOperationsReal(req.SessionId!, key);
            }
            catch (Exception ex)
            {
                return new BrokerResponse(false, $"Não foi possível ler as operações da sessão ({ex.GetType().Name}).");
            }
        }

        if (req.Command == BrokerCommandType.VerifySystemHealth)
        {
            try
            {
                if (req.TargetId is not null || req.SessionId is not null)
                    return new BrokerResponse(false, "Verificação recusada: este comando não aceita caminhos nem identificadores fornecidos pela interface.");

                PreflightReport readOnlyPreflight = WindowsCollectors.RunPreflightCheck();
                HealthCheckSummary health = WindowsCollectors.RunReadOnlyIntegrityCheck(readOnlyPreflight);
                return new BrokerResponse(
                    true,
                    "Verificação do Windows concluída. Nenhum reparo ou alteração foi executado.",
                    Preflight: readOnlyPreflight,
                    HealthCheck: health);
            }
            catch (Exception ex)
            {
                return new BrokerResponse(false, $"Verificação do Windows não concluída ({ex.GetType().Name}). Nenhum reparo foi executado.");
            }
        }

        if (req.Command == BrokerCommandType.ListQuarantine)
        {
            try
            {
                SysRootAclGuard.InitializeSysRoot(SysRoot);
                var items = await new WalQuarantineManager(SysRoot).GetInventoryAsync();
                return new BrokerResponse(true,
                    $"Consulta concluída: {items.Count} item(ns) de quarentena encontrado(s). Nenhum arquivo foi alterado.",
                    QuarantineItems: items);
            }
            catch (InvalidDataException)
            {
                return new BrokerResponse(false, "A consulta foi bloqueada porque um manifesto da quarentena está inválido. Nenhum arquivo foi alterado; use a restauração ou o suporte antes de excluir itens.");
            }
            catch (Exception ex)
            {
                return new BrokerResponse(false, $"Não foi possível conferir a quarentena ({ex.GetType().Name}). Nenhum arquivo foi alterado.");
            }
        }

        PreflightReport? livePreflight = null;
        try
        {
            // Server-side Pre-flight verification — NEVER trust client or pass null
            livePreflight = WindowsCollectors.RunPreflightCheck();
            SystemSnapshot? liveSnapshot = req.Command == BrokerCommandType.ApplyCatalogItem
                ? WindowsCollectors.CollectFullSnapshot(livePreflight)
                : null;
            // This local flag only allows the server-side checks to finish. The user
            // explicitly starts each operation in the UI; the broker requests another
            // confirmation only for high-impact actions.
            var gate = ValidateAndDispatch(req, livePreflight, liveSnapshot, userConsent: true);
            if (!gate.Success || req.SimulationOnly || req.Command is BrokerCommandType.PingStatus or BrokerCommandType.RunPreflight)
                return gate;

            // USB-01 is idempotent. Check its real state before any confirmation or
            // System Restore WMI work so an already-applied setting returns promptly.
            if (req.Command == BrokerCommandType.ApplyCatalogItem &&
                string.Equals(req.TargetId, "USB-01", StringComparison.OrdinalIgnoreCase))
            {
                UsbSelectiveSuspendState usbState;
                try { usbState = ReadUsbSelectiveSuspendState(); }
                catch (Exception ex)
                {
                    return new BrokerResponse(false,
                        $"Não foi possível verificar a suspensão seletiva USB ({DescribePowerFailure(ex)}); nenhuma alteração foi feita.",
                        req.SessionId, livePreflight, CatalogOutcome: BatchStepOutcome.Skipped);
                }

                switch (UsbSelectiveSuspendPolicy.GetAction(usbState.AcIndex))
                {
                    case UsbSelectiveSuspendAction.AlreadyDisabled:
                        return new BrokerResponse(true,
                            "A suspensão seletiva USB já está desligada na alimentação AC. Nenhuma alteração nem ponto de restauração foram necessários.",
                            req.SessionId, livePreflight, CatalogOutcome: BatchStepOutcome.AlreadyAtTarget);
                    case UsbSelectiveSuspendAction.Unknown:
                        return new BrokerResponse(false,
                            $"O índice USB atual ({usbState.AcIndex}) não é reconhecido com segurança; nenhuma alteração foi feita.",
                            req.SessionId, livePreflight, CatalogOutcome: BatchStepOutcome.Skipped);
                }
            }

            QuarantineFileSummary? selectedQuarantineItem = null;
            IReadOnlyList<QuarantineFileSummary>? confirmedQuarantineBatch = null;
            if (req.Command == BrokerCommandType.PurgeQuarantine)
            {
                var inventory = await new WalQuarantineManager(SysRoot).GetInventoryAsync();
                selectedQuarantineItem = inventory.FirstOrDefault(x =>
                    x.ItemId.Equals(req.TargetId, StringComparison.OrdinalIgnoreCase) &&
                    x.SessionId.Equals(req.SessionId, StringComparison.OrdinalIgnoreCase));
                if (selectedQuarantineItem is null || !selectedQuarantineItem.IntegrityVerified)
                    return new BrokerResponse(false, "Exclusão bloqueada: o item sumiu ou sua integridade/local/origem não pôde ser confirmado. Atualize a quarentena.", req.SessionId, livePreflight);
            }

            if (req.Command == BrokerCommandType.PurgeQuarantineAll)
            {
                SysRootAclGuard.InitializeSysRoot(SysRoot);
                confirmedQuarantineBatch = await new WalQuarantineManager(SysRoot).GetInventoryAsync();
                if (!confirmedQuarantineBatch.Any(item => item.IntegrityVerified))
                    return new BrokerResponse(false, "Não há arquivo com origem e integridade confirmadas para excluir.", Preflight: livePreflight);
            }

            bool coveredByBatchConsent = approvedSelection && req.Command == BrokerCommandType.ApplyCatalogItem &&
                !CatalogRepository.AllItems.Any(item => item.Id.Equals(req.TargetId, StringComparison.OrdinalIgnoreCase) && item.Risk >= RiskLevel.Alto);
            if (!coveredByBatchConsent && RequiresPerOperationConfirmation(req) && !ConfirmPrivilegedOperation(req, liveSnapshot, selectedQuarantineItem, confirmedQuarantineBatch))
                return new BrokerResponse(false, "Operação real cancelada na confirmação do Broker; nenhuma alteração foi iniciada.", req.SessionId, livePreflight);

            SysRootAclGuard.InitializeSysRoot(SysRoot);
            byte[] key = DpapiKeyStore.LoadOrCreateKey(SysRoot);
            string sessionId = string.IsNullOrWhiteSpace(req.SessionId)
                ? $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}"
                : Path.GetFileName(req.SessionId);

            if (RequiresSystemRestorePoint(req.Command, sessionId, req.TargetId, req.OperationId, key))
            {
                var restorePoint = EnsureRestorePointForSession(
                    sessionId, req.Profile, key, allowLegacyJournal: req.Command == BrokerCommandType.RevertSession);
                if (!restorePoint.Success)
                {
                    string? journalOnlyAction = req.Command switch
                    {
                        BrokerCommandType.RevertSession when CanContinueWithJournalOnlyReversion(req.Command, sessionId, null, key) => $"reverter a sessão {sessionId}",
                        BrokerCommandType.RevertOperation when CanContinueWithJournalOnlyReversion(req.Command, sessionId, req.OperationId, key) => $"reverter a operação {req.OperationId}",
                        _ => SystemRestorePointPolicy.DescribeJournalOnlyFallback(req.Command, req.TargetId)
                    };
                    if (journalOnlyAction is null || !ConfirmContinueWithoutRestorePoint(journalOnlyAction, req.TargetId, restorePoint.Message))
                        return new BrokerResponse(false, restorePoint.Message, sessionId, livePreflight);
                    if (!RecordJournalOnlyRestoreApproval(sessionId, req.Profile, key, journalOnlyAction, restorePoint.Message))
                        return new BrokerResponse(false, "O ponto de restauração não está disponível e a autorização de contingência não pôde ser registrada no diário HMAC. Nenhuma alteração foi iniciada.", sessionId, livePreflight);
                }
            }

            switch (req.Command)
            {
                case BrokerCommandType.ApplyCatalogItem:
                    return ApplyCatalogReal(req.TargetId!, sessionId, req.Profile, key, livePreflight, liveSnapshot!);

                case BrokerCommandType.QuarantineSafePaths:
                    return await ExecuteSafeQuarantineAsync(sessionId, req.Profile, key, livePreflight);

                case BrokerCommandType.PurgeQuarantine:
                    return selectedQuarantineItem is null
                        ? new BrokerResponse(false, "Exclusão bloqueada: o arquivo não está mais confirmado na quarentena.", sessionId, livePreflight)
                        : await ExecutePurgeQuarantineAsync(selectedQuarantineItem, req.Profile, key, livePreflight);

                case BrokerCommandType.PurgeQuarantineAll:
                    return await ExecutePurgeQuarantineBatchAsync(confirmedQuarantineBatch!, req.Profile, key, livePreflight);

                case BrokerCommandType.RevertSession:
                    return await RevertSessionReal(sessionId, key, livePreflight);

                case BrokerCommandType.ExportDriversPnputil:
                    return ExportDriversReal(sessionId);

                case BrokerCommandType.RepairSystemHealth:
                    return RepairSystemHealthReal(sessionId, req.Profile, key, livePreflight);

                case BrokerCommandType.ApplyLegacyRepair:
                    return ApplyLegacyRepairReal(req.TargetId!, sessionId, req.Profile, key, livePreflight);

                case BrokerCommandType.RevertOperation:
                    return await RevertOperationReal(sessionId, req.OperationId!, key, livePreflight);

                case BrokerCommandType.ManageStartupService:
                    return ManageStartupServiceReal(req.TargetId!, req.StartupServiceStartMode!, sessionId, req.Profile, key, livePreflight);

                case BrokerCommandType.ManageScheduledTask:
                    return ManageScheduledTaskReal(req.TargetId!, req.ScheduledTaskEnabled!.Value, sessionId, req.Profile, key, livePreflight);

                default:
                    return new BrokerResponse(false, $"Comando não suportado: {req.Command}");
            }
        }
        catch (Exception ex)
        {
            return new BrokerResponse(false, $"Operação falhou e não foi confirmada: {ex.Message}", req.SessionId, livePreflight);
        }
    }

    private static bool ConfirmPrivilegedOperation(
        BrokerRequest req,
        SystemSnapshot? snapshot,
        QuarantineFileSummary? quarantineItem = null,
        IReadOnlyList<QuarantineFileSummary>? quarantineItems = null)
    {
        string details;
        if (req.Command == BrokerCommandType.ApplyCatalogItem)
        {
            var evaluation = snapshot is null ? null : CatalogRepository.Evaluate(snapshot)
                .FirstOrDefault(x => x.Item.Id.Equals(req.TargetId, StringComparison.OrdinalIgnoreCase));
            if (evaluation is null || !IsCatalogOperationImplemented(req.TargetId))
                return false;
            var displayItem = evaluation.Item.ForDisplay();
            string rollback = IsCatalogOperationImplemented(req.TargetId)
                ? $"O estado anterior será registrado no diário local. Reversão disponível para esta sessão: {displayItem.RollbackMethod}"
                : "Não há reversão automática verificada para este item; a aplicação real permanece bloqueada.";
            string restart = evaluation.Item.RequiresReboot
                ? "Reinicialização: necessária para a mudança entrar em vigor."
                : "Reinicialização: não indicada para este ajuste.";
            details = $"Ação: {displayItem.Name}\n" +
                $"Impacto esperado: {displayItem.PlainSummary ?? displayItem.ExpectedBenefit}\n" +
                $"Possíveis efeitos: {displayItem.SideEffects}\n" +
                $"Estado encontrado: {evaluation.CurrentStateText}\n" +
                $"Objetivo: {displayItem.Objective}\n" +
                BuildCompatibilityDisclosure(req.TargetId, snapshot) +
                $"Risco informado: {evaluation.Item.Risk}\n" +
                $"{restart}\n" +
                "Mudança prevista: atualizar a configuração do Windows indicada para este ajuste.\n" +
                rollback + "\n" +
                RestorePointConfirmationText(req.Command);
        }
        else
        {
            details = req.Command switch
            {
                BrokerCommandType.ApplyLegacyRepair => $"Aplicar o reparo restrito {req.TargetId}; o Broker registra e confere o valor anterior e o novo.\n" + RestorePointConfirmationText(req.Command),
                BrokerCommandType.ManageStartupService when req.TargetId is not null && req.StartupServiceStartMode is not null =>
                    BuildStartupServiceConfirmation(req.TargetId, req.StartupServiceStartMode),
                BrokerCommandType.ManageScheduledTask when req.TargetId is not null && req.ScheduledTaskEnabled is not null =>
                    BuildScheduledTaskConfirmation(req.TargetId, req.ScheduledTaskEnabled.Value),
                BrokerCommandType.QuarantineSafePaths => "Mover arquivos temporários elegíveis para quarentena local. Não serão apagados; a recuperação depende dos manifestos verificados.",
                BrokerCommandType.PurgeQuarantine when quarantineItem is not null =>
                    $"Excluir definitivamente apenas este arquivo da quarentena?\n\n" +
                    $"Arquivo: {quarantineItem.FileName}\nLocal original: {quarantineItem.OriginalPath}\n" +
                    $"Tamanho: {quarantineItem.Size:N0} bytes\nSHA-256 conferido: {quarantineItem.Sha256}\n\n" +
                    "A integridade será conferida novamente antes da exclusão. Depois de excluído, o My Tali não poderá restaurá-lo.",
                BrokerCommandType.PurgeQuarantineAll when quarantineItems is not null => BuildPurgeAllConfirmation(quarantineItems),
                BrokerCommandType.RevertSession => $"Restaurar os estados reversíveis registrados na sessão {req.SessionId} e conferir cada restauração. Algumas mudanças podem exigir reinicialização. A reversão não é desfeita automaticamente; para reaplicar um ajuste, execute-o novamente depois de revisar o estado atual.\n" + RestorePointConfirmationText(req.Command),
                BrokerCommandType.RevertOperation => $"Reverter somente a operação {req.OperationId} da sessão {req.SessionId}. O Broker verificará o diário e o estado atual antes de restaurar; conflitos serão bloqueados.\n" + RestorePointConfirmationText(req.Command),
                BrokerCommandType.ExportDriversPnputil => "Exportar cópias locais dos pacotes de driver. Isso não instala nem atualiza drivers.",
                BrokerCommandType.RepairSystemHealth => "Executar DISM e SFC para reparar arquivos e componentes do Windows. Pode demorar e não possui reversão automática.\n" + RestorePointConfirmationText(req.Command),
                _ => "Esta operação não pode ser confirmada pelo Broker."
            };
            if (details.StartsWith("Esta operação", StringComparison.Ordinal)) return false;
        }

        string prompt = details + "\n\nA sessão administrativa já está ativa. Esta confirmação adicional é exigida para a ação de alto impacto.";
        uint flags = MessageBoxYesNo | MessageBoxIconWarning | MessageBoxDefaultButtonNo | MessageBoxSetForeground | MessageBoxTopMost;
        return ShowBrokerConfirmation(IntPtr.Zero, prompt, "My Tali — confirmar ação de alto impacto", flags) == MessageBoxYes;
    }

    private static string BuildStartupServiceConfirmation(string serviceName, string startMode)
    {
        ServiceStartupState? service;
        try { service = WindowsServiceStartupManager.ReadService(serviceName); }
        catch (Exception ex) { return $"Esta operação não pode consultar o serviço ({ex.GetType().Name})."; }
        if (service is null) return "Esta operação não pode confirmar a identidade do serviço selecionado.";
        ServiceStartupAssessment assessment = WindowsServiceStartupManager.AssessManagement(
            service.Name, service.StartValue, service.ServiceType, service.ImagePath, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        if (!assessment.CanManage) return $"Esta operação foi bloqueada: {assessment.Note}";
        if (service.StartValue == StartupModeToValue(startMode)) return "Esta operação não é necessária: o serviço já está nesse modo de inicialização.";

        return $"Serviço: {service.DisplayName} ({service.Name})\n" +
            $"Modo atual: {service.StartMode} · estado atual: {(service.IsRunning ? "em execução" : "parado")}.\n" +
            $"Novo modo: {startMode}. O My Tali altera somente a configuração de inicialização; não para nem inicia o serviço agora.\n" +
            "O efeito será observado na próxima vez que o Windows ou o serviço tentar iniciá-lo. Aplicativos, periféricos ou recursos que dependem dele podem deixar de funcionar.\n" +
            "O Broker grava o estado anterior no diário HMAC. A reversão individual confere o executável, o tipo e o modo atual antes de restaurar; mudanças posteriores são preservadas e bloqueiam a reversão.\n" +
            RestorePointConfirmationText(BrokerCommandType.ManageStartupService);
    }

    private static string BuildScheduledTaskConfirmation(string taskPath, bool enabled)
    {
        ScheduledTaskStartupState? task;
        try { task = ScheduledTaskStartupManager.ReadTask(taskPath); }
        catch (Exception ex) { return $"Esta operação não pode consultar a tarefa ({ex.GetType().Name})."; }
        if (task is null) return "Esta operação não pode confirmar a identidade da tarefa selecionada.";
        ScheduledTaskStartupAssessment assessment = ScheduledTaskStartupManager.AssessManagement(
            task.Path, task.Author, task.ActionCount, task.ExecutablePath,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), task.IdentitySha256);
        if (!assessment.CanManage) return $"Esta operação foi bloqueada: {assessment.Note}";
        if (task.Enabled == enabled) return "Esta operação não é necessária: a tarefa já está no estado solicitado.";

        return $"Tarefa: {task.Name}\nCaminho: {task.Path}\nAutor informado: {task.Author}\nPrograma associado: {task.ExecutablePath}\n" +
            $"Estado atual: {(task.Enabled ? "habilitada" : "desabilitada")}; novo estado: {(enabled ? "habilitada" : "desabilitada")}.\n" +
            "A mudança afeta somente execuções agendadas futuras; não encerra uma execução em andamento. A reversão verifica a identidade da tarefa e o estado atual; alterações posteriores são preservadas e bloqueiam este item.\n" +
            RestorePointConfirmationText(BrokerCommandType.ManageScheduledTask);
    }

    private static string BuildCompatibilityDisclosure(string? itemId, SystemSnapshot? snapshot)
    {
        if (snapshot is null) return string.Empty;
        return itemId?.ToUpperInvariant() switch
        {
            "ESS-03" when !snapshot.Disks.Any(d => d.IsSystemDisk &&
                (d.MediaType.Contains("SSD", StringComparison.OrdinalIgnoreCase) || d.BusType.Equals("NVMe", StringComparison.OrdinalIgnoreCase))) =>
                "Aviso de hardware: o disco do Windows não foi confirmado como SSD/NVMe. O ajuste ativa notificações TRIM no NTFS, mas não promete ganho em HDD ou dispositivo sem suporte.\n",
            "NET-07" when snapshot.NetworkAdapters.FirstOrDefault() is { } network =>
                $"Aviso de interface: o teste será feito na interface ativa {network.Kind} ({network.AdapterName}), mesmo que ela seja Ethernet. Pode elevar o uso de CPU ou interromper brevemente a conexão.\n",
            "EXP-01" when snapshot.Security.HvciLocked is null =>
                "Aviso de segurança: o estado de bloqueio UEFI não foi confirmado. A alteração reduz a proteção de integridade do kernel; depois de reiniciar, confira o estado na Segurança do Windows.\n",
            "EXP-03" or "EXM-A2-POWER-APPLY" when !snapshot.ActivePowerPlanIsStock =>
                $"Aviso de energia: o plano personalizado atual '{snapshot.ActivePowerPlanName}' será substituído como plano ativo, sem ser apagado. O diário registra o GUID para restaurá-lo.\n",
            _ => string.Empty
        };
    }

    private static string BuildPurgeAllConfirmation(IReadOnlyList<QuarantineFileSummary> items)
    {
        QuarantineFileSummary[] verified = items.Where(item => item.IntegrityVerified).ToArray();
        decimal totalBytes = verified.Sum(item => (decimal)item.Size);
        int preserved = items.Count - verified.Length;
        return $"Excluir definitivamente todos os {verified.Length} arquivo(s) cuja origem e integridade foram confirmadas?\n\n" +
            $"Espaço representado: {MemoryMetrics.FormatBytes((ulong)Math.Min(totalBytes, ulong.MaxValue))}\n" +
            (preserved > 0 ? $"Itens sem integridade confirmada que serão preservados: {preserved}\n" : "Todos os itens passaram na conferência atual.\n") +
            "O My Tali atualizará o diário de cada sessão e verificará cada arquivo novamente antes de apagá-lo. " +
            "Se uma conferência falhar, o arquivo será preservado e o motivo aparecerá no resultado. Os arquivos apagados não poderão ser recuperados pela quarentena.";
    }

    private static async Task<BrokerResponse> ExecutePurgeQuarantineBatchAsync(
        IReadOnlyList<QuarantineFileSummary> confirmedItems,
        string profile,
        byte[] key,
        PreflightReport preflight)
    {
        return await PurgeConfirmedSelectionAsync(confirmedItems.Where(item => item.IntegrityVerified).ToArray(), profile, key, preflight);
    }

    private static string QuarantineInventoryFingerprint(IEnumerable<QuarantineFileSummary> items) =>
        string.Join("\n", items
            .OrderBy(item => item.SessionId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.ItemId, StringComparer.OrdinalIgnoreCase)
            .Select(item => string.Join("|", item.SessionId, item.ItemId, item.IntegrityVerified,
                item.Size, item.Sha256, item.FileName, item.OriginalPath)));

    private static BrokerResponse ApplyCatalogReal(string itemId, string sessionId, string profile, byte[] key, PreflightReport preflight, SystemSnapshot snapshot)
    {
        if (NetworkMutationPolicy.IsCatalogMutationBlocked(itemId))
            return new BrokerResponse(false, NetworkMutationPolicy.BlockMessage, sessionId, preflight);

        if (itemId.Equals("ESS-03", StringComparison.OrdinalIgnoreCase))
            return ApplyNtfsTrim(itemId, sessionId, profile, key, preflight);
        if (itemId.Equals("NET-07", StringComparison.OrdinalIgnoreCase))
            return ApplyNetworkRsc(itemId, sessionId, profile, key, preflight, snapshot.NetworkAdapters.FirstOrDefault());
        if (IsHighPerformancePowerPlanItem(itemId))
            return ApplyPowerPlan(itemId, sessionId, profile, key, preflight);
        if (itemId.Equals("NET-01", StringComparison.OrdinalIgnoreCase) || itemId.Equals("NET-06", StringComparison.OrdinalIgnoreCase))
            return ApplyNetworkAdvancedProperty(itemId, sessionId, profile, key, preflight, snapshot.NetworkAdapters);
        if (itemId.Equals("NET-02", StringComparison.OrdinalIgnoreCase))
            return ApplyNetworkRss(itemId, sessionId, profile, key, preflight, snapshot.NetworkAdapters.FirstOrDefault());
        if (itemId.Equals("NET-03", StringComparison.OrdinalIgnoreCase))
            return ApplyTcpAutoTuning(itemId, sessionId, profile, key, preflight);
        if (itemId.Equals("NET-04", StringComparison.OrdinalIgnoreCase))
            return AuditNetworkMtu(itemId, preflight, snapshot.NetworkAdapters);
        if (itemId.Equals("GAM-04", StringComparison.OrdinalIgnoreCase))
            return ApplyAccessibilityHotkeys(itemId, sessionId, profile, key, preflight);
        if (itemId.Equals("PRI-04", StringComparison.OrdinalIgnoreCase))
            return ApplyCeipTasks(itemId, sessionId, profile, key, preflight);
        if (itemId.Equals("USB-01", StringComparison.OrdinalIgnoreCase))
            return ApplyUsbSelectiveSuspend(itemId, sessionId, profile, key, preflight);
        if (CatalogRegistryBatchMap.TryGetValue(itemId, out var batch))
            return ApplyCatalogRegistryBatch(itemId, batch, sessionId, profile, key, preflight);

        HmacJournalWriter writer;
        int seq;
        try { writer = OpenSessionJournal(sessionId, profile, key, out seq); }
        catch (Exception ex) { return new BrokerResponse(false, $"Diário existente não pôde ser validado: {ex.Message}"); }
        using (writer)
        {

        if (CatalogRegistryMap.TryGetValue(itemId, out var reg))
        {
            var before = RegistrySnapshotService.CaptureValue(reg.Path, reg.Name);
            if (before.Exists && before.Kind is not ("DWord" or "QWord" or "String" or "ExpandString"))
                return new BrokerResponse(false, $"Alteração recusada: o valor atual tem tipo {before.Kind}, que esta versão não consegue restaurar com segurança.", sessionId, preflight);

            string expectedValue = Convert.ToString(reg.Value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            if (before.Exists && string.Equals(before.Kind, reg.Kind, StringComparison.OrdinalIgnoreCase) && before.Value == expectedValue)
                return new BrokerResponse(true, "O Windows confirmou que o ajuste já está configurado.", sessionId, preflight,
                    CatalogOutcome: BatchStepOutcome.AlreadyAtTarget);

            string opId = $"op-{seq + 1:D3}";
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "intent",
                ["op"] = opId,
                ["kind"] = "reg",
                ["tweak"] = itemId,
                ["desc"] = $"{reg.Path}\\{reg.Name} = {reg.Value}",
                ["path"] = reg.Path,
                ["name"] = reg.Name,
                ["before"] = new { exists = before.Exists, value = before.Value, kind = before.Kind },
                ["newValue"] = reg.Value.ToString(),
                ["valueKind"] = reg.Kind
            });

            var (root, subKey) = RegistrySnapshotService.ParseHiveAndSubKey(reg.Path);
            using var opened = root!.CreateSubKey(subKey, writable: true);
            opened.SetValue(reg.Name, reg.Value, Enum.Parse<RegistryValueKind>(reg.Kind, ignoreCase: true));

            var after = RegistrySnapshotService.CaptureValue(reg.Path, reg.Name);
            if (!after.Exists || !string.Equals(after.Kind, reg.Kind, StringComparison.OrdinalIgnoreCase) || !string.Equals(after.Value, expectedValue, StringComparison.Ordinal))
            {
                RegistrySnapshotService.RestoreValue(reg.Path, reg.Name, before);
                var restored = RegistrySnapshotService.CaptureValue(reg.Path, reg.Name);
                if (!RegistrySnapshotService.Matches(restored, before))
                    return new BrokerResponse(false, $"Falha ao confirmar {itemId}; a restauração do estado anterior também não pôde ser confirmada. O diário preservou a intenção para recuperação.", sessionId, preflight);
                return new BrokerResponse(false, $"Falha ao confirmar {itemId}; o estado anterior foi restaurado e verificado.", sessionId, preflight);
            }

            writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = opId });
            return new BrokerResponse(true, $"Aplicado {itemId}; o novo valor foi lido de volta e confirmado. O estado anterior está no diário HMAC.", sessionId, preflight);
        }
        return new BrokerResponse(false, $"Ação {itemId} bloqueada: não existe uma implementação verificável no Broker.", sessionId, preflight);
        }
    }

    private sealed record NetworkRscState(bool Ipv4Enabled, bool Ipv6Enabled);
    private sealed record NetworkAdvancedPropertyState(string DisplayValue, string[] RegistryValues);
    private sealed record NetworkAdvancedPropertySnapshot(NetworkAdvancedPropertyState State, string[] ValidDisplayValues, string[] ValidRegistryValues);
    private sealed record ScheduledTaskState(string TaskPath, string TaskName, bool Enabled);
    private sealed record TcpTuningState(string Level);
    private sealed record UsbSelectiveSuspendState(Guid Scheme, int AcIndex);
    private sealed record AccessibilityHotkeyState(uint StickyFlags, uint FilterFlags, uint ToggleFlags);

    private static BrokerResponse ApplyCatalogRegistryBatch(
        string itemId, IReadOnlyList<CatalogRegistryTarget> targets, string sessionId, string profile, byte[] key, PreflightReport preflight)
    {
        HmacJournalWriter writer;
        int seq;
        try { writer = OpenSessionJournal(sessionId, profile, key, out seq); }
        catch (Exception ex) { return new BrokerResponse(false, $"Diário existente não pôde ser validado: {ex.Message}", sessionId, preflight); }

        using (writer)
        {
            var changed = new List<(string OperationId, RegistryOperationState State)>();
            int nextSeq = seq;
            try
            {
                foreach (CatalogRegistryTarget target in targets)
                {
                    RegistryBeforeState before = RegistrySnapshotService.CaptureValue(target.Path, target.Name);
                    string expectedValue = Convert.ToString(target.Value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                    string expectedKind = target.Kind;
                    if (before.Exists && before.Kind is not ("DWord" or "QWord" or "String" or "ExpandString"))
                        throw new InvalidOperationException($"{target.Name}: o tipo de valor {before.Kind} não tem restauração verificada.");
                    if (before.Exists && string.Equals(before.Kind, expectedKind, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(before.Value, expectedValue, StringComparison.Ordinal)) continue;

                    string opId = $"op-{++nextSeq:D3}";
                    var state = new RegistryOperationState(
                        target.Path, target.Name, before,
                        new RegistryBeforeState(true, expectedValue, expectedKind));
                    writer.AppendRaw(new Dictionary<string, object?>
                    {
                        ["type"] = "intent", ["op"] = opId, ["kind"] = "reg", ["tweak"] = itemId,
                        ["desc"] = $"{target.Path}\\{target.Name} = {expectedValue}",
                        ["path"] = target.Path, ["name"] = target.Name,
                        ["before"] = new { exists = before.Exists, value = before.Value, kind = before.Kind },
                        ["newValue"] = expectedValue, ["valueKind"] = expectedKind
                    });

                    try
                    {
                        WriteRegistryTarget(target);
                        if (!RegistrySnapshotService.Matches(RegistrySnapshotService.CaptureValue(target.Path, target.Name), state.ExpectedAfter))
                            throw new InvalidOperationException($"O valor {target.Name} não foi confirmado após a escrita.");
                        writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = opId });
                        changed.Add((opId, state));
                    }
                    catch
                    {
                        try
                        {
                            RestoreRegistryOperation(state);
                            writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "reverted", ["op"] = opId });
                        }
                        catch { }
                        throw;
                    }
                }
            }
            catch (Exception ex)
            {
                var rollbackFailures = new List<string>();
                foreach (var operation in changed.AsEnumerable().Reverse())
                {
                    try
                    {
                        RestoreRegistryOperation(operation.State);
                        writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "reverted", ["op"] = operation.OperationId });
                    }
                    catch (Exception rollbackEx) { rollbackFailures.Add($"{operation.OperationId}: {rollbackEx.Message}"); }
                }
                string rollbackText = rollbackFailures.Count == 0
                    ? " As alterações parciais desta etapa foram restauradas e conferidas."
                    : $" Algumas restaurações ficaram pendentes: {string.Join("; ", rollbackFailures)}. Consulte o diário HMAC.";
                return new BrokerResponse(false, $"O ajuste {itemId} não foi concluído: {ex.Message}.{rollbackText}", sessionId, preflight);
            }

            return new BrokerResponse(true,
                changed.Count == 0
                    ? $"{itemId} já estava configurado. Nenhuma alteração foi necessária."
                    : $"{itemId}: {changed.Count} preferência(s) foram aplicadas e conferidas. Cada valor anterior foi registrado individualmente para reversão.",
                sessionId, preflight, CatalogOutcome: changed.Count == 0 ? BatchStepOutcome.AlreadyAtTarget : null);
        }
    }

    private static void WriteRegistryTarget(CatalogRegistryTarget target)
    {
        var (root, subKey) = RegistrySnapshotService.ParseHiveAndSubKey(target.Path);
        if (root is null) throw new InvalidDataException("Hive do Registro não permitido.");
        using var opened = root.CreateSubKey(subKey, writable: true);
        opened.SetValue(target.Name, target.Value, Enum.Parse<RegistryValueKind>(target.Kind, ignoreCase: true));
    }

    private static BrokerResponse ApplyAccessibilityHotkeys(string itemId, string sessionId, string profile, byte[] key, PreflightReport preflight)
    {
        AccessibilityHotkeyState before;
        try { before = ReadAccessibilityHotkeys(); }
        catch (Exception ex) { return new BrokerResponse(false, $"Não foi possível ler as preferências de acessibilidade ({ex.GetType().Name}); nada foi alterado.", sessionId, preflight); }
        var expected = new AccessibilityHotkeyState(
            before.StickyFlags & ~AccessibilityHotkeyActive,
            before.FilterFlags & ~AccessibilityHotkeyActive,
            before.ToggleFlags & ~AccessibilityHotkeyActive);
        if (expected == before)
            return new BrokerResponse(true, "Os atalhos já estão desativados. Nenhuma mudança foi necessária.",
                sessionId, preflight, CatalogOutcome: BatchStepOutcome.AlreadyAtTarget);

        HmacJournalWriter writer;
        int seq;
        try { writer = OpenSessionJournal(sessionId, profile, key, out seq); }
        catch (Exception ex) { return new BrokerResponse(false, $"Diário existente não pôde ser validado: {ex.Message}", sessionId, preflight); }
        using (writer)
        {
            string opId = $"op-{seq + 1:D3}";
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "intent", ["op"] = opId, ["kind"] = "accessibility-hotkeys", ["tweak"] = itemId,
                ["before"] = new { stickyFlags = before.StickyFlags, filterFlags = before.FilterFlags, toggleFlags = before.ToggleFlags },
                ["expectedAfter"] = new { stickyFlags = expected.StickyFlags, filterFlags = expected.FilterFlags, toggleFlags = expected.ToggleFlags }
            });
            try
            {
                SetAccessibilityHotkeys(expected);
                if (ReadAccessibilityHotkeys() != expected)
                    throw new InvalidOperationException("O Windows não confirmou a desativação dos atalhos.");
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = opId });
                return new BrokerResponse(true, "Os atalhos foram desativados e conferidos. Sticky Keys, Filter Keys e Toggle Keys mantêm o restante de suas preferências; a operação pode ser revertida.", sessionId, preflight);
            }
            catch (Exception ex)
            {
                try
                {
                    SetAccessibilityHotkeys(before);
                    if (ReadAccessibilityHotkeys() != before) throw new InvalidOperationException("A leitura de retorno ainda difere do estado anterior.");
                    writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "reverted", ["op"] = opId });
                    return new BrokerResponse(false, $"Os atalhos não foram confirmados ({ex.GetType().Name}); as preferências originais foram restauradas.", sessionId, preflight);
                }
                catch (Exception rollbackEx)
                {
                    return new BrokerResponse(false, $"A alteração falhou ({ex.GetType().Name}) e a restauração não foi confirmada ({rollbackEx.GetType().Name}). Consulte o diário da sessão para recuperar as preferências.", sessionId, preflight);
                }
            }
        }
    }

    private static AccessibilityHotkeyState ReadAccessibilityHotkeys()
    {
        var sticky = new StickyKeysNative { Size = (uint)Marshal.SizeOf<StickyKeysNative>() };
        var filter = new FilterKeysNative { Size = (uint)Marshal.SizeOf<FilterKeysNative>() };
        var toggle = new ToggleKeysNative { Size = (uint)Marshal.SizeOf<ToggleKeysNative>() };
        if (!SystemParametersInfoSticky(0x003A, sticky.Size, ref sticky, 0) ||
            !SystemParametersInfoFilter(0x0032, filter.Size, ref filter, 0) ||
            !SystemParametersInfoToggle(0x0034, toggle.Size, ref toggle, 0))
            throw new InvalidOperationException($"SystemParametersInfo não conseguiu ler as preferências (Win32 {Marshal.GetLastWin32Error()}).");
        return new AccessibilityHotkeyState(sticky.Flags, filter.Flags, toggle.Flags);
    }

    private static void SetAccessibilityHotkeys(AccessibilityHotkeyState state)
    {
        uint persistAndNotify = SystemParameterUpdateIniFile | SystemParameterSendChange;
        var sticky = new StickyKeysNative { Size = (uint)Marshal.SizeOf<StickyKeysNative>() };
        var filter = new FilterKeysNative { Size = (uint)Marshal.SizeOf<FilterKeysNative>() };
        var toggle = new ToggleKeysNative { Size = (uint)Marshal.SizeOf<ToggleKeysNative>() };
        if (!SystemParametersInfoSticky(0x003A, sticky.Size, ref sticky, 0) ||
            !SystemParametersInfoFilter(0x0032, filter.Size, ref filter, 0) ||
            !SystemParametersInfoToggle(0x0034, toggle.Size, ref toggle, 0))
            throw new InvalidOperationException($"SystemParametersInfo não conseguiu reler as preferências (Win32 {Marshal.GetLastWin32Error()}).");
        sticky.Flags = state.StickyFlags;
        filter.Flags = state.FilterFlags;
        toggle.Flags = state.ToggleFlags;
        if (!SystemParametersInfoSticky(0x003B, sticky.Size, ref sticky, persistAndNotify) ||
            !SystemParametersInfoFilter(0x0033, filter.Size, ref filter, persistAndNotify) ||
            !SystemParametersInfoToggle(0x0035, toggle.Size, ref toggle, persistAndNotify))
            throw new InvalidOperationException($"SystemParametersInfo não conseguiu atualizar as preferências (Win32 {Marshal.GetLastWin32Error()}).");
    }

    private static BrokerResponse ApplyNtfsTrim(string itemId, string sessionId, string profile, byte[] key, PreflightReport preflight)
    {
        HmacJournalWriter writer;
        int seq;
        try { writer = OpenSessionJournal(sessionId, profile, key, out seq); }
        catch (Exception ex) { return new BrokerResponse(false, $"Diário existente não pôde ser validado: {ex.Message}", sessionId, preflight); }

        using (writer)
        {
            int before;
            try { before = QueryNtfsDisableDeleteNotify(); }
            catch (Exception ex) { return new BrokerResponse(false, $"Não foi possível confirmar o estado atual de TRIM ({ex.GetType().Name}); nada foi alterado.",
                sessionId, preflight, CatalogOutcome: BatchStepOutcome.Skipped); }
            if (before == 0)
                return new BrokerResponse(true, "O TRIM do NTFS já está habilitado. Nenhuma mudança foi necessária.",
                    sessionId, preflight, CatalogOutcome: BatchStepOutcome.AlreadyAtTarget);

            string opId = $"op-{seq + 1:D3}";
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "intent", ["op"] = opId, ["kind"] = "fsutil-trim", ["tweak"] = itemId,
                ["before"] = new { disableDeleteNotify = before }, ["expectedAfter"] = new { disableDeleteNotify = 0 }
            });

            try
            {
                SetNtfsDisableDeleteNotify(0);
                int after = QueryNtfsDisableDeleteNotify();
                if (after != 0) throw new InvalidOperationException("O Windows não confirmou TRIM habilitado para NTFS.");
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = opId });
                return new BrokerResponse(true, "TRIM do NTFS habilitado e confirmado pela consulta do Windows. Estado anterior registrado no diário HMAC.", sessionId, preflight);
            }
            catch (Exception ex)
            {
                try
                {
                    SetNtfsDisableDeleteNotify(before);
                    if (QueryNtfsDisableDeleteNotify() != before)
                        throw new InvalidOperationException("O valor anterior de TRIM não foi confirmado.");
                }
                catch (Exception rollbackEx)
                {
                    return new BrokerResponse(false, $"A alteração de TRIM falhou ({ex.GetType().Name}) e a restauração automática não foi confirmada ({rollbackEx.GetType().Name}). O diário preservou o estado para recuperação.", sessionId, preflight);
                }
                return new BrokerResponse(false, $"A alteração de TRIM não foi confirmada ({ex.GetType().Name}); o estado anterior foi restaurado e verificado.", sessionId, preflight);
            }
        }
    }

    private static int QueryNtfsDisableDeleteNotify()
    {
        string output = RunSystemCommandCapture("fsutil.exe", ["behavior", "query", "DisableDeleteNotify"], 15_000);
        return WindowsCollectors.ParseNtfsTrimState(output)
            ?? throw new InvalidDataException("A resposta do fsutil não continha o estado esperado para NTFS.");
    }

    private static void SetNtfsDisableDeleteNotify(int value)
    {
        if (value is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(value));
        RunSystemCommandCapture("fsutil.exe", ["behavior", "set", "DisableDeleteNotify", "NTFS", value.ToString()], 15_000);
    }

    private static BrokerResponse ApplyNetworkRsc(string itemId, string sessionId, string profile, byte[] key, PreflightReport preflight, NetworkSummary? activeNetwork)
    {
        if (activeNetwork is null)
            return new BrokerResponse(false, "Não foi encontrada uma interface ativa para o teste RSC. Nada foi alterado.", sessionId, preflight);

        HmacJournalWriter writer;
        int seq;
        try { writer = OpenSessionJournal(sessionId, profile, key, out seq); }
        catch (Exception ex) { return new BrokerResponse(false, $"Diário existente não pôde ser validado: {ex.Message}", sessionId, preflight); }

        using (writer)
        {
            NetworkRscState before;
            try { before = ReadNetworkRscState(activeNetwork.AdapterName); }
            catch (Exception ex) { return new BrokerResponse(false, $"A interface ativa não oferece leitura RSC confiável ({ex.GetType().Name}); nada foi alterado.", sessionId, preflight); }
            if (!before.Ipv4Enabled && !before.Ipv6Enabled)
                return new BrokerResponse(false, "RSC já está desligado para IPv4 e IPv6 nesta interface. Nenhuma mudança foi necessária.", sessionId, preflight);

            string opId = $"op-{seq + 1:D3}";
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "intent", ["op"] = opId, ["kind"] = "net-rsc", ["tweak"] = itemId,
                ["interfaceDescription"] = activeNetwork.AdapterName,
                ["before"] = new { ipv4Enabled = before.Ipv4Enabled, ipv6Enabled = before.Ipv6Enabled },
                ["expectedAfter"] = new { ipv4Enabled = false, ipv6Enabled = false }
            });

            try
            {
                SetNetworkRscState(activeNetwork.AdapterName, new NetworkRscState(false, false));
                NetworkRscState after = ReadNetworkRscState(activeNetwork.AdapterName);
                if (after.Ipv4Enabled || after.Ipv6Enabled)
                    throw new InvalidOperationException("O Windows não confirmou RSC desligado nas duas pilhas.");
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = opId });
                return new BrokerResponse(true,
                    $"RSC desligado e confirmado em IPv4/IPv6 na interface ativa {activeNetwork.Kind} ({activeNetwork.AdapterName}). Pode ser necessário reconectar a rede; o estado anterior ficou no diário HMAC.",
                    sessionId, preflight);
            }
            catch (Exception ex)
            {
                try
                {
                    SetNetworkRscState(activeNetwork.AdapterName, before);
                    if (ReadNetworkRscState(activeNetwork.AdapterName) != before)
                        throw new InvalidOperationException("Os valores RSC anteriores não foram confirmados.");
                }
                catch (Exception rollbackEx)
                {
                    return new BrokerResponse(false, $"O teste RSC falhou ({ex.GetType().Name}) e a restauração automática não foi confirmada ({rollbackEx.GetType().Name}). O diário preservou o estado para recuperação.", sessionId, preflight);
                }
                return new BrokerResponse(false, $"O teste RSC não foi confirmado ({ex.GetType().Name}); IPv4/IPv6 foram restaurados e conferidos.", sessionId, preflight);
            }
        }
    }

    private static NetworkRscState ReadNetworkRscState(string interfaceDescription)
    {
        NetworkRscConfiguration state = WindowsNetworkAdapterCim.ReadRsc(interfaceDescription);
        return new NetworkRscState(state.Ipv4Enabled, state.Ipv6Enabled);
    }

    private static void SetNetworkRscState(string interfaceDescription, NetworkRscState state)
    {
        WindowsNetworkAdapterCim.SetRsc(interfaceDescription, new NetworkRscConfiguration(state.Ipv4Enabled, state.Ipv6Enabled));
    }

    private static BrokerResponse ApplyNetworkRss(string itemId, string sessionId, string profile, byte[] key, PreflightReport preflight, NetworkSummary? activeNetwork)
    {
        if (activeNetwork is null)
            return new BrokerResponse(false, "Não há adaptador ativo para consultar RSS. Nada foi alterado.", sessionId, preflight);
        bool before;
        try { before = ReadNetworkRssState(activeNetwork.AdapterName); }
        catch (Exception ex) { return new BrokerResponse(false, $"O driver não forneceu uma leitura RSS confiável ({ex.GetType().Name}); nada foi alterado.", sessionId, preflight); }
        if (before) return new BrokerResponse(true, "RSS já está ligado nesta interface. Nenhuma mudança foi necessária.", sessionId, preflight);

        HmacJournalWriter writer;
        int seq;
        try { writer = OpenSessionJournal(sessionId, profile, key, out seq); }
        catch (Exception ex) { return new BrokerResponse(false, $"Diário existente não pôde ser validado: {ex.Message}", sessionId, preflight); }
        using (writer)
        {
            string opId = $"op-{seq + 1:D3}";
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "intent", ["op"] = opId, ["kind"] = "net-rss", ["tweak"] = itemId,
                ["interfaceDescription"] = activeNetwork.AdapterName,
                ["beforeEnabled"] = before, ["expectedEnabled"] = true
            });
            try
            {
                SetNetworkRssState(activeNetwork.AdapterName, true);
                if (!ReadNetworkRssState(activeNetwork.AdapterName)) throw new InvalidOperationException("O Windows não confirmou RSS ligado.");
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = opId });
                return new BrokerResponse(true, $"RSS foi ligado e conferido em {activeNetwork.Kind} ({activeNetwork.AdapterName}). O estado anterior está registrado para reversão.", sessionId, preflight);
            }
            catch (Exception ex)
            {
                try
                {
                    SetNetworkRssState(activeNetwork.AdapterName, before);
                    if (ReadNetworkRssState(activeNetwork.AdapterName) != before) throw new InvalidOperationException("RSS anterior não foi confirmado.");
                    writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "reverted", ["op"] = opId });
                    return new BrokerResponse(false, $"RSS não foi confirmado ({ex.GetType().Name}); o estado anterior foi restaurado.", sessionId, preflight);
                }
                catch (Exception rollbackEx)
                {
                    return new BrokerResponse(false, $"RSS falhou ({ex.GetType().Name}) e a restauração também não foi confirmada ({rollbackEx.GetType().Name}). Consulte o diário.", sessionId, preflight);
                }
            }
        }
    }

    private static bool ReadNetworkRssState(string interfaceDescription)
    {
        return WindowsNetworkAdapterCim.ReadRss(interfaceDescription);
    }

    private static void SetNetworkRssState(string interfaceDescription, bool enabled)
    {
        WindowsNetworkAdapterCim.SetRss(interfaceDescription, enabled);
    }

    private static bool TryGetAllowedNetworkRssIntent(JsonElement intent, out string interfaceDescription, out bool before, out bool expectedAfter)
    {
        interfaceDescription = string.Empty; before = true; expectedAfter = false;
        string tweak = intent.TryGetProperty("tweak", out var tweakElement) ? tweakElement.GetString() ?? string.Empty : string.Empty;
        string description = intent.TryGetProperty("interfaceDescription", out var descriptionElement) ? descriptionElement.GetString() ?? string.Empty : string.Empty;
        if (!tweak.Equals("NET-02", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(description) || description.Length > 512 ||
            !intent.TryGetProperty("beforeEnabled", out var beforeElement) || beforeElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !intent.TryGetProperty("expectedEnabled", out var afterElement) || afterElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
        before = beforeElement.GetBoolean(); expectedAfter = afterElement.GetBoolean(); interfaceDescription = description;
        return !before && expectedAfter;
    }

    private static void RestoreNetworkRssOperation(JsonElement intent)
    {
        if (!TryGetAllowedNetworkRssIntent(intent, out string description, out bool before, out bool expected))
            throw new InvalidDataException("A intenção RSS não corresponde ao ajuste permitido.");
        bool current = ReadNetworkRssState(description);
        if (current == expected) SetNetworkRssState(description, before);
        else if (current != before) throw new InvalidOperationException("O estado RSS mudou após a aplicação; a reversão foi bloqueada.");
        if (ReadNetworkRssState(description) != before) throw new InvalidOperationException("O estado RSS anterior não foi restaurado e confirmado.");
    }

    private static BrokerResponse ApplyNetworkAdvancedProperty(string itemId, string sessionId, string profile, byte[] key, PreflightReport preflight, IReadOnlyList<NetworkSummary> adapters)
    {
        string keyword = itemId.Equals("NET-01", StringComparison.OrdinalIgnoreCase) ? "*EEE" : "*InterruptModeration";
        NetworkSummary? adapter = adapters.FirstOrDefault(x => x.Kind.Equals("Ethernet", StringComparison.OrdinalIgnoreCase));
        if (adapter is null) return new BrokerResponse(false, "Não há adaptador Ethernet ativo para este teste. Nada foi alterado.", sessionId, preflight);

        NetworkAdvancedPropertySnapshot current;
        try { current = ReadNetworkAdvancedProperty(adapter.AdapterName, keyword); }
        catch (Exception ex) { return new BrokerResponse(false, $"O driver não forneceu a propriedade {keyword} ({ex.GetType().Name}); nada foi alterado.", sessionId, preflight); }
        if (!TryGetAdvertisedDisabledValue(current, out string disabledValue))
            return new BrokerResponse(false, $"O driver de {adapter.AdapterName} não anunciou um valor Disabled seguro para {keyword}; nenhuma alteração foi feita.", sessionId, preflight);
        if (current.State.RegistryValues.SequenceEqual(new[] { disabledValue }, StringComparer.OrdinalIgnoreCase))
            return new BrokerResponse(true, $"{keyword} já está desativado em {adapter.AdapterName}. Nenhuma mudança foi necessária.", sessionId, preflight);

        HmacJournalWriter writer;
        int seq;
        try { writer = OpenSessionJournal(sessionId, profile, key, out seq); }
        catch (Exception ex) { return new BrokerResponse(false, $"Diário existente não pôde ser validado: {ex.Message}", sessionId, preflight); }
        using (writer)
        {
            string opId = $"op-{seq + 1:D3}";
            var expected = new NetworkAdvancedPropertyState("Disabled", [disabledValue]);
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "intent", ["op"] = opId, ["kind"] = "net-advanced-property", ["tweak"] = itemId,
                ["interfaceDescription"] = adapter.AdapterName, ["registryKeyword"] = keyword,
                ["before"] = new { displayValue = current.State.DisplayValue, registryValues = current.State.RegistryValues },
                ["expectedAfter"] = new { displayValue = expected.DisplayValue, registryValues = expected.RegistryValues }
            });
            try
            {
                SetNetworkAdvancedProperty(adapter.AdapterName, keyword, expected.RegistryValues);
                NetworkAdvancedPropertyState after = ReadNetworkAdvancedProperty(adapter.AdapterName, keyword).State;
                if (!NetworkAdvancedStateEquals(after, expected)) throw new InvalidOperationException("O driver não confirmou o valor Disabled.");
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = opId });
                return new BrokerResponse(true, $"{keyword} foi desativado e conferido em {adapter.AdapterName}. Isso é um teste A/B; uso de energia (EEE) ou CPU (Interrupt Moderation) pode mudar. O valor anterior está no diário.", sessionId, preflight);
            }
            catch (Exception ex)
            {
                try
                {
                    SetNetworkAdvancedProperty(adapter.AdapterName, keyword, current.State.RegistryValues);
                    if (!NetworkAdvancedStateEquals(ReadNetworkAdvancedProperty(adapter.AdapterName, keyword).State, current.State))
                        throw new InvalidOperationException("A leitura ainda difere do valor original.");
                    writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "reverted", ["op"] = opId });
                    return new BrokerResponse(false, $"A propriedade não foi confirmada ({ex.GetType().Name}); o valor anterior foi restaurado.", sessionId, preflight);
                }
                catch (Exception rollbackEx)
                {
                    return new BrokerResponse(false, $"A propriedade falhou ({ex.GetType().Name}) e a restauração não foi confirmada ({rollbackEx.GetType().Name}). Consulte o diário.", sessionId, preflight);
                }
            }
        }
    }

    private static NetworkAdvancedPropertySnapshot ReadNetworkAdvancedProperty(string interfaceDescription, string keyword)
    {
        if (keyword is not ("*EEE" or "*InterruptModeration")) throw new InvalidDataException("Propriedade avançada não permitida.");
        NetworkAdvancedPropertyConfiguration property = WindowsNetworkAdapterCim.ReadAdvancedProperty(interfaceDescription, keyword);
        return new NetworkAdvancedPropertySnapshot(
            new NetworkAdvancedPropertyState(property.DisplayValue, property.RegistryValues),
            property.ValidDisplayValues,
            property.ValidRegistryValues);
    }

    private static bool TryGetAdvertisedDisabledValue(NetworkAdvancedPropertySnapshot snapshot, out string value)
    {
        for (int i = 0; i < snapshot.ValidDisplayValues.Length && i < snapshot.ValidRegistryValues.Length; i++)
        {
            string display = snapshot.ValidDisplayValues[i];
            if (display.Contains("disabled", StringComparison.OrdinalIgnoreCase) ||
                display.Contains("desativ", StringComparison.OrdinalIgnoreCase) ||
                display.Contains("desabil", StringComparison.OrdinalIgnoreCase) ||
                display.Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                value = snapshot.ValidRegistryValues[i];
                return true;
            }
        }
        if (snapshot.ValidRegistryValues.Contains("0", StringComparer.OrdinalIgnoreCase))
        {
            value = "0";
            return true;
        }
        value = string.Empty;
        return false;
    }

    private static void SetNetworkAdvancedProperty(string interfaceDescription, string keyword, IReadOnlyList<string> registryValues)
    {
        if (keyword is not ("*EEE" or "*InterruptModeration") || registryValues.Count is < 1 or > 8 ||
            registryValues.Any(value => value.Length > 64 || value.Any(ch => !char.IsLetterOrDigit(ch) && ch is not ('_' or '-' or '.'))))
            throw new InvalidDataException("Valor de propriedade avançada fora da lista permitida.");
        WindowsNetworkAdapterCim.SetAdvancedProperty(interfaceDescription, keyword, registryValues);
    }

    private static string[] ReadJsonStringArray(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() ?? string.Empty : item.ToString()).ToArray();
        if (element.ValueKind == JsonValueKind.String) return [element.GetString() ?? string.Empty];
        return [];
    }

    private static bool NetworkAdvancedStateEquals(NetworkAdvancedPropertyState left, NetworkAdvancedPropertyState right) =>
        left.RegistryValues.SequenceEqual(right.RegistryValues, StringComparer.OrdinalIgnoreCase);

    private static bool TryGetAllowedNetworkAdvancedIntent(JsonElement intent, out string interfaceDescription, out string keyword,
        out NetworkAdvancedPropertyState before, out NetworkAdvancedPropertyState expectedAfter)
    {
        interfaceDescription = string.Empty; keyword = string.Empty;
        before = new NetworkAdvancedPropertyState(string.Empty, []); expectedAfter = new NetworkAdvancedPropertyState(string.Empty, []);
        string tweak = intent.TryGetProperty("tweak", out var tweakElement) ? tweakElement.GetString() ?? string.Empty : string.Empty;
        string expectedKeyword = tweak.ToUpperInvariant() switch { "NET-01" => "*EEE", "NET-06" => "*InterruptModeration", _ => string.Empty };
        string description = intent.TryGetProperty("interfaceDescription", out var descElement) ? descElement.GetString() ?? string.Empty : string.Empty;
        string recordedKeyword = intent.TryGetProperty("registryKeyword", out var keywordElement) ? keywordElement.GetString() ?? string.Empty : string.Empty;
        if (expectedKeyword.Length == 0 || !recordedKeyword.Equals(expectedKeyword, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(description) || description.Length > 512 ||
            !intent.TryGetProperty("before", out var beforeObject) || !intent.TryGetProperty("expectedAfter", out var afterObject) ||
            beforeObject.ValueKind != JsonValueKind.Object || afterObject.ValueKind != JsonValueKind.Object ||
            !beforeObject.TryGetProperty("registryValues", out var beforeValues) ||
            !afterObject.TryGetProperty("registryValues", out var afterValues)) return false;
        string[] beforeArray = ReadJsonStringArray(beforeValues);
        string[] afterArray = ReadJsonStringArray(afterValues);
        if (beforeArray.Length is < 1 or > 8 || afterArray.Length is < 1 or > 8 ||
            beforeArray.Concat(afterArray).Any(value => value.Length > 64 || value.Any(ch => !char.IsLetterOrDigit(ch) && ch is not ('_' or '-' or '.'))) ||
            beforeArray.SequenceEqual(afterArray, StringComparer.OrdinalIgnoreCase)) return false;
        interfaceDescription = description; keyword = expectedKeyword;
        before = new NetworkAdvancedPropertyState(beforeObject.TryGetProperty("displayValue", out var beforeDisplay) ? beforeDisplay.GetString() ?? string.Empty : string.Empty, beforeArray);
        expectedAfter = new NetworkAdvancedPropertyState(afterObject.TryGetProperty("displayValue", out var afterDisplay) ? afterDisplay.GetString() ?? string.Empty : string.Empty, afterArray);
        return true;
    }

    private static void RestoreNetworkAdvancedPropertyOperation(JsonElement intent)
    {
        if (!TryGetAllowedNetworkAdvancedIntent(intent, out string description, out string keyword, out var before, out var expected))
            throw new InvalidDataException("A intenção de propriedade de rede não corresponde a uma operação permitida.");
        NetworkAdvancedPropertyState current = ReadNetworkAdvancedProperty(description, keyword).State;
        if (NetworkAdvancedStateEquals(current, expected)) SetNetworkAdvancedProperty(description, keyword, before.RegistryValues);
        else if (!NetworkAdvancedStateEquals(current, before)) throw new InvalidOperationException("A propriedade da placa mudou após o ajuste; a reversão foi bloqueada.");
        if (!NetworkAdvancedStateEquals(ReadNetworkAdvancedProperty(description, keyword).State, before))
            throw new InvalidOperationException("O valor anterior da propriedade de rede não foi restaurado e confirmado.");
    }

    private static BrokerResponse ApplyTcpAutoTuning(string itemId, string sessionId, string profile, byte[] key, PreflightReport preflight)
    {
        string before;
        try { before = ReadTcpAutoTuningLevel(); }
        catch (Exception ex) { return new BrokerResponse(false, $"Não foi possível interpretar a configuração TCP do Windows ({ex.GetType().Name}); nada foi alterado.", sessionId, preflight); }
        if (before.Equals("normal", StringComparison.OrdinalIgnoreCase))
            return new BrokerResponse(true, "O ajuste automático TCP já está em Normal. Nenhuma mudança foi necessária.", sessionId, preflight);

        HmacJournalWriter writer;
        int seq;
        try { writer = OpenSessionJournal(sessionId, profile, key, out seq); }
        catch (Exception ex) { return new BrokerResponse(false, $"Diário existente não pôde ser validado: {ex.Message}", sessionId, preflight); }
        using (writer)
        {
            string opId = $"op-{seq + 1:D3}";
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "intent", ["op"] = opId, ["kind"] = "tcp-autotuning", ["tweak"] = itemId,
                ["beforeLevel"] = before, ["expectedLevel"] = "normal"
            });
            try
            {
                SetTcpAutoTuningLevel("normal");
                string after = ReadTcpAutoTuningLevel();
                if (!after.Equals("normal", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("O Windows não confirmou autotuninglevel=normal.");
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = opId });
                return new BrokerResponse(true, $"O ajuste automático TCP foi restaurado de {before} para Normal e conferido. O valor anterior está no diário para reversão.", sessionId, preflight);
            }
            catch (Exception ex)
            {
                try
                {
                    SetTcpAutoTuningLevel(before);
                    if (!ReadTcpAutoTuningLevel().Equals(before, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("O nível TCP anterior não foi confirmado.");
                    writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "reverted", ["op"] = opId });
                    return new BrokerResponse(false, $"O ajuste TCP não foi confirmado ({ex.GetType().Name}); o nível anterior foi restaurado.", sessionId, preflight);
                }
                catch (Exception rollbackEx)
                {
                    return new BrokerResponse(false, $"O ajuste TCP falhou ({ex.GetType().Name}) e a restauração não foi confirmada ({rollbackEx.GetType().Name}). Consulte o diário.", sessionId, preflight);
                }
            }
        }
    }

    private static readonly string[] AllowedTcpTuningLevels = ["disabled", "highlyrestricted", "restricted", "normal", "experimental"];

    private static string ReadTcpAutoTuningLevel()
    {
        string output = RunSystemCommandCapture("netsh.exe", ["int", "tcp", "show", "global"], 15_000);
        foreach (string candidate in new[] { "highlyrestricted", "restricted", "experimental", "disabled", "normal" })
            if (Regex.IsMatch(output, $@"(?i)\b{Regex.Escape(candidate)}\b")) return candidate;
        throw new InvalidDataException("netsh não retornou um nível TCP conhecido.");
    }

    private static void SetTcpAutoTuningLevel(string level)
    {
        if (!AllowedTcpTuningLevels.Contains(level, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Nível TCP fora da lista permitida.");
        RunSystemCommandCapture("netsh.exe", ["int", "tcp", "set", "global", $"autotuninglevel={level}"], 15_000);
    }

    private static bool TryGetAllowedTcpAutoTuningIntent(JsonElement intent, out string before, out string expected)
    {
        before = string.Empty; expected = string.Empty;
        string tweak = intent.TryGetProperty("tweak", out var tweakElement) ? tweakElement.GetString() ?? string.Empty : string.Empty;
        string beforeValue = intent.TryGetProperty("beforeLevel", out var beforeElement) ? beforeElement.GetString() ?? string.Empty : string.Empty;
        string expectedValue = intent.TryGetProperty("expectedLevel", out var afterElement) ? afterElement.GetString() ?? string.Empty : string.Empty;
        if (!tweak.Equals("NET-03", StringComparison.OrdinalIgnoreCase) ||
            !AllowedTcpTuningLevels.Contains(beforeValue, StringComparer.OrdinalIgnoreCase) ||
            !expectedValue.Equals("normal", StringComparison.OrdinalIgnoreCase) ||
            beforeValue.Equals(expectedValue, StringComparison.OrdinalIgnoreCase)) return false;
        before = beforeValue.ToLowerInvariant(); expected = "normal"; return true;
    }

    private static void RestoreTcpAutoTuningOperation(JsonElement intent)
    {
        if (!TryGetAllowedTcpAutoTuningIntent(intent, out string before, out string expected))
            throw new InvalidDataException("A intenção TCP não corresponde ao ajuste permitido.");
        string current = ReadTcpAutoTuningLevel();
        if (current.Equals(expected, StringComparison.OrdinalIgnoreCase)) SetTcpAutoTuningLevel(before);
        else if (!current.Equals(before, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("O nível TCP mudou após o ajuste; a reversão foi bloqueada para preservar a configuração mais recente.");
        if (!ReadTcpAutoTuningLevel().Equals(before, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("O nível TCP anterior não foi restaurado e confirmado.");
    }

    private static BrokerResponse AuditNetworkMtu(string itemId, PreflightReport preflight, IReadOnlyList<NetworkSummary> adapters)
    {
        if (adapters.Count == 0) return new BrokerResponse(false, "Não há adaptador ativo para consultar MTU.", Preflight: preflight,
            CatalogOutcome: BatchStepOutcome.Incompatible);
        string report = string.Join(" | ", adapters.Select(x => $"{x.Kind} {x.AdapterName}: MTU {x.Mtu?.ToString() ?? "não consultado"} bytes"));
        return new BrokerResponse(true,
            $"Auditoria somente leitura concluída. {report}. O My Tali não alterou MTU: valores adequados dependem de PPPoE, VPN e do caminho até o destino.",
            Preflight: preflight);
    }

    private static BrokerResponse ApplyUsbSelectiveSuspend(string itemId, string sessionId, string profile, byte[] key, PreflightReport preflight)
    {
        UsbSelectiveSuspendState before;
        try { before = ReadUsbSelectiveSuspendState(); }
        catch (Exception ex) { return new BrokerResponse(false, $"Não foi possível consultar a suspensão USB do plano de energia ({DescribePowerFailure(ex)}); nada foi alterado.", sessionId, preflight); }
        UsbSelectiveSuspendAction action = UsbSelectiveSuspendPolicy.GetAction(before.AcIndex);
        if (action == UsbSelectiveSuspendAction.AlreadyDisabled)
            return new BrokerResponse(true, "A suspensão seletiva USB já está desligada na alimentação AC. Nenhuma mudança foi necessária.", sessionId, preflight);
        if (action == UsbSelectiveSuspendAction.Unknown)
            return new BrokerResponse(false, $"O índice USB atual ({before.AcIndex}) não é reconhecido com segurança; nada foi alterado.", sessionId, preflight);

        HmacJournalWriter writer;
        int seq;
        try { writer = OpenSessionJournal(sessionId, profile, key, out seq); }
        catch (Exception ex) { return new BrokerResponse(false, $"Diário existente não pôde ser validado: {ex.Message}", sessionId, preflight); }
        using (writer)
        {
            string opId = $"op-{seq + 1:D3}";
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "intent", ["op"] = opId, ["kind"] = "usb-selective", ["tweak"] = itemId,
                ["schemeGuid"] = before.Scheme.ToString("D"), ["beforeAcIndex"] = before.AcIndex, ["expectedAcIndex"] = 0
            });
            try
            {
                SetUsbSelectiveSuspendState(before.Scheme, 0);
                if (ReadUsbSelectiveSuspendIndex(before.Scheme) != 0) throw new InvalidOperationException("O Windows não confirmou a suspensão USB desligada.");
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = opId });
                return new BrokerResponse(true, "A suspensão seletiva USB foi desligada apenas na alimentação AC do plano ativo e conferida. O valor original está no diário; portas ociosas podem consumir um pouco mais.", sessionId, preflight);
            }
            catch (Exception ex)
            {
                try
                {
                    SetUsbSelectiveSuspendState(before.Scheme, before.AcIndex);
                    if (ReadUsbSelectiveSuspendIndex(before.Scheme) != before.AcIndex) throw new InvalidOperationException("O índice USB anterior não foi confirmado.");
                    writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "reverted", ["op"] = opId });
                    return new BrokerResponse(false, $"A alteração USB não foi confirmada ({DescribePowerFailure(ex)}); o valor anterior foi restaurado.", sessionId, preflight);
                }
                catch (Exception rollbackEx)
                {
                    return new BrokerResponse(false, $"A alteração USB falhou ({DescribePowerFailure(ex)}) e a restauração não foi confirmada ({DescribePowerFailure(rollbackEx)}). Consulte o diário.", sessionId, preflight);
                }
            }
        }
    }

    private static UsbSelectiveSuspendState ReadUsbSelectiveSuspendState()
    {
        Guid scheme = WindowsPowerPlanSettings.GetActiveScheme();
        return new UsbSelectiveSuspendState(scheme, ReadUsbSelectiveSuspendIndex(scheme));
    }

    private static int ReadUsbSelectiveSuspendIndex(Guid scheme)
    {
        return checked((int)WindowsPowerPlanSettings.ReadUsbSelectiveSuspendAcIndex(scheme));
    }

    private static void SetUsbSelectiveSuspendState(Guid scheme, int index)
    {
        if (index is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(index));
        WindowsPowerPlanSettings.WriteUsbSelectiveSuspendAcIndex(scheme, checked((uint)index));
        if (WindowsPowerPlanSettings.GetActiveScheme() == scheme)
            WindowsPowerPlanSettings.ActivateScheme(scheme);
    }

    private static string DescribePowerFailure(Exception exception)
    {
        string detail = Regex.Replace(exception.Message ?? string.Empty, @"[\r\n\t]+", " ").Trim();
        if (detail.Length > 180) detail = detail[..180] + "…";
        return string.IsNullOrWhiteSpace(detail) ? exception.GetType().Name : $"{exception.GetType().Name}: {detail}";
    }

    private static bool TryGetAllowedUsbSelectiveIntent(JsonElement intent, out Guid scheme, out int before, out int expected)
    {
        scheme = Guid.Empty; before = -1; expected = -1;
        string tweak = intent.TryGetProperty("tweak", out var tweakElement) ? tweakElement.GetString() ?? string.Empty : string.Empty;
        string schemeText = intent.TryGetProperty("schemeGuid", out var schemeElement) ? schemeElement.GetString() ?? string.Empty : string.Empty;
        if (!tweak.Equals("USB-01", StringComparison.OrdinalIgnoreCase) || !Guid.TryParse(schemeText, out scheme) || scheme == Guid.Empty ||
            !intent.TryGetProperty("beforeAcIndex", out var beforeElement) || !beforeElement.TryGetInt32(out before) ||
            !intent.TryGetProperty("expectedAcIndex", out var afterElement) || !afterElement.TryGetInt32(out expected)) return false;
        return before == 1 && expected == 0;
    }

    private static void RestoreUsbSelectiveSuspendOperation(JsonElement intent)
    {
        if (!TryGetAllowedUsbSelectiveIntent(intent, out Guid scheme, out int before, out int expected))
            throw new InvalidDataException("A intenção de suspensão USB não corresponde ao ajuste permitido.");
        int current = ReadUsbSelectiveSuspendIndex(scheme);
        if (current == expected)
        {
            SetUsbSelectiveSuspendState(scheme, before);
        }
        else if (current != before) throw new InvalidOperationException("A suspensão USB foi alterada depois da aplicação; a reversão foi bloqueada.");
        if (ReadUsbSelectiveSuspendIndex(scheme) != before) throw new InvalidOperationException("O índice USB anterior não foi restaurado e confirmado.");
    }

    private static BrokerResponse ApplyCeipTasks(string itemId, string sessionId, string profile, byte[] key, PreflightReport preflight)
    {
        ScheduledTaskState[] tasks;
        try { tasks = ReadCeipTasks(); }
        catch (Exception ex) { return new BrokerResponse(false, $"Não foi possível consultar as tarefas opcionais de diagnóstico ({ex.GetType().Name}); nada foi alterado.", sessionId, preflight); }
        ScheduledTaskState[] enabled = tasks.Where(x => x.Enabled).ToArray();
        if (enabled.Length == 0)
            return new BrokerResponse(true, tasks.Length == 0 ? "Esta instalação não tem tarefas CEIP elegíveis. Nada foi alterado." : "As tarefas CEIP elegíveis já estão desativadas.",
                sessionId, preflight, CatalogOutcome: tasks.Length == 0 ? BatchStepOutcome.Incompatible : BatchStepOutcome.AlreadyAtTarget);

        HmacJournalWriter writer;
        int seq;
        try { writer = OpenSessionJournal(sessionId, profile, key, out seq); }
        catch (Exception ex) { return new BrokerResponse(false, $"Diário existente não pôde ser validado: {ex.Message}", sessionId, preflight); }
        using (writer)
        {
            var changed = new List<(string Id, ScheduledTaskState State)>();
            int nextSeq = seq;
            try
            {
                foreach (ScheduledTaskState task in enabled)
                {
                    string opId = $"op-{++nextSeq:D3}";
                    writer.AppendRaw(new Dictionary<string, object?>
                    {
                        ["type"] = "intent", ["op"] = opId, ["kind"] = "scheduled-task", ["tweak"] = itemId,
                        ["taskPath"] = task.TaskPath, ["taskName"] = task.TaskName,
                        ["beforeEnabled"] = true, ["expectedEnabled"] = false
                    });
                    try
                    {
                        SetCeipTaskEnabled(task.TaskPath, task.TaskName, false);
                        if (ReadCeipTaskEnabled(task.TaskPath, task.TaskName)) throw new InvalidOperationException($"{task.TaskName} continuou habilitada.");
                        writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = opId });
                        changed.Add((opId, task));
                    }
                    catch
                    {
                        try
                        {
                            SetCeipTaskEnabled(task.TaskPath, task.TaskName, true);
                            if (!ReadCeipTaskEnabled(task.TaskPath, task.TaskName)) throw new InvalidOperationException("A tarefa não voltou ao estado habilitado.");
                            writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "reverted", ["op"] = opId });
                        }
                        catch { }
                        throw;
                    }
                }
            }
            catch (Exception ex)
            {
                var failures = new List<string>();
                foreach (var item in changed.AsEnumerable().Reverse())
                {
                    try
                    {
                        SetCeipTaskEnabled(item.State.TaskPath, item.State.TaskName, true);
                        if (!ReadCeipTaskEnabled(item.State.TaskPath, item.State.TaskName)) throw new InvalidOperationException("O estado anterior não foi confirmado.");
                        writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "reverted", ["op"] = item.Id });
                    }
                    catch (Exception rollbackEx) { failures.Add($"{item.State.TaskName}: {rollbackEx.Message}"); }
                }
                string recovery = failures.Count == 0 ? " As tarefas alteradas nesta etapa foram restauradas." : $" Falhas ao restaurar: {string.Join("; ", failures)}. Consulte o diário.";
                return new BrokerResponse(false, $"A alteração de tarefas foi interrompida ({ex.GetType().Name}).{recovery}", sessionId, preflight);
            }
            return new BrokerResponse(true, $"{changed.Count} tarefa(s) opcionais de diagnóstico foram desativadas e conferidas. Defender e Windows Update não foram alterados; cada estado anterior pode ser revertido.", sessionId, preflight);
        }
    }

    private static ScheduledTaskState[] ReadCeipTasks()
    {
        return WindowsCeipTaskScheduler.ReadStates()
            .Select(task => new ScheduledTaskState(task.TaskPath, task.TaskName, task.Enabled))
            .ToArray();
    }

    private static bool ReadCeipTaskEnabled(string taskPath, string taskName)
    {
        if (!WindowsCeipTaskScheduler.IsAllowedTask(taskPath, taskName)) throw new InvalidDataException("Tarefa fora da lista permitida.");
        return WindowsCeipTaskScheduler.ReadEnabled(taskPath, taskName);
    }

    private static void SetCeipTaskEnabled(string taskPath, string taskName, bool enabled)
    {
        if (!WindowsCeipTaskScheduler.IsAllowedTask(taskPath, taskName)) throw new InvalidDataException("Tarefa fora da lista permitida.");
        WindowsCeipTaskScheduler.SetEnabled(taskPath, taskName, enabled);
    }

    private static bool TryGetAllowedScheduledTaskIntent(JsonElement intent, out string taskPath, out string taskName, out bool before, out bool expected)
    {
        taskPath = string.Empty; taskName = string.Empty; before = false; expected = true;
        string tweak = intent.TryGetProperty("tweak", out var tweakElement) ? tweakElement.GetString() ?? string.Empty : string.Empty;
        string path = intent.TryGetProperty("taskPath", out var pathElement) ? pathElement.GetString() ?? string.Empty : string.Empty;
        string name = intent.TryGetProperty("taskName", out var nameElement) ? nameElement.GetString() ?? string.Empty : string.Empty;
        if (!tweak.Equals("PRI-04", StringComparison.OrdinalIgnoreCase) ||
            !WindowsCeipTaskScheduler.IsAllowedTask(path, name) || !intent.TryGetProperty("beforeEnabled", out var beforeElement) ||
            beforeElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False) || !intent.TryGetProperty("expectedEnabled", out var afterElement) ||
            afterElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
        before = beforeElement.GetBoolean(); expected = afterElement.GetBoolean(); taskPath = path; taskName = name;
        return before && !expected;
    }

    private static void RestoreScheduledTaskOperation(JsonElement intent)
    {
        if (!TryGetAllowedScheduledTaskIntent(intent, out string path, out string name, out bool before, out bool expected))
            throw new InvalidDataException("A intenção de tarefa de diagnóstico não corresponde à lista permitida.");
        bool current = ReadCeipTaskEnabled(path, name);
        OptionalPrivacyTaskRollbackDecision decision = WindowsCeipTaskScheduler.DecideRollback(current, before, expected);
        if (decision == OptionalPrivacyTaskRollbackDecision.RestoreOriginal) SetCeipTaskEnabled(path, name, before);
        else if (decision == OptionalPrivacyTaskRollbackDecision.Conflict)
            throw new InvalidOperationException("O estado da tarefa foi alterado depois da aplicação; a reversão foi bloqueada.");
        if (ReadCeipTaskEnabled(path, name) != before) throw new InvalidOperationException("A tarefa não retornou ao estado anterior.");
    }

    private static BrokerResponse ManageStartupServiceReal(
        string serviceName, string startMode, string sessionId, string profile, byte[] key, PreflightReport preflight)
    {
        ServiceStartupState? before;
        try { before = WindowsServiceStartupManager.ReadService(serviceName); }
        catch (Exception ex) { return new BrokerResponse(false, $"Não foi possível consultar o serviço ({ex.GetType().Name}); nada foi alterado.", sessionId, preflight); }
        if (before is null) return new BrokerResponse(false, "O serviço selecionado não existe mais. Atualize a lista; nenhuma alteração foi feita.", sessionId, preflight);

        ServiceStartupAssessment assessment = WindowsServiceStartupManager.AssessManagement(
            before.Name, before.StartValue, before.ServiceType, before.ImagePath, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        if (!assessment.CanManage)
            return new BrokerResponse(false, $"Alteração bloqueada: {assessment.Note} Nenhum serviço foi modificado.", sessionId, preflight);
        int expectedStartValue = StartupModeToValue(startMode);
        if (before.StartValue == expectedStartValue)
            return new BrokerResponse(true, $"{before.DisplayName} já está em {startMode}; nada foi alterado.", sessionId, preflight);

        HmacJournalWriter writer;
        int sequence;
        try { writer = OpenSessionJournal(sessionId, profile, key, out sequence); }
        catch (Exception ex) { return new BrokerResponse(false, $"Alteração bloqueada: não foi possível validar o diário HMAC ({ex.GetType().Name}).", sessionId, preflight); }

        using (writer)
        {
            string operationId = $"op-{sequence + 1:D3}";
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "intent",
                ["op"] = operationId,
                ["kind"] = "service-startup",
                ["tweak"] = "service-startup",
                ["serviceName"] = before.Name,
                ["serviceType"] = before.ServiceType,
                ["imagePath"] = before.ImagePath,
                ["beforeStartValue"] = before.StartValue,
                ["expectedStartValue"] = expectedStartValue
            });

            try
            {
                ServiceStartupState? latest = WindowsServiceStartupManager.ReadService(serviceName);
                if (latest is null || latest.StartValue != before.StartValue || latest.ServiceType != before.ServiceType ||
                    !string.Equals(latest.ImagePath, before.ImagePath, StringComparison.Ordinal))
                    throw new InvalidOperationException("A configuração ou identidade do serviço mudou durante a confirmação; atualize a lista.");
                WindowsServiceStartupManager.SetStartMode(serviceName, startMode);
                ServiceStartupState? after = WindowsServiceStartupManager.ReadService(serviceName);
                if (after is null || after.StartValue != expectedStartValue || after.ServiceType != before.ServiceType ||
                    !string.Equals(after.ImagePath, before.ImagePath, StringComparison.Ordinal))
                    throw new InvalidOperationException("O Windows não confirmou o modo solicitado ou a identidade do serviço mudou.");

                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = operationId });
                return new BrokerResponse(true,
                    $"A inicialização de {before.DisplayName} foi alterada de {before.StartMode} para {after.StartMode} e confirmada. O serviço atual não foi parado; a configuração vale em próximas inicializações.",
                    sessionId, preflight);
            }
            catch (Exception ex)
            {
                string recovery = string.Empty;
                try
                {
                    ServiceStartupState? current = WindowsServiceStartupManager.ReadService(serviceName);
                    if (current is not null && current.StartValue == expectedStartValue && current.ServiceType == before.ServiceType &&
                        string.Equals(current.ImagePath, before.ImagePath, StringComparison.Ordinal))
                    {
                        WindowsServiceStartupManager.SetStartMode(serviceName, before.StartMode);
                        ServiceStartupState? restored = WindowsServiceStartupManager.ReadService(serviceName);
                        if (restored is null || restored.StartValue != before.StartValue)
                            throw new InvalidOperationException("O Windows não confirmou a restauração automática.");
                        writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "reverted", ["op"] = operationId });
                        recovery = " A configuração anterior foi restaurada e conferida.";
                    }
                    else if (current is not null && current.StartValue != before.StartValue)
                    {
                        recovery = " O serviço mudou durante a falha; o My Tali preservou o estado atual. Confira o diário antes de agir.";
                    }
                }
                catch (Exception rollbackError)
                {
                    recovery = $" A restauração automática não foi confirmada ({rollbackError.GetType().Name}); consulte a operação pendente no diário e não repita antes de conferir o serviço.";
                }
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "operation-failed", ["op"] = operationId, ["reason"] = ex.GetType().Name });
                return new BrokerResponse(false, $"A alteração do serviço não foi confirmada ({ex.GetType().Name}).{recovery}", sessionId, preflight);
            }
        }
    }

    private static BrokerResponse ManageScheduledTaskReal(
        string taskPath, bool enabled, string sessionId, string profile, byte[] key, PreflightReport preflight)
    {
        ScheduledTaskStartupState? before;
        try { before = ScheduledTaskStartupManager.ReadTask(taskPath); }
        catch (Exception ex) { return new BrokerResponse(false, $"Não foi possível consultar a tarefa ({ex.GetType().Name}); nada foi alterado.", sessionId, preflight); }
        if (before is null) return new BrokerResponse(false, "A tarefa selecionada não existe mais. Atualize a lista; nenhuma alteração foi feita.", sessionId, preflight);
        ScheduledTaskStartupAssessment assessment = ScheduledTaskStartupManager.AssessManagement(
            before.Path, before.Author, before.ActionCount, before.ExecutablePath,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), before.IdentitySha256);
        if (!assessment.CanManage)
            return new BrokerResponse(false, $"Alteração bloqueada: {assessment.Note} Nenhuma tarefa foi modificada.", sessionId, preflight);
        if (before.Enabled == enabled)
            return new BrokerResponse(true, $"{before.Name} já está {(enabled ? "habilitada" : "desabilitada")}; nada foi alterado.", sessionId, preflight);

        HmacJournalWriter writer;
        int sequence;
        try { writer = OpenSessionJournal(sessionId, profile, key, out sequence); }
        catch (Exception ex) { return new BrokerResponse(false, $"Alteração bloqueada: não foi possível validar o diário HMAC ({ex.GetType().Name}).", sessionId, preflight); }

        using (writer)
        {
            string operationId = $"op-{sequence + 1:D3}";
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "intent", ["op"] = operationId,
                ["kind"] = "scheduled-task-startup", ["tweak"] = "scheduled-task-startup",
                ["taskPath"] = before.Path, ["taskAuthor"] = before.Author,
                ["taskExecutablePath"] = before.ExecutablePath, ["taskActionCount"] = before.ActionCount,
                ["taskIdentitySha256"] = before.IdentitySha256,
                ["beforeEnabled"] = before.Enabled, ["expectedEnabled"] = enabled
            });
            try
            {
                ScheduledTaskStartupState? latest = ScheduledTaskStartupManager.ReadTask(taskPath);
                if (latest is null || latest.Enabled != before.Enabled ||
                    !string.Equals(latest.IdentitySha256, before.IdentitySha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("A tarefa mudou durante a confirmação; atualize a lista antes de tentar novamente.");
                ScheduledTaskStartupManager.SetEnabled(taskPath, enabled, before.IdentitySha256);
                ScheduledTaskStartupState? after = ScheduledTaskStartupManager.ReadTask(taskPath);
                if (after is null || after.Enabled != enabled ||
                    !string.Equals(after.IdentitySha256, before.IdentitySha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("O Windows não confirmou o novo estado ou a identidade da tarefa mudou.");
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = operationId });
                return new BrokerResponse(true,
                    $"A tarefa {before.Name} foi {(enabled ? "habilitada" : "desabilitada")} e confirmada. A alteração vale para execuções agendadas futuras; uma execução atual não foi interrompida.",
                    sessionId, preflight);
            }
            catch (Exception ex)
            {
                string recovery = string.Empty;
                try
                {
                    ScheduledTaskStartupState? current = ScheduledTaskStartupManager.ReadTask(taskPath);
                    if (current is not null && current.Enabled == enabled &&
                        string.Equals(current.IdentitySha256, before.IdentitySha256, StringComparison.OrdinalIgnoreCase))
                    {
                        ScheduledTaskStartupManager.SetEnabled(taskPath, before.Enabled, before.IdentitySha256);
                        ScheduledTaskStartupState? restored = ScheduledTaskStartupManager.ReadTask(taskPath);
                        if (restored is null || restored.Enabled != before.Enabled ||
                            !string.Equals(restored.IdentitySha256, before.IdentitySha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("O Windows não confirmou a restauração automática.");
                        writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "reverted", ["op"] = operationId });
                        recovery = " O estado anterior foi restaurado e conferido.";
                    }
                    else if (current is not null && current.Enabled != before.Enabled)
                    {
                        recovery = " A tarefa mudou durante a falha; o My Tali preservou o estado atual. Confira antes de repetir.";
                    }
                }
                catch (Exception rollbackError)
                {
                    recovery = $" A restauração automática não foi confirmada ({rollbackError.GetType().Name}); confira a tarefa antes de repetir.";
                }
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "operation-failed", ["op"] = operationId, ["reason"] = ex.GetType().Name });
                return new BrokerResponse(false, $"A alteração da tarefa não foi confirmada ({ex.GetType().Name}).{recovery}", sessionId, preflight);
            }
        }
    }

    private static bool TryGetAllowedScheduledTaskStartupIntent(
        JsonElement intent, out string taskPath, out bool before, out bool expected)
    {
        taskPath = string.Empty; before = false; expected = false;
        string kind = intent.TryGetProperty("kind", out var kindElement) ? kindElement.GetString() ?? string.Empty : string.Empty;
        string tweak = intent.TryGetProperty("tweak", out var tweakElement) ? tweakElement.GetString() ?? string.Empty : string.Empty;
        string author = intent.TryGetProperty("taskAuthor", out var authorElement) ? authorElement.GetString() ?? string.Empty : string.Empty;
        string executable = intent.TryGetProperty("taskExecutablePath", out var executableElement) ? executableElement.GetString() ?? string.Empty : string.Empty;
        string identityHash = intent.TryGetProperty("taskIdentitySha256", out var hashElement) ? hashElement.GetString() ?? string.Empty : string.Empty;
        if (kind != "scheduled-task-startup" || tweak != "scheduled-task-startup" ||
            !intent.TryGetProperty("taskPath", out var pathElement) || pathElement.ValueKind != JsonValueKind.String ||
            !intent.TryGetProperty("taskActionCount", out var actionElement) || !actionElement.TryGetInt32(out int actionCount) || actionCount != 1 ||
            !intent.TryGetProperty("beforeEnabled", out var beforeElement) || beforeElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !intent.TryGetProperty("expectedEnabled", out var expectedElement) || expectedElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            identityHash.Length != 64 || !Regex.IsMatch(identityHash, "^[A-Fa-f0-9]{64}$")) return false;
        taskPath = pathElement.GetString() ?? string.Empty;
        before = beforeElement.GetBoolean(); expected = expectedElement.GetBoolean();
        ScheduledTaskStartupAssessment assessment = ScheduledTaskStartupManager.AssessManagement(
            taskPath, author, actionCount, executable,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), identityHash);
        return before != expected && assessment.CanManage;
    }

    private static void RestoreScheduledTaskStartupOperation(JsonElement intent)
    {
        if (!TryGetAllowedScheduledTaskStartupIntent(intent, out string taskPath, out bool before, out bool expected))
            throw new InvalidDataException("A intenção de tarefa agendada não passou pela allowlist de reversão.");
        string recordedAuthor = intent.GetProperty("taskAuthor").GetString() ?? string.Empty;
        string recordedExecutable = intent.GetProperty("taskExecutablePath").GetString() ?? string.Empty;
        string recordedHash = intent.GetProperty("taskIdentitySha256").GetString()!;
        int recordedActionCount = intent.GetProperty("taskActionCount").GetInt32();
        ScheduledTaskStartupState? current = ScheduledTaskStartupManager.ReadTask(taskPath);
        if (current is null || current.ActionCount != recordedActionCount ||
            !string.Equals(current.Author, recordedAuthor, StringComparison.Ordinal) ||
            !string.Equals(current.ExecutablePath, recordedExecutable, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(current.IdentitySha256, recordedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A tarefa ou suas ações foram alteradas após a aplicação; a reversão foi bloqueada.");
        ScheduledTaskRollbackDecision decision = ScheduledTaskStartupManager.DecideRollback(current.Enabled, before, expected);
        if (decision == ScheduledTaskRollbackDecision.RestorePrevious)
            ScheduledTaskStartupManager.SetEnabled(taskPath, before, recordedHash);
        else if (decision == ScheduledTaskRollbackDecision.Conflict)
            throw new InvalidOperationException("O estado da tarefa mudou depois da aplicação; a reversão foi bloqueada para preservar essa escolha.");
        ScheduledTaskStartupState? restored = ScheduledTaskStartupManager.ReadTask(taskPath);
        if (restored is null || restored.Enabled != before ||
            !string.Equals(restored.IdentitySha256, recordedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("O estado anterior da tarefa não foi restaurado e confirmado.");
    }

    private static int StartupModeToValue(string startMode) => startMode switch
    {
        "Automatic" => 2,
        "Manual" => 3,
        "Disabled" => 4,
        _ => throw new InvalidDataException("Modo de inicialização não permitido.")
    };

    private static string StartupValueToMode(int startValue) => startValue switch
    {
        2 => "Automatic",
        3 => "Manual",
        4 => "Disabled",
        _ => throw new InvalidDataException("O modo de inicialização registrado não é reversível com segurança.")
    };

    private static bool TryGetAllowedServiceStartupIntent(JsonElement intent, out string serviceName, out int before, out int expected)
    {
        serviceName = string.Empty;
        before = -1;
        expected = -1;
        string kind = intent.TryGetProperty("kind", out var kindElement) ? kindElement.GetString() ?? string.Empty : string.Empty;
        string tweak = intent.TryGetProperty("tweak", out var tweakElement) ? tweakElement.GetString() ?? string.Empty : string.Empty;
        string imagePath = intent.TryGetProperty("imagePath", out var imageElement) ? imageElement.GetString() ?? string.Empty : string.Empty;
        if (kind != "service-startup" || tweak != "service-startup" ||
            !intent.TryGetProperty("serviceName", out var nameElement) || nameElement.ValueKind != JsonValueKind.String ||
            !intent.TryGetProperty("serviceType", out var typeElement) || !typeElement.TryGetInt32(out int serviceType) ||
            !intent.TryGetProperty("beforeStartValue", out var beforeElement) || !beforeElement.TryGetInt32(out before) ||
            !intent.TryGetProperty("expectedStartValue", out var afterElement) || !afterElement.TryGetInt32(out expected)) return false;
        serviceName = nameElement.GetString() ?? string.Empty;
        return WindowsServiceStartupManager.IsValidServiceName(serviceName) &&
            !WindowsServiceStartupManager.IsAlwaysProtectedServiceName(serviceName) &&
            (serviceType is 0x10 or 0x20 or 0x110 or 0x120) && imagePath.Length is > 0 and <= 32768 &&
            before is 2 or 3 or 4 && expected is 2 or 3 or 4 && before != expected;
    }

    private static void RestoreServiceStartupOperation(JsonElement intent)
    {
        if (!TryGetAllowedServiceStartupIntent(intent, out string serviceName, out int before, out int expected))
            throw new InvalidDataException("A intenção de inicialização do serviço não passou pela allowlist.");
        string recordedImagePath = intent.GetProperty("imagePath").GetString()!;
        int recordedServiceType = intent.GetProperty("serviceType").GetInt32();
        ServiceStartupState? current = WindowsServiceStartupManager.ReadService(serviceName);
        if (current is null || current.ServiceType != recordedServiceType ||
            !string.Equals(current.ImagePath, recordedImagePath, StringComparison.Ordinal))
            throw new InvalidOperationException("A identidade ou o executável do serviço mudou depois da alteração; a reversão foi bloqueada.");
        ServiceStartupAssessment assessment = WindowsServiceStartupManager.AssessManagement(
            current.Name, current.StartValue, current.ServiceType, current.ImagePath, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        if (!assessment.CanManage) throw new InvalidOperationException($"A reversão foi bloqueada: {assessment.Note}");

        ServiceStartupRollbackDecision decision = WindowsServiceStartupManager.DecideRollback(current.StartValue, before, expected);
        if (decision == ServiceStartupRollbackDecision.RestorePrevious)
            WindowsServiceStartupManager.SetStartMode(serviceName, StartupValueToMode(before));
        else if (decision == ServiceStartupRollbackDecision.Conflict)
            throw new InvalidOperationException("O modo de inicialização foi alterado depois da aplicação; a reversão foi bloqueada para preservar a mudança atual.");

        ServiceStartupState? restored = WindowsServiceStartupManager.ReadService(serviceName);
        if (restored is null || restored.ServiceType != recordedServiceType || !string.Equals(restored.ImagePath, recordedImagePath, StringComparison.Ordinal) || restored.StartValue != before)
            throw new InvalidOperationException("O modo de inicialização anterior não foi restaurado e confirmado.");
    }

    private static readonly Guid HighPerformancePlanGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static bool IsHighPerformancePowerPlanItem(string id) =>
        id.Equals("EXP-03", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("EXM-A2-POWER-APPLY", StringComparison.OrdinalIgnoreCase);

    private static BrokerResponse ApplyPowerPlan(string itemId, string sessionId, string profile, byte[] key, PreflightReport preflight)
    {
        HmacJournalWriter writer;
        int seq;
        try { writer = OpenSessionJournal(sessionId, profile, key, out seq); }
        catch (Exception ex) { return new BrokerResponse(false, $"Diário existente não pôde ser validado: {ex.Message}", sessionId, preflight); }

        using (writer)
        {
            Guid before;
            try
            {
                before = ReadActivePowerPlan();
                if (!PowerPlanExists(HighPerformancePlanGuid))
                    return new BrokerResponse(false, "O plano padrão Alto desempenho não existe nesta instalação.", sessionId, preflight,
                        CatalogOutcome: BatchStepOutcome.Incompatible);
            }
            catch (Exception ex) { return new BrokerResponse(false, $"Não foi possível conferir os planos de energia ({ex.GetType().Name}); nada foi alterado.", sessionId, preflight); }
            if (before == HighPerformancePlanGuid)
                return new BrokerResponse(true, "O plano Alto desempenho já está ativo. Nenhuma mudança foi necessária.", sessionId, preflight,
                    CatalogOutcome: BatchStepOutcome.AlreadyAtTarget);

            string opId = $"op-{seq + 1:D3}";
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "intent", ["op"] = opId, ["kind"] = "power-plan", ["tweak"] = itemId,
                ["beforeGuid"] = before.ToString("D"), ["expectedGuid"] = HighPerformancePlanGuid.ToString("D")
            });

            try
            {
                SetActivePowerPlan(HighPerformancePlanGuid);
                if (ReadActivePowerPlan() != HighPerformancePlanGuid)
                    throw new InvalidOperationException("O Windows não confirmou o plano Alto desempenho ativo.");
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = opId });
                return new BrokerResponse(true,
                    "O plano padrão Alto desempenho foi ativado e confirmado. O plano anterior continua instalado e seu GUID foi registrado para reversão.",
                    sessionId, preflight);
            }
            catch (Exception ex)
            {
                try
                {
                    SetActivePowerPlan(before);
                    if (ReadActivePowerPlan() != before)
                        throw new InvalidOperationException("O plano de energia anterior não foi confirmado.");
                }
                catch (Exception rollbackEx)
                {
                    return new BrokerResponse(false, $"A alteração de energia falhou ({ex.GetType().Name}) e a restauração automática também não foi confirmada ({rollbackEx.GetType().Name}). O diário preservou os GUIDs para recuperação.", sessionId, preflight);
                }
                return new BrokerResponse(false, $"A alteração de energia não foi confirmada ({ex.GetType().Name}); o plano anterior foi restaurado.", sessionId, preflight);
            }
        }
    }

    private static Guid ReadActivePowerPlan()
    {
        string output = RunSystemCommandCapture("powercfg.exe", ["/getactivescheme"], 15_000);
        Match match = Regex.Match(output, @"(?i)\b[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\b");
        return match.Success && Guid.TryParse(match.Value, out Guid guid)
            ? guid
            : throw new InvalidDataException("powercfg não retornou um GUID de plano ativo válido.");
    }

    private static bool PowerPlanExists(Guid plan)
    {
        string output = RunSystemCommandCapture("powercfg.exe", ["/list"], 15_000);
        return Regex.IsMatch(output, $@"(?i)\b{Regex.Escape(plan.ToString("D"))}\b");
    }

    private static void SetActivePowerPlan(Guid plan) =>
        RunSystemCommandCapture("powercfg.exe", ["/setactive", plan.ToString("D")], 15_000);

    private static string RunSystemCommandCapture(string exe, IReadOnlyList<string> arguments, int timeoutMs)
    {
        string executablePath = Path.Combine(Environment.SystemDirectory, exe);
        var psi = new ProcessStartInfo(executablePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in arguments) psi.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = psi };
        if (!process.Start()) throw new InvalidOperationException($"Não foi possível iniciar {exe}.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeoutMs))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            process.WaitForExit();
            throw new TimeoutException($"{exe} excedeu o limite de {timeoutMs} ms.");
        }
        Task.WaitAll(stdout, stderr);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{exe} retornou código {process.ExitCode}. {(string.IsNullOrWhiteSpace(stderr.Result) ? stdout.Result : stderr.Result).Trim()}");
        return stdout.Result.Trim();
    }

    private static HmacJournalWriter OpenSessionJournal(string sessionId, string profile, byte[] key, out int seq)
    {
        string path = Path.Combine(SysRoot, "sessions", $"{sessionId}.jsonl");
        if (File.Exists(path))
        {
            var check = JournalVerifier.VerifyFile(path, key);
            if (!check.Valid)
                throw new InvalidDataException(check.ErrorMessage ?? "Diário inválido.");
            seq = check.TotalLines;
            int schema = check.Schema ?? 3;
            return new HmacJournalWriter(path, sessionId, schema == 3 ? key : null, schema, seq, check.LastHash ?? string.Empty);
        }

        seq = 0;
        var writer = new HmacJournalWriter(path, sessionId, key, 3);
        writer.AppendHeader(profile, Environment.MachineName, null, WindowsIdentity.GetCurrent().User?.Value,
            Environment.UserName, Environment.OSVersion.Version.Build.ToString());
        seq = 1;
        return writer;
    }

    public static void AuditGovernanceDecision(string sysRoot, string eventType, string detail)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            SysRootAclGuard.InitializeSysRoot(sysRoot);
            byte[] key = DpapiKeyStore.LoadOrCreateKey(sysRoot);
            string auditPath = Path.Combine(sysRoot, "sessions", "governance-audit.jsonl");
            bool isNew = !File.Exists(auditPath);
            int seq = 0;
            string prev = string.Empty;
            if (!isNew)
            {
                var check = JournalVerifier.VerifyFile(auditPath, key);
                if (check.Valid)
                {
                    seq = check.TotalLines;
                    prev = check.LastHash ?? string.Empty;
                }
            }
            using var writer = new HmacJournalWriter(auditPath, "governance-audit", key, 3, seq, prev);
            if (isNew)
            {
                writer.AppendHeader("Audit", Environment.MachineName, null, WindowsIdentity.GetCurrent().User?.Value,
                    Environment.UserName, Environment.OSVersion.Version.Build.ToString());
            }
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "governance",
                ["event"] = LogSanitizer.Sanitize(eventType, maximumLength: 128),
                ["detail"] = LogSanitizer.Sanitize(detail, maximumLength: 512),
                ["timestampUtc"] = DateTimeOffset.UtcNow.ToString("O")
            });
        }
        catch { }
    }

    private static async Task<BrokerResponse> ExecuteSafeQuarantineAsync(string sessionId, string profile, byte[] key, PreflightReport preflight)
    {
        var wal = new WalQuarantineManager(SysRoot);
        var targets = WindowsCollectors.ScanSafeCleanupTargets(wal);
        int totalMoved = 0;
        int totalSkipped = 0;

        HmacJournalWriter writer;
        try { writer = OpenSessionJournal(sessionId, profile, key, out _); }
        catch (Exception ex) { return new BrokerResponse(false, $"Diário existente não pôde ser validado: {ex.Message}"); }

        using (writer)
        {
            foreach (var t in targets)
            {
                var allFiles = Directory.EnumerateFiles(t.Path, "*", SearchOption.TopDirectoryOnly).Take(500).ToList();
                if (allFiles.Count == 0) continue;

                string opId = $"q-{Guid.NewGuid().ToString("N")[..6]}";
                bool journalIntentWritten = false;
                Task WriteIntentBeforeMoveAsync(string manifestPath, CancellationToken ct)
                {
                    writer.AppendRaw(new Dictionary<string, object?>
                    {
                        ["type"] = "intent",
                        ["op"] = opId,
                        ["kind"] = "quarantine",
                        ["desc"] = $"Quarentena WAL: {t.Category} (até {allFiles.Count} arquivos; conferir resultado)",
                        ["manifest"] = manifestPath
                    });
                    journalIntentWritten = true;
                    ct.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }

                try
                {
                    var (moved, skipped, _) = await wal.QuarantineFilesAsync(
                        sessionId, t.Category, t.Path, allFiles,
                        beforeFirstMove: WriteIntentBeforeMoveAsync);
                    totalMoved += moved;
                    totalSkipped += skipped;
                    if (journalIntentWritten)
                    {
                        writer.AppendRaw(new Dictionary<string, object?>
                        {
                            ["type"] = "done",
                            ["op"] = opId,
                            ["moved"] = moved,
                            ["skipped"] = skipped
                        });
                    }
                }
                catch (Exception ex)
                {
                    string journalWarning = string.Empty;
                    if (journalIntentWritten)
                    {
                        try
                        {
                            writer.AppendRaw(new Dictionary<string, object?>
                            {
                                ["type"] = "quarantine-incomplete",
                                ["op"] = opId,
                                ["reason"] = ex.GetType().Name
                            });
                        }
                        catch
                        {
                            journalWarning = " O diário de recuperação também não pôde registrar a interrupção.";
                        }
                    }

                    string recoveryGuidance = journalIntentWritten
                        ? " Consulte o histórico e tente a reversão antes de repetir a limpeza."
                        : " Nenhum arquivo foi movido por esta etapa.";
                    return new BrokerResponse(false,
                        $"A quarentena de {t.Category} foi interrompida ({ex.GetType().Name}).{recoveryGuidance}{journalWarning}",
                        sessionId, preflight);
                }
            }
        }

        if (totalMoved == 0 && totalSkipped > 0)
            return new BrokerResponse(false,
                $"Nenhum arquivo foi movido. {totalSkipped} item(ns) ficaram indisponíveis ou mudaram durante a conferência; nada foi removido.",
                sessionId, preflight);

        string completion = totalSkipped > 0
            ? $"Quarentena concluída parcialmente: {totalMoved} arquivo(s) movido(s) com SHA-256 conferido; {totalSkipped} ignorado(s) por indisponibilidade ou mudança durante a conferência."
            : $"Quarentena concluída: {totalMoved} arquivo(s) movido(s) com SHA-256 conferido.";
        if (totalMoved == 0)
            completion = "Nenhum arquivo elegível foi encontrado; nada foi alterado.";

        return new BrokerResponse(true, completion, sessionId, preflight);
    }

    private static async Task<BrokerResponse> ExecutePurgeQuarantineAsync(
        QuarantineFileSummary item, string profile, byte[] key, PreflightReport preflight)
    {
        string sessionId = item.SessionId;
        if (!item.IntegrityVerified)
            return new BrokerResponse(false, "Exclusão bloqueada: o arquivo mudou ou deixou de corresponder ao item confirmado.", sessionId, preflight);

        var wal = new WalQuarantineManager(SysRoot);

        HmacJournalWriter writer;
        int seq;
        try { writer = OpenSessionJournal(sessionId, profile, key, out seq); }
        catch (Exception ex) { return new BrokerResponse(false, $"Exclusão bloqueada: diário de recuperação inválido ({ex.Message}).", sessionId, preflight); }

        using (writer)
        {
            string opId = $"purge-{seq + 1:D3}";
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "intent",
                ["op"] = opId,
                ["kind"] = "quarantine-purge",
                ["desc"] = $"Exclusão definitiva de {item.FileName}",
                ["originalPath"] = item.OriginalPath,
                ["size"] = item.Size,
                ["sha256"] = item.Sha256,
                ["itemId"] = item.ItemId
            });

            var result = await wal.PurgeQuarantinedFileAsync(item);
            if (!result.Success)
            {
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "purge-failed", ["op"] = opId, ["reason"] = result.Message });
                return new BrokerResponse(false, result.Message, sessionId, preflight);
            }

            writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = opId });
            return new BrokerResponse(true, $"{result.Message} Evento registrado no diário HMAC da sessão.", sessionId, preflight);
        }
    }

    private static async Task<BrokerResponse> RevertSessionReal(string sessionId, byte[] key, PreflightReport preflight)
    {
        string journalPath = Path.Combine(SysRoot, "sessions", $"{sessionId}.jsonl");
        var verified = JournalVerifier.VerifyFile(journalPath, key);
        if (!verified.Valid)
            return new BrokerResponse(false, $"Reversão recusada: diário inválido ({verified.ErrorMessage}).");

        int revertedCount = 0;
        var alreadyReverted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Preserva o schema original (2 ou 3) do diário ao anexar marcadores de reversão!
        using var writer = new HmacJournalWriter(
            journalPath,
            sessionId,
            verified.Schema == 3 ? key : null,
            verified.Schema ?? 3,
            verified.TotalLines,
            verified.LastHash ?? "");

        var wal = new WalQuarantineManager(SysRoot);
        var journalRecords = File.ReadAllLines(journalPath, Encoding.UTF8)
            .Select(l => l.Contains('\t') ? l[..l.LastIndexOf('\t')] : l)
            .Select(line => (Line: line, Json: JsonDocument.Parse(line)))
            .ToList();
        foreach (var record in journalRecords)
        {
            var root = record.Json.RootElement;
            if (root.TryGetProperty("type", out var type) && type.GetString() == "reverted" &&
                root.TryGetProperty("op", out var op) && op.GetString() is string id)
                alreadyReverted.Add(id);
        }
        var intents = journalRecords
            .Where(record => record.Json.RootElement.TryGetProperty("type", out var type) && type.GetString() == "intent")
            .Select(record => record.Line)
            .Reverse()
            .ToList();
        var failures = new List<string>();

        foreach (string line in intents)
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            string op = r.TryGetProperty("op", out var opEl) ? opEl.GetString() ?? "" : "";
            string kind = r.TryGetProperty("kind", out var kEl) ? kEl.GetString() ?? "" : "";
            if (string.IsNullOrEmpty(op) || alreadyReverted.Contains(op)) continue;

            try
            {
                if (kind == "reg")
                {
                    if (!TryGetAllowedRegistryIntent(r, out RegistryOperationState? registryOperation, out string validationError))
                        throw new InvalidDataException(validationError);
                    RestoreRegistryOperation(registryOperation!);
                }
                else if (kind == "fsutil-trim")
                {
                    RestoreNtfsTrimOperation(r);
                }
                else if (kind == "net-rsc")
                {
                    RestoreNetworkRscOperation(r);
                }
                else if (kind == "power-plan")
                {
                    RestorePowerPlanOperation(r);
                }
                else if (kind == "net-rss") RestoreNetworkRssOperation(r);
                else if (kind == "net-advanced-property") RestoreNetworkAdvancedPropertyOperation(r);
                else if (kind == "tcp-autotuning") RestoreTcpAutoTuningOperation(r);
                else if (kind == "scheduled-task") RestoreScheduledTaskOperation(r);
                else if (kind == "scheduled-task-startup") RestoreScheduledTaskStartupOperation(r);
                else if (kind == "service-startup") RestoreServiceStartupOperation(r);
                else if (kind == "usb-selective") RestoreUsbSelectiveSuspendOperation(r);
                else if (kind == "accessibility-hotkeys") RestoreAccessibilityHotkeysOperation(r);
                else if (kind == "quarantine" && r.TryGetProperty("manifest", out var mfEl) && mfEl.GetString() is string mfPath)
                {
                    var restore = await wal.RestoreFromManifestAsync(mfPath);
                    if (restore.IntegrityFailures > 0 || !await wal.VerifyRestoredFromManifestAsync(mfPath))
                        throw new InvalidOperationException($"A quarentena não foi restaurada integralmente (arquivos restaurados={restore.Restored}, falhas de integridade={restore.IntegrityFailures}).");
                }
                else
                {
                    throw new InvalidOperationException($"Tipo de operação '{kind}' não tem rotina de reversão verificada.");
                }

                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "reverted", ["op"] = op });
                alreadyReverted.Add(op);
                revertedCount++;
            }
            catch (Exception ex)
            {
                failures.Add($"{op}: {ex.Message}");
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "revert-failed", ["op"] = op, ["reason"] = ex.Message });
            }
        }

        foreach (var record in journalRecords) record.Json.Dispose();

        if (failures.Count > 0)
            return new BrokerResponse(false, $"Reversão parcial: {revertedCount} operação(ões) restauradas e conferidas; {failures.Count} não puderam ser confirmadas. Consulte o diário para ver os detalhes.", sessionId, preflight);

        writer.AppendRaw(new Dictionary<string, object?>
        {
            ["type"] = "revert-run",
            ["schemaPreserved"] = verified.Schema
        });

        return new BrokerResponse(true, $"Sessão {sessionId}: {revertedCount} operação(ões) restauradas e conferidas. Reversões anteriores foram mantidas sem repetir alteração.", sessionId, preflight);
    }

    private static bool TryGetAllowedAccessibilityIntent(JsonElement intent, out AccessibilityHotkeyState before, out AccessibilityHotkeyState expectedAfter)
    {
        before = new AccessibilityHotkeyState(0, 0, 0); expectedAfter = before;
        string tweak = intent.TryGetProperty("tweak", out var tweakElement) ? tweakElement.GetString() ?? string.Empty : string.Empty;
        if (!tweak.Equals("GAM-04", StringComparison.OrdinalIgnoreCase) ||
            !intent.TryGetProperty("before", out var beforeObject) || beforeObject.ValueKind != JsonValueKind.Object ||
            !intent.TryGetProperty("expectedAfter", out var afterObject) || afterObject.ValueKind != JsonValueKind.Object ||
            !TryGetUInt32(beforeObject, "stickyFlags", out uint stickyBefore) || !TryGetUInt32(beforeObject, "filterFlags", out uint filterBefore) ||
            !TryGetUInt32(beforeObject, "toggleFlags", out uint toggleBefore) || !TryGetUInt32(afterObject, "stickyFlags", out uint stickyAfter) ||
            !TryGetUInt32(afterObject, "filterFlags", out uint filterAfter) || !TryGetUInt32(afterObject, "toggleFlags", out uint toggleAfter)) return false;
        before = new AccessibilityHotkeyState(stickyBefore, filterBefore, toggleBefore);
        expectedAfter = new AccessibilityHotkeyState(stickyAfter, filterAfter, toggleAfter);
        var expectedByPolicy = new AccessibilityHotkeyState(stickyBefore & ~AccessibilityHotkeyActive,
            filterBefore & ~AccessibilityHotkeyActive, toggleBefore & ~AccessibilityHotkeyActive);
        return expectedAfter == expectedByPolicy && expectedAfter != before;
    }

    private static bool TryGetUInt32(JsonElement element, string property, out uint value)
    {
        value = 0;
        return element.TryGetProperty(property, out var valueElement) &&
            (valueElement.ValueKind == JsonValueKind.Number ? valueElement.TryGetUInt32(out value) : uint.TryParse(valueElement.ToString(), out value));
    }

    private static void RestoreAccessibilityHotkeysOperation(JsonElement intent)
    {
        if (!TryGetAllowedAccessibilityIntent(intent, out var before, out var expected))
            throw new InvalidDataException("A intenção de atalhos de acessibilidade não corresponde à alteração permitida.");
        AccessibilityHotkeyState current = ReadAccessibilityHotkeys();
        if (current == expected) SetAccessibilityHotkeys(before);
        else if (current != before) throw new InvalidOperationException("As preferências de acessibilidade mudaram após o ajuste; a reversão foi bloqueada.");
        if (ReadAccessibilityHotkeys() != before) throw new InvalidOperationException("Os atalhos de acessibilidade anteriores não foram restaurados e confirmados.");
    }

    private sealed record RegistryOperationState(
        string Path,
        string Name,
        RegistryBeforeState Before,
        RegistryBeforeState ExpectedAfter);

    private static bool TryGetAllowedNtfsTrimIntent(JsonElement intent, out int before, out int expectedAfter)
    {
        before = -1;
        expectedAfter = -1;
        string tweak = intent.TryGetProperty("tweak", out var tweakElement) ? tweakElement.GetString() ?? string.Empty : string.Empty;
        if (!tweak.Equals("ESS-03", StringComparison.OrdinalIgnoreCase) ||
            !intent.TryGetProperty("before", out var beforeObject) || !beforeObject.TryGetProperty("disableDeleteNotify", out var beforeElement) ||
            !intent.TryGetProperty("expectedAfter", out var afterObject) || !afterObject.TryGetProperty("disableDeleteNotify", out var afterElement) ||
            !beforeElement.TryGetInt32(out before) || !afterElement.TryGetInt32(out expectedAfter)) return false;
        return before == 1 && expectedAfter == 0;
    }

    private static void RestoreNtfsTrimOperation(JsonElement intent)
    {
        if (!TryGetAllowedNtfsTrimIntent(intent, out int before, out int expected))
            throw new InvalidDataException("A intenção de TRIM não corresponde a uma operação autorizada.");
        int current = QueryNtfsDisableDeleteNotify();
        if (current == expected)
        {
            SetNtfsDisableDeleteNotify(before);
        }
        else if (current != before)
        {
            throw new InvalidOperationException("O estado atual de TRIM foi alterado após a aplicação; a reversão foi bloqueada para preservar a mudança posterior.");
        }
        if (QueryNtfsDisableDeleteNotify() != before)
            throw new InvalidOperationException("O estado anterior de TRIM não foi restaurado e confirmado.");
    }

    private static bool TryGetAllowedNetworkRscIntent(JsonElement intent, out string interfaceDescription, out NetworkRscState before, out NetworkRscState expectedAfter)
    {
        interfaceDescription = string.Empty;
        before = new NetworkRscState(false, false);
        expectedAfter = new NetworkRscState(true, true);
        string tweak = intent.TryGetProperty("tweak", out var tweakElement) ? tweakElement.GetString() ?? string.Empty : string.Empty;
        if (!tweak.Equals("NET-07", StringComparison.OrdinalIgnoreCase) ||
            !intent.TryGetProperty("interfaceDescription", out var descriptionElement) ||
            descriptionElement.ValueKind != JsonValueKind.String) return false;
        string? description = descriptionElement.GetString();
        if (string.IsNullOrWhiteSpace(description) || description.Length > 512 ||
            !intent.TryGetProperty("before", out var beforeObject) ||
            !beforeObject.TryGetProperty("ipv4Enabled", out var beforeIpv4) || beforeIpv4.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !beforeObject.TryGetProperty("ipv6Enabled", out var beforeIpv6) || beforeIpv6.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !intent.TryGetProperty("expectedAfter", out var afterObject) ||
            !afterObject.TryGetProperty("ipv4Enabled", out var afterIpv4) || afterIpv4.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !afterObject.TryGetProperty("ipv6Enabled", out var afterIpv6) || afterIpv6.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;

        bool before4 = beforeIpv4.GetBoolean();
        bool before6 = beforeIpv6.GetBoolean();
        bool after4 = afterIpv4.GetBoolean();
        bool after6 = afterIpv6.GetBoolean();

        interfaceDescription = description;
        before = new NetworkRscState(before4, before6);
        expectedAfter = new NetworkRscState(after4, after6);
        return (before4 || before6) && !after4 && !after6;
    }

    private static void RestoreNetworkRscOperation(JsonElement intent)
    {
        if (!TryGetAllowedNetworkRscIntent(intent, out string description, out NetworkRscState before, out NetworkRscState expected))
            throw new InvalidDataException("A intenção de RSC não corresponde a um teste autorizado.");
        NetworkRscState current = ReadNetworkRscState(description);
        if (current == expected)
        {
            SetNetworkRscState(description, before);
        }
        else if (current != before)
        {
            throw new InvalidOperationException("RSC foi alterado depois do teste; a reversão foi bloqueada para preservar a configuração mais recente.");
        }
        if (ReadNetworkRscState(description) != before)
            throw new InvalidOperationException("Os estados IPv4/IPv6 anteriores de RSC não foram restaurados e confirmados.");
    }

    private static bool TryGetAllowedPowerPlanIntent(JsonElement intent, out Guid before, out Guid expectedAfter)
    {
        before = Guid.Empty;
        expectedAfter = Guid.Empty;
        string tweak = intent.TryGetProperty("tweak", out var tweakElement) ? tweakElement.GetString() ?? string.Empty : string.Empty;
        string beforeText = intent.TryGetProperty("beforeGuid", out var beforeElement) ? beforeElement.GetString() ?? string.Empty : string.Empty;
        string afterText = intent.TryGetProperty("expectedGuid", out var afterElement) ? afterElement.GetString() ?? string.Empty : string.Empty;
        if (!IsHighPerformancePowerPlanItem(tweak) ||
            !Guid.TryParse(beforeText, out before) || !Guid.TryParse(afterText, out expectedAfter)) return false;
        return before != Guid.Empty && before != HighPerformancePlanGuid && expectedAfter == HighPerformancePlanGuid;
    }

    private static void RestorePowerPlanOperation(JsonElement intent)
    {
        if (!TryGetAllowedPowerPlanIntent(intent, out Guid before, out Guid expected))
            throw new InvalidDataException("A intenção de energia não corresponde a uma troca de plano autorizada.");
        Guid current = ReadActivePowerPlan();
        if (current == expected)
        {
            SetActivePowerPlan(before);
        }
        else if (current != before)
        {
            throw new InvalidOperationException("O plano ativo foi alterado depois do teste; a reversão foi bloqueada para preservar essa escolha.");
        }
        if (ReadActivePowerPlan() != before)
            throw new InvalidOperationException("O plano de energia anterior não foi restaurado e confirmado.");
    }

    private static bool RequiresSystemRestorePoint(
        BrokerCommandType command, string sessionId, string? targetId, string? operationId, byte[] key)
    {
        if (command == BrokerCommandType.ApplyCatalogItem)
            return SystemRestorePointPolicy.CatalogItemRequiresRestorePoint(targetId);
        if (command is BrokerCommandType.ManageStartupService or BrokerCommandType.ManageScheduledTask) return true;
        if (command is BrokerCommandType.ApplyLegacyRepair or BrokerCommandType.RepairSystemHealth) return true;

        if (command is not (BrokerCommandType.RevertSession or BrokerCommandType.RevertOperation))
            return false;

        string journalPath = Path.Combine(SysRoot, "sessions", $"{sessionId}.jsonl");
        var verification = JournalVerifier.VerifyFile(journalPath, key);
        // The rollback path will reject an invalid journal. Requiring a point here
        // keeps the gate conservative without trusting unverified operation data.
        if (!verification.Valid) return true;

        if (command == BrokerCommandType.RevertOperation && verification.Schema != 3)
            return false; // Per-item rollback is only supported for authenticated schema 3 journals.

        var revertedOperations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in File.ReadLines(journalPath, Encoding.UTF8))
        {
            string json = line.Contains('\t') ? line[..line.LastIndexOf('\t')] : line;
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.TryGetProperty("type", out var type) && type.GetString() == "reverted" &&
                root.TryGetProperty("op", out var op) && op.GetString() is string id)
                revertedOperations.Add(id);
        }

        foreach (string line in File.ReadLines(journalPath, Encoding.UTF8))
        {
            string json = line.Contains('\t') ? line[..line.LastIndexOf('\t')] : line;
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!root.TryGetProperty("type", out var type) || type.GetString() != "intent" ||
                !root.TryGetProperty("kind", out var kind)) continue;
            if (!root.TryGetProperty("op", out var operationElement) || operationElement.GetString() is not string operation ||
                revertedOperations.Contains(operation) ||
                (command == BrokerCommandType.RevertOperation && !operation.Equals(operationId, StringComparison.OrdinalIgnoreCase))) continue;

            // Quarantine uses its own WAL; System Restore is not a file backup.
            // Require a verified point before replaying any supported Windows setting.
            if (SystemRestorePointPolicy.JournalKindRequiresRestorePoint(kind.GetString())) return true;
        }

        return false;
    }

    private static string RestorePointConfirmationText(BrokerCommandType command) =>
        command is BrokerCommandType.ApplyCatalogItem or BrokerCommandType.ApplyLegacyRepair or BrokerCommandType.ManageStartupService or BrokerCommandType.ManageScheduledTask or
            BrokerCommandType.RepairSystemHealth or BrokerCommandType.RevertSession or BrokerCommandType.RevertOperation
            ? "O Broker tentará criar e verificar um ponto de restauração antes de mudar o Windows. Se o Windows recusar, um aviso único por sessão administrativa permite autorizar ou cancelar as ações elegíveis sem o ponto. Confirmações individuais e verificações permanecem ativas. O diário HMAC não substitui backup nem garante recuperação se o Windows não iniciar."
            : string.Empty;

    private static bool CanContinueWithJournalOnlyReversion(
        BrokerCommandType command, string sessionId, string? operationId, byte[] key)
    {
        if (command is not (BrokerCommandType.RevertSession or BrokerCommandType.RevertOperation)) return false;
        if (command == BrokerCommandType.RevertOperation && string.IsNullOrWhiteSpace(operationId)) return false;

        string journalPath = Path.Combine(SysRoot, "sessions", $"{sessionId}.jsonl");
        var verification = JournalVerifier.VerifyFile(journalPath, key);
        if (!verification.Valid || verification.Schema != 3) return false;

        try
        {
            var reverted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var intents = new List<(string Id, string Json)>();
            foreach (string line in File.ReadLines(journalPath, Encoding.UTF8))
            {
                string json = line.Contains('\t') ? line[..line.LastIndexOf('\t')] : line;
                using var document = JsonDocument.Parse(json);
                JsonElement root = document.RootElement;
                string type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() ?? string.Empty : string.Empty;
                string id = root.TryGetProperty("op", out var idElement) ? idElement.GetString() ?? string.Empty : string.Empty;
                if (string.IsNullOrWhiteSpace(id)) continue;
                if (type == "reverted") reverted.Add(id);
                else if (type == "intent") intents.Add((id, json));
            }

            var pending = intents
                .Where(item => !reverted.Contains(item.Id) &&
                    (command == BrokerCommandType.RevertSession || item.Id.Equals(operationId, StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            if (pending.Length == 0) return false;

            foreach (var item in pending)
            {
                using var document = JsonDocument.Parse(item.Json);
                if (!IsVerifiedReversibleIntent(document.RootElement)) return false;
            }
            return true;
        }
        catch { return false; }
    }

    private static bool IsVerifiedReversibleIntent(JsonElement intent)
    {
        string kind = intent.TryGetProperty("kind", out var kindElement) ? kindElement.GetString() ?? string.Empty : string.Empty;
        return kind switch
        {
            "reg" => TryGetAllowedRegistryIntent(intent, out _, out _),
            "fsutil-trim" => TryGetAllowedNtfsTrimIntent(intent, out _, out _),
            "net-rsc" => TryGetAllowedNetworkRscIntent(intent, out _, out _, out _),
            "power-plan" => TryGetAllowedPowerPlanIntent(intent, out _, out _),
            "net-rss" => TryGetAllowedNetworkRssIntent(intent, out _, out _, out _),
            "net-advanced-property" => TryGetAllowedNetworkAdvancedIntent(intent, out _, out _, out _, out _),
            "tcp-autotuning" => TryGetAllowedTcpAutoTuningIntent(intent, out _, out _),
            "scheduled-task" => TryGetAllowedScheduledTaskIntent(intent, out _, out _, out _, out _),
            "scheduled-task-startup" => TryGetAllowedScheduledTaskStartupIntent(intent, out _, out _, out _),
            "service-startup" => TryGetAllowedServiceStartupIntent(intent, out _, out _, out _),
            "usb-selective" => TryGetAllowedUsbSelectiveIntent(intent, out _, out _, out _),
            "accessibility-hotkeys" => TryGetAllowedAccessibilityIntent(intent, out _, out _),
            "quarantine" => IsAllowedQuarantineManifestIntent(intent),
            _ => false
        };
    }

    private static bool IsAllowedQuarantineManifestIntent(JsonElement intent)
    {
        if (!intent.TryGetProperty("manifest", out var manifestElement) || manifestElement.ValueKind != JsonValueKind.String)
            return false;
        string manifest = manifestElement.GetString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(manifest)) return false;
        string fullPath = Path.GetFullPath(manifest);
        string root = Path.GetFullPath(Path.Combine(SysRoot, "quarantine")) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(fullPath).Equals("manifest.jsonl", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ConfirmContinueWithoutRestorePoint(string actionDescription, string? catalogId, string restorePointError)
    {
        return RestorePointFallbackConsent.TryConfirm(() => ShowRestorePointFallbackPrompt(actionDescription, catalogId, restorePointError));
    }

    private static bool ShowRestorePointFallbackPrompt(string actionDescription, string? catalogId, string restorePointError)
    {
        string extraRisk = string.Equals(catalogId, "EXP-01", StringComparison.OrdinalIgnoreCase)
            ? "\n\nATENÇÃO: esta etapa desliga a Integridade da Memória e reduz a proteção do kernel. Pode exigir reinicialização. O My Tali continuará bloqueando quando UEFI Locked estiver confirmado, houver ameaça ativa ou o dispositivo for gerenciado."
            : string.Empty;
        string message = "O Windows não confirmou um ponto de restauração.\n\n" +
            $"Motivo informado: {restorePointError}\n\n" +
            $"Ação atual: {actionDescription}. Sim autoriza uma vez as ações válidas desta sessão administrativa a continuarem sem um ponto confirmado enquanto o Broker permanecer aberto. Cada ação ainda exige suas confirmações e verificações próprias, e a decisão fica no diário HMAC. O diário não cria reversão automática para reparos que não tenham suporte de reversão. Sem o ponto do Windows, a recuperação é menos abrangente e não há garantia se o Windows não iniciar.{extraRisk}\n\n" +
            "Sim: continuar nesta sessão sem novo aviso. Não: cancelar e manter essa decisão até fechar o My Tali.";
        uint flags = MessageBoxYesNo | MessageBoxIconWarning | MessageBoxDefaultButtonNo | MessageBoxSetForeground | MessageBoxTopMost;
        return ShowBrokerConfirmation(IntPtr.Zero, message, "My Tali — ponto de restauração indisponível", flags) == MessageBoxYes;
    }

    private static bool RecordJournalOnlyRestoreApproval(string sessionId, string profile, byte[] key, string actionDescription, string reason)
    {
        try
        {
            using var writer = OpenSessionJournal(sessionId, profile, key, out _);
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "restore-point-unavailable-approved",
                ["action"] = actionDescription.Length > 200 ? actionDescription[..200] : actionDescription,
                ["recovery"] = "journal-only",
                ["reason"] = reason.Length > 800 ? reason[..800] : reason,
                ["approvedAtUtc"] = DateTimeOffset.UtcNow
            });
            return true;
        }
        catch { return false; }
    }

    private static RestorePointCreationResult EnsureRestorePointForSession(
        string sessionId, string profile, byte[] key, bool allowLegacyJournal = false)
    {
        bool canReuseExistingPoint = true;
        string journalPath = Path.Combine(SysRoot, "sessions", $"{sessionId}.jsonl");
        if (File.Exists(journalPath))
        {
            var verification = JournalVerifier.VerifyFile(journalPath, key);
            if (!verification.Valid)
                return new RestorePointCreationResult(false, null,
                    "A criação do ponto foi bloqueada porque o diário da sessão não passou na verificação HMAC.");
            if (verification.Schema != 3 && !allowLegacyJournal)
                return new RestorePointCreationResult(false, null,
                    "Esta sessão usa um diário antigo sem HMAC. Conclua a recuperação dessa sessão antes de iniciar novas alterações protegidas.");

            // A legacy journal can still be rolled back through the allowlisted path,
            // but its restore-point marker is unauthenticated and must not be trusted.
            canReuseExistingPoint = verification.Schema == 3;
            foreach (string line in canReuseExistingPoint ? File.ReadAllLines(journalPath, Encoding.UTF8).Reverse() : Array.Empty<string>())
            {
                string json = line.Contains('\t') ? line[..line.LastIndexOf('\t')] : line;
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (!root.TryGetProperty("type", out var type) || type.GetString() != "restore-point" ||
                    !root.TryGetProperty("sequenceNumber", out var seqElement) ||
                    !root.TryGetProperty("description", out var descriptionElement)) continue;

                uint sequence = seqElement.GetUInt32();
                string description = descriptionElement.GetString() ?? string.Empty;
                if (SystemRestorePointService.Exists(sequence, description))
                    return new RestorePointCreationResult(true, sequence,
                        $"Ponto de restauração da sessão confirmado (nº {sequence}).");
            }
        }

        string suffix = sessionId[..Math.Min(8, sessionId.Length)];
        string pointDescription = $"My Tali {DateTime.UtcNow:yyyyMMdd-HHmmss} {suffix}";
        RestorePointCreationResult result = SystemRestorePointService.CreateAndVerify(pointDescription);
        if (!result.Success || result.SequenceNumber is null) return result;

        try
        {
            using var writer = OpenSessionJournal(sessionId, profile, key, out _);
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "restore-point",
                ["sequenceNumber"] = result.SequenceNumber.Value,
                ["description"] = pointDescription
            });
            return result with { Message = $"{result.Message} O registro foi vinculado ao diário HMAC da sessão." };
        }
        catch (Exception ex)
        {
            return new RestorePointCreationResult(false, null,
                $"O ponto de restauração foi criado, mas não pôde ser registrado no diário ({ex.GetType().Name}); nenhuma alteração do My Tali foi iniciada.");
        }
    }

    private static BrokerResponse ListSessionOperationsReal(string sessionId, byte[] key)
    {
        string journalPath = Path.Combine(SysRoot, "sessions", $"{sessionId}.jsonl");
        string journalContent;
        try
        {
            journalContent = File.ReadAllText(journalPath, Encoding.UTF8);
        }
        catch (FileNotFoundException)
        {
            return new BrokerResponse(true,
                LegacyJournalMigration.ContainsReadOnlyCopy(Path.Combine(SysRoot, "legacy-journals"), sessionId)
                    ? "Foi encontrada uma cópia preservada de um diário legado. Ela não foi autenticada pela chave HMAC atual, está somente para consulta e não autoriza reversão. O original em LocalAppData foi mantido."
                    : "O diário desta sessão não existe mais. Nenhuma operação reversível foi encontrada.",
                sessionId, SessionOperations: Array.Empty<SessionOperationSummary>());
        }
        catch (DirectoryNotFoundException)
        {
            return new BrokerResponse(true,
                LegacyJournalMigration.ContainsReadOnlyCopy(Path.Combine(SysRoot, "legacy-journals"), sessionId)
                    ? "Foi encontrada uma cópia preservada de um diário legado. Ela não foi autenticada pela chave HMAC atual, está somente para consulta e não autoriza reversão. O original em LocalAppData foi mantido."
                    : "O diário desta sessão não existe mais. Nenhuma operação reversível foi encontrada.",
                sessionId, SessionOperations: Array.Empty<SessionOperationSummary>());
        }

        var verified = JournalVerifier.VerifyContent(journalContent, key);
        if (!verified.Valid)
            return new BrokerResponse(false, $"A lista foi bloqueada porque o diário HMAC é inválido ({verified.ErrorMessage}).", sessionId);
        if (!string.Equals(verified.SessionId, sessionId, StringComparison.OrdinalIgnoreCase))
            return new BrokerResponse(false, "A lista foi bloqueada porque o identificador no diário não corresponde à sessão solicitada.", sessionId);
        if (verified.Schema != 3)
            return new BrokerResponse(false, "Esta sessão usa um formato de diário antigo, sem HMAC. A reversão individual fica indisponível; use a reversão completa da sessão.", sessionId);

        var intents = new List<(string Id, string Kind, string Tweak)>();
        var completed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reverted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in journalContent.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            string json = line.Contains('\t') ? line[..line.LastIndexOf('\t')] : line;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() ?? string.Empty : string.Empty;
            string id = root.TryGetProperty("op", out var operationElement) ? operationElement.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(id)) continue;

            if (type == "intent")
            {
                string kind = root.TryGetProperty("kind", out var kindElement) ? kindElement.GetString() ?? string.Empty : string.Empty;
                string tweak = root.TryGetProperty("tweak", out var tweakElement) ? tweakElement.GetString() ?? string.Empty : string.Empty;
                intents.Add((id, kind, tweak));
            }
            else if (type == "done") completed.Add(id);
            else if (type == "reverted") reverted.Add(id);
        }

        var summaries = intents.AsEnumerable().Reverse().Select(item =>
        {
            bool alreadyReverted = reverted.Contains(item.Id);
            bool reversible = item.Kind is "reg" or "quarantine" or "fsutil-trim" or "net-rsc" or "power-plan" or
                "net-rss" or "net-advanced-property" or "tcp-autotuning" or "scheduled-task" or "scheduled-task-startup" or "service-startup" or "usb-selective" or "accessibility-hotkeys";
            string? reason = item.Kind switch
            {
                "quarantine-purge" => "A exclusão definitiva não pode ser desfeita.",
                "reg" or "quarantine" or "fsutil-trim" or "net-rsc" or "power-plan" or "net-rss" or
                "net-advanced-property" or "tcp-autotuning" or "scheduled-task" or "scheduled-task-startup" or "service-startup" or "usb-selective" or "accessibility-hotkeys" => null,
                _ => "Este tipo de operação não possui uma rotina de reversão verificada."
            };
            string status = alreadyReverted
                ? "Revertida"
                : !reversible
                    ? "Sem reversão automática"
                    : completed.Contains(item.Id) ? "Aplicada" : "Pendente de confirmação; pode exigir recuperação";
            return new SessionOperationSummary(item.Id, GetOperationTitle(item.Kind, item.Tweak), status,
                reversible && !alreadyReverted, alreadyReverted ? "Esta operação já foi revertida." : reason);
        }).ToArray();

        return new BrokerResponse(true,
            $"Diário HMAC válido. {summaries.Count(x => x.CanRevert)} operação(ões) podem ser revertidas individualmente.",
            sessionId, SessionOperations: summaries);
    }

    private static string GetOperationTitle(string kind, string tweak)
    {
        if (kind == "reg")
        {
            if (CatalogRegistryMap.ContainsKey(tweak) || CatalogRegistryBatchMap.ContainsKey(tweak))
                return CatalogRepository.Items.FirstOrDefault(item => item.Id.Equals(tweak, StringComparison.OrdinalIgnoreCase))?.Name ?? $"Ajuste {tweak}";
            return tweak.ToUpperInvariant() switch
            {
                "L01" => "Restaurar compatibilidade IPv6",
                "L02" => "Reativar consulta de conectividade do Windows",
                _ => "Ajuste de Registro"
            };
        }

        return kind switch
        {
            "quarantine" => "Restaurar um lote da quarentena",
            "quarantine-purge" => "Exclusão definitiva de item em quarentena",
            "fsutil-trim" => "Restaurar estado anterior de TRIM do NTFS",
            "net-rsc" => "Restaurar estado RSC da interface de rede",
            "power-plan" => "Restaurar plano de energia anterior",
            "net-rss" => "Restaurar estado RSS da interface de rede",
            "net-advanced-property" => "Restaurar propriedade avançada da placa de rede",
            "tcp-autotuning" => "Restaurar ajuste automático TCP anterior",
            "scheduled-task" => "Restaurar tarefa opcional de diagnóstico",
            "scheduled-task-startup" => "Restaurar estado da tarefa agendada",
            "service-startup" => "Restaurar modo de inicialização do serviço",
            "usb-selective" => "Restaurar suspensão seletiva USB",
            "accessibility-hotkeys" => "Restaurar atalhos de acessibilidade",
            "system-repair" => "Reparo do Windows (DISM/SFC)",
            _ => "Operação registrada"
        };
    }

    private static async Task<BrokerResponse> RevertOperationReal(string sessionId, string operationId, byte[] key, PreflightReport preflight)
    {
        string journalPath = Path.Combine(SysRoot, "sessions", $"{sessionId}.jsonl");
        var verified = JournalVerifier.VerifyFile(journalPath, key);
        if (!verified.Valid)
            return new BrokerResponse(false, $"Reversão recusada: diário inválido ({verified.ErrorMessage}).", sessionId, preflight);
        if (verified.Schema != 3)
            return new BrokerResponse(false, "Reversão individual recusada: este diário antigo não tem autenticação HMAC. Use a reversão completa da sessão.", sessionId, preflight);

        string? intentLine = null;
        bool alreadyReverted = false;
        foreach (string line in File.ReadAllLines(journalPath, Encoding.UTF8))
        {
            string json = line.Contains('\t') ? line[..line.LastIndexOf('\t')] : line;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("op", out var operationElement) || operationElement.GetString() != operationId ||
                !root.TryGetProperty("type", out var typeElement)) continue;
            if (typeElement.GetString() == "intent") intentLine = json;
            else if (typeElement.GetString() == "reverted") alreadyReverted = true;
        }

        if (alreadyReverted)
            return new BrokerResponse(true, $"A operação {operationId} já estava revertida; nenhuma nova alteração foi feita.", sessionId, preflight);
        if (intentLine is null)
            return new BrokerResponse(false, "A operação solicitada não existe no diário HMAC desta sessão.", sessionId, preflight);

        using var intentDocument = JsonDocument.Parse(intentLine);
        var intent = intentDocument.RootElement;
        string kind = intent.TryGetProperty("kind", out var kindElement) ? kindElement.GetString() ?? string.Empty : string.Empty;
        HmacJournalWriter writer;
        try
        {
            writer = new HmacJournalWriter(journalPath, sessionId, verified.Schema == 3 ? key : null,
                verified.Schema ?? 3, verified.TotalLines, verified.LastHash ?? string.Empty);
        }
        catch (Exception ex)
        {
            return new BrokerResponse(false, $"Reversão individual bloqueada: não foi possível continuar o diário ({ex.GetType().Name}).", sessionId, preflight);
        }

        using (writer)
        {
            try
            {
                if (kind == "reg")
                {
                    if (!TryGetAllowedRegistryIntent(intent, out RegistryOperationState? registryOperation, out string validationError))
                        throw new InvalidDataException(validationError);
                    RestoreRegistryOperation(registryOperation!);
                }
                else if (kind == "fsutil-trim")
                {
                    RestoreNtfsTrimOperation(intent);
                }
                else if (kind == "net-rsc")
                {
                    RestoreNetworkRscOperation(intent);
                }
                else if (kind == "power-plan")
                {
                    RestorePowerPlanOperation(intent);
                }
                else if (kind == "net-rss") RestoreNetworkRssOperation(intent);
                else if (kind == "net-advanced-property") RestoreNetworkAdvancedPropertyOperation(intent);
                else if (kind == "tcp-autotuning") RestoreTcpAutoTuningOperation(intent);
                else if (kind == "scheduled-task") RestoreScheduledTaskOperation(intent);
                else if (kind == "scheduled-task-startup") RestoreScheduledTaskStartupOperation(intent);
                else if (kind == "service-startup") RestoreServiceStartupOperation(intent);
                else if (kind == "usb-selective") RestoreUsbSelectiveSuspendOperation(intent);
                else if (kind == "accessibility-hotkeys") RestoreAccessibilityHotkeysOperation(intent);
                else if (kind == "quarantine" && intent.TryGetProperty("manifest", out var manifestElement) && manifestElement.GetString() is string manifestPath)
                {
                    var wal = new WalQuarantineManager(SysRoot);
                    var restored = await wal.RestoreFromManifestAsync(manifestPath);
                    if (restored.IntegrityFailures > 0 || !await wal.VerifyRestoredFromManifestAsync(manifestPath))
                        throw new InvalidOperationException("Um ou mais arquivos do lote não puderam ser restaurados e conferidos.");
                }
                else
                {
                    throw new InvalidOperationException("Esta operação não possui uma rotina de reversão individual verificada.");
                }

                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "reverted", ["op"] = operationId });
                return new BrokerResponse(true, $"A operação {operationId} foi revertida e conferida. As demais alterações da sessão foram preservadas.", sessionId, preflight);
            }
            catch (Exception ex)
            {
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "revert-failed", ["op"] = operationId, ["reason"] = ex.Message });
                return new BrokerResponse(false, $"A operação {operationId} não foi revertida: {ex.Message}", sessionId, preflight);
            }
        }
    }

    private static bool TryGetAllowedRegistryIntent(JsonElement intent, out RegistryOperationState? state, out string error)
    {
        state = null;
        error = "O registro da operação não corresponde a um ajuste de Registro autorizado.";
        string tweak = intent.TryGetProperty("tweak", out var tweakElement) ? tweakElement.GetString() ?? string.Empty : string.Empty;
        string recordedPath = intent.TryGetProperty("path", out var pathElement) ? pathElement.GetString() ?? string.Empty : string.Empty;
        string recordedName = intent.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? string.Empty : string.Empty;
        string recordedValue = intent.TryGetProperty("newValue", out var valueElement) ? valueElement.ToString() : string.Empty;
        string recordedKind = intent.TryGetProperty("valueKind", out var kindElement) ? kindElement.GetString() ?? string.Empty : string.Empty;
        string path;
        string name;
        string expectedValue;
        string expectedKind;
        if (CatalogRegistryMap.TryGetValue(tweak, out var catalog))
        {
            path = catalog.Path;
            name = catalog.Name;
            expectedValue = Convert.ToString(catalog.Value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            expectedKind = catalog.Kind;
        }
        else if (CatalogRegistryBatchMap.TryGetValue(tweak, out var batch) &&
            batch.FirstOrDefault(target => target.Path.Equals(recordedPath, StringComparison.OrdinalIgnoreCase) &&
                target.Name.Equals(recordedName, StringComparison.OrdinalIgnoreCase)) is { } batchTarget)
        {
            path = batchTarget.Path;
            name = batchTarget.Name;
            expectedValue = Convert.ToString(batchTarget.Value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            expectedKind = batchTarget.Kind;
        }
        else
        {
            (path, name, expectedValue) = tweak.ToUpperInvariant() switch
            {
                "L01" => (@"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters", "DisabledComponents", "0"),
                "L02" => (@"HKLM\SYSTEM\CurrentControlSet\Services\NlaSvc\Parameters\Internet", "EnableActiveProbing", "1"),
                _ => (string.Empty, string.Empty, string.Empty)
            };
            expectedKind = "DWord";
        }

        if (string.IsNullOrEmpty(path) || !recordedPath.Equals(path, StringComparison.OrdinalIgnoreCase) ||
            !recordedName.Equals(name, StringComparison.OrdinalIgnoreCase) || recordedValue != expectedValue ||
            !recordedKind.Equals(expectedKind, StringComparison.OrdinalIgnoreCase)) return false;

        if (!intent.TryGetProperty("before", out var beforeElement) || beforeElement.ValueKind != JsonValueKind.Object)
        {
            error = "O diário não contém um estado anterior válido para esta operação.";
            return false;
        }

        bool exists = beforeElement.TryGetProperty("exists", out var existsElement) && existsElement.GetBoolean();
        string? beforeValue = beforeElement.TryGetProperty("value", out var beforeValueElement) ? beforeValueElement.ToString() : null;
        string? beforeKind = beforeElement.TryGetProperty("kind", out var beforeKindElement) ? beforeKindElement.GetString() : null;
        if (exists && (beforeValue is null || beforeKind is null ||
            !new[] { "DWord", "QWord", "String", "ExpandString" }.Contains(beforeKind, StringComparer.OrdinalIgnoreCase)))
        {
            error = "O estado anterior do Registro não pode ser restaurado com segurança.";
            return false;
        }

        state = new RegistryOperationState(path, name,
            new RegistryBeforeState(exists, beforeValue, beforeKind),
            new RegistryBeforeState(true, expectedValue, expectedKind));
        error = string.Empty;
        return true;
    }

    private static void RestoreRegistryOperation(RegistryOperationState operation)
    {
        var current = RegistrySnapshotService.CaptureValue(operation.Path, operation.Name);
        RegistryRollbackDecision decision = RegistrySnapshotService.DecideRollback(
            current, operation.Before, operation.ExpectedAfter);
        if (decision == RegistryRollbackDecision.Conflict)
            throw new InvalidOperationException("O valor atual foi alterado depois da aplicação; este item foi bloqueado para preservar a mudança mais recente.");
        if (decision == RegistryRollbackDecision.RestorePreviousValue)
        {
            RegistrySnapshotService.RestoreValue(operation.Path, operation.Name, operation.Before);
        }

        if (!RegistrySnapshotService.Matches(RegistrySnapshotService.CaptureValue(operation.Path, operation.Name), operation.Before))
            throw new InvalidOperationException("O valor anterior não pôde ser restaurado e verificado.");
    }

    private static BrokerResponse ExportDriversReal(string sessionId)
    {
        string backupDir = Path.Combine(SysRoot, "driver-backups", sessionId);
        Directory.CreateDirectory(backupDir);
        string output = RunCommand("pnputil.exe", $"/export-driver * \"{backupDir}\"", 120_000);
        int exported = Directory.Exists(backupDir) ? Directory.GetFiles(backupDir, "*", SearchOption.AllDirectories).Length : 0;
        return exported == 0
            ? new BrokerResponse(false, $"pnputil terminou sem erro, mas nenhum arquivo de driver foi encontrado no destino. Resultado não confirmado. {output}", sessionId)
            : new BrokerResponse(true, $"pnputil retornou sucesso e {exported} arquivo(s) de driver estão no backup local. Isso não comprova que um driver foi instalado. {output}", sessionId);
    }

    private static BrokerResponse RepairSystemHealthReal(string sessionId, string profile, byte[] key, PreflightReport preflight)
    {
        HmacJournalWriter writer;
        int seq;
        try { writer = OpenSessionJournal(sessionId, profile, key, out seq); }
        catch (Exception ex) { return new BrokerResponse(false, $"Reparo bloqueado: não foi possível validar o diário ({ex.GetType().Name}).", sessionId, preflight); }

        using (writer)
        {
            string opId = $"repair-{seq + 1:D3}";
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "intent",
                ["op"] = opId,
                ["kind"] = "system-repair",
                ["desc"] = "DISM e SFC; recuperação manual pelo ponto de restauração se necessário"
            });
            try
            {
                // C6: run DISM RestoreHealth + SFC scannow; produce a short, clear summary; keep raw output collapsed.
                (string dismOut, int dismCode) = RunCommandFull("DISM.exe", "/Online /Cleanup-Image /RestoreHealth", 600_000);
                (string sfcOut, int sfcCode) = RunCommandFull("sfc.exe", "/scannow", 600_000);
                var results = new List<Thalita.Core.RepairCommandResult>
                {
                    Thalita.Core.WindowsRepairOutputParser.Parse("DISM /RestoreHealth", dismOut, dismCode),
                    Thalita.Core.WindowsRepairOutputParser.Parse("sfc /scannow", sfcOut, sfcCode)
                };
                string summary = Thalita.Core.WindowsRepairOutputParser.Summarize(results);
                bool needsRestart = results.Any(r => r.Outcome == Thalita.Core.RepairOutcome.PrecisaReiniciar || r.RestartNote is not null);
                bool notRepaired = results.Any(r => r.Outcome == Thalita.Core.RepairOutcome.NaoReparado);
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = opId });
                return new BrokerResponse(!notRepaired,
                    summary +
                    "\n\nEste reparo não tem reversão automática; se necessário, a recuperação é pelo ponto de restauração do Windows." +
                    (needsRestart ? "\nPrecisa reiniciar: sim." : "") +
                    "\n\n--- detalhes (ocultos por padrão) ---\nDISM:\n" + dismOut + "\nSFC:\n" + sfcOut,
                    sessionId, preflight);
            }
            catch (Exception ex)
            {
                writer.AppendRaw(new Dictionary<string, object?>
                {
                    ["type"] = "system-repair-incomplete",
                    ["op"] = opId,
                    ["reason"] = ex.GetType().Name
                });
                return new BrokerResponse(false,
                    $"O reparo DISM/SFC não foi confirmado ({ex.GetType().Name}). Consulte o ponto de restauração e o diagnóstico antes de repetir.",
                    sessionId, preflight);
            }
        }
    }

    private static BrokerResponse ApplyLegacyRepairReal(string repairId, string sessionId, string profile, byte[] key, PreflightReport preflight)
    {
        if (NetworkMutationPolicy.IsLegacyRepairBlocked(repairId))
            return new BrokerResponse(false, NetworkMutationPolicy.BlockMessage, sessionId, preflight);

        return repairId.ToUpperInvariant() switch
        {
            "L01" => SetSingleReg(repairId, @"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters", "DisabledComponents", 0, sessionId, profile, key, preflight),
            "L02" => SetSingleReg(repairId, @"HKLM\SYSTEM\CurrentControlSet\Services\NlaSvc\Parameters\Internet", "EnableActiveProbing", 1, sessionId, profile, key, preflight),
            _ => new BrokerResponse(false, $"Reparo {repairId} sem implementação verificada; nenhuma alteração foi aplicada.", sessionId, preflight)
        };
    }

    private static BrokerResponse SetSingleReg(string tag, string path, string name, int value, string sessionId, string profile, byte[] key, PreflightReport preflight)
    {
        HmacJournalWriter writer;
        int seq;
        try { writer = OpenSessionJournal(sessionId, profile, key, out seq); }
        catch (Exception ex) { return new BrokerResponse(false, $"Diário existente não pôde ser validado: {ex.Message}"); }

        using (writer)
        {
            var before = RegistrySnapshotService.CaptureValue(path, name);
            if (before.Exists && before.Kind is not ("DWord" or "QWord" or "String" or "ExpandString"))
                return new BrokerResponse(false, $"Reparo recusado: tipo de valor {before.Kind} não tem restauração verificada.", sessionId, preflight);

            string opId = $"legacy-{seq + 1:D3}";
            writer.AppendRaw(new Dictionary<string, object?>
            {
                ["type"] = "intent",
                ["op"] = opId,
                ["kind"] = "reg",
                ["tweak"] = tag,
                ["path"] = path,
                ["name"] = name,
                ["before"] = new { exists = before.Exists, value = before.Value, kind = before.Kind },
                ["newValue"] = value.ToString(),
                ["valueKind"] = "DWord"
            });

            var (root, sub) = RegistrySnapshotService.ParseHiveAndSubKey(path);
            using var created = root!.CreateSubKey(sub, true);
            created.SetValue(name, value, RegistryValueKind.DWord);
            var after = RegistrySnapshotService.CaptureValue(path, name);
            if (!after.Exists || after.Kind != "DWord" || !int.TryParse(after.Value, out int actual) || actual != value)
            {
                RegistrySnapshotService.RestoreValue(path, name, before);
                var restored = RegistrySnapshotService.CaptureValue(path, name);
                return new BrokerResponse(false, RegistrySnapshotService.Matches(restored, before)
                    ? $"Reparo {tag} não foi confirmado; o estado anterior foi restaurado e verificado."
                    : $"Reparo {tag} não foi confirmado e a restauração também não pôde ser verificada; consulte o diário para recuperação.", sessionId, preflight);
            }

            writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = opId });
            return new BrokerResponse(true, $"Reparo {tag} aplicado e conferido. Estado anterior salvo no diário HMAC.", sessionId, preflight);
        }
    }

    /// <summary>C6: run a system command capturing full output + exit code without throwing on non-zero.</summary>
    private static (string Output, int ExitCode) RunCommandFull(string exe, string args, int timeoutMs)
    {
        string executablePath = Path.Combine(Environment.SystemDirectory, exe);
        var psi = new ProcessStartInfo(executablePath, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory
        };
        using var proc = Process.Start(psi);
        if (proc is null) throw new InvalidOperationException($"Não foi possível iniciar {exe}.");

        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(timeoutMs))
        {
            try { proc.Kill(entireProcessTree: true); }
            catch { }
            proc.WaitForExit();
            return ("timeout", -1);
        }

        Task.WaitAll(stdoutTask, stderrTask);
        string stdout = stdoutTask.Result;
        string stderr = stderrTask.Result;
        string combined = string.IsNullOrWhiteSpace(stderr) ? stdout : (stdout + "\n" + stderr);
        return (combined.Trim(), proc.ExitCode);
    }

    private static string RunCommand(string exe, string args, int timeoutMs)
    {
        string executablePath = Path.Combine(Environment.SystemDirectory, exe);
        var psi = new ProcessStartInfo(executablePath, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory
        };
        using var proc = Process.Start(psi);
        if (proc is null) throw new InvalidOperationException($"Não foi possível iniciar {exe}.");

        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(timeoutMs))
        {
            try { proc.Kill(entireProcessTree: true); }
            catch { }
            proc.WaitForExit();
            throw new TimeoutException($"{exe} excedeu o limite de {timeoutMs} ms e foi encerrado.");
        }

        Task.WaitAll(stdoutTask, stderrTask);
        string stdout = stdoutTask.Result.Trim();
        string stderr = stderrTask.Result.Trim();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"{exe} retornou código {proc.ExitCode}. {stderr}");

        string summary = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
        return $"Exit={proc.ExitCode}; {summary.Split('\n').LastOrDefault()?.Trim()}";
    }

    public static async Task RunAsync(string[] args)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Thalita.Broker requer Windows 11.");

        if (!TryGetOwnerIdentity(args, out int ownerProcessId, out string ownerSid, out string expectedBrokerSha256))
            throw new InvalidOperationException("Identidade da janela My Tali ausente ou inválida.");

        var brokerAssembly = System.Reflection.Assembly.GetEntryAssembly() ?? typeof(BrokerDispatcher).Assembly;
        string expectedPublisherThumbprint = BrokerExecutableTrustVerifier.GetAssemblyMetadata(brokerAssembly, "MyTali.PublisherThumbprint");
        using var brokerTrust = BrokerExecutableTrustVerifier.VerifyAndLock(
            Path.Combine(AppContext.BaseDirectory, "Thalita.Broker.exe"),
            expectedBrokerSha256,
            expectedPublisherThumbprint);
        if (!brokerTrust.Allowed)
            throw new UnauthorizedAccessException($"A instalação ou assinatura do Broker não pôde ser validada: {brokerTrust.Reason}");

        Process? owner = null;
        try
        {
            owner = Process.GetProcessById(ownerProcessId);
            // Non-obvious: the owner must be OUR UI in THIS folder + session. Accept MyTali.exe OR MyTali-single.exe
            // (single-file build). NOT removing security: same folder, same session, later VerifyPublisherAndProtectedPath
            // + WinVerifyTrust + %ProgramFiles% still apply to the caller.
            string expectedUiPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "MyTali.exe"));
            string[] expectedUiPaths =
            {
                expectedUiPath,
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "MyTali-single.exe"))
            };
            string? actualUiPath = owner.MainModule?.FileName;
            string actualFull = string.IsNullOrWhiteSpace(actualUiPath) ? string.Empty : Path.GetFullPath(actualUiPath);
            if (owner.SessionId != Process.GetCurrentProcess().SessionId ||
                string.IsNullOrWhiteSpace(actualUiPath) ||
                !expectedUiPaths.Any(p => string.Equals(actualFull, p, StringComparison.OrdinalIgnoreCase)))
                throw new UnauthorizedAccessException("O processo proprietário não corresponde à interface desta pasta/sessão do Windows.");

            using (owner)
            using (var cts = new CancellationTokenSource())
            {
                _ = CancelWhenOwnerExitsAsync(owner, cts);
                var pipeSecurity = new PipeSecurity();
                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    PipeAccessRights.FullControl, AccessControlType.Allow));
                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    PipeAccessRights.FullControl, AccessControlType.Allow));
                var initiatingUserSid = new SecurityIdentifier(ownerSid);
                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    initiatingUserSid, PipeAccessRights.ReadWrite, AccessControlType.Allow));
                string pipeName = $"{PipePrefix}-{ownerProcessId}";

                while (!cts.IsCancellationRequested)
                {
                    using var server = NamedPipeServerStreamAcl.Create(
                        pipeName,
                        PipeDirection.InOut,
                        BrokerPipeProtocol.MaximumConcurrentConnections,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous,
                        4096,
                        4096,
                        pipeSecurity);

                    try { await server.WaitForConnectionAsync(cts.Token); }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested) { break; }

                    try
                    {
                        // RunAsClient can impersonate only after the client has
                        // written a message. Read one bounded frame first, with
                        // a deadline so an idle local pipe cannot hold the Broker.
                        byte[]? payload = null;
                        InvalidDataException? invalidFrame = null;
                        using (var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
                        {
                            requestTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                            try
                            {
                                payload = await BrokerPipeProtocol.ReadFrameAsync(
                                    server,
                                    BrokerPipeProtocol.MaximumRequestFrameBytes,
                                    requestTimeout.Token);
                            }
                            catch (InvalidDataException ex)
                            {
                                invalidFrame = ex;
                            }
                            catch (OperationCanceledException) when (cts.IsCancellationRequested)
                            {
                                break;
                            }
                            catch (OperationCanceledException)
                            {
                                continue;
                            }
                        }

                        if (payload is null && invalidFrame is null) continue;

                        if (!IsAuthorizedClient(server, ownerProcessId, expectedUiPaths, initiatingUserSid.Value,
                                expectedPublisherThumbprint, out string authorizationFailure))
                        {
                            await WriteBrokerResponseAsync(server, new BrokerResponse(
                                false,
                                $"Cliente IPC não corresponde à janela que iniciou esta sessão administrativa. {authorizationFailure}"), cts.Token);
                            continue;
                        }

                        if (invalidFrame is not null)
                        {
                            await WriteBrokerResponseAsync(server, new BrokerResponse(false, invalidFrame.Message), cts.Token);
                            continue;
                        }

                        if (payload is null) continue;

                        BrokerRequest? req;
                        try { req = BrokerRequestProtocol.Deserialize(payload); }
                        catch (InvalidDataException ex)
                        {
                            await WriteBrokerResponseAsync(server, new BrokerResponse(false, ex.Message), cts.Token);
                            continue;
                        }
                        if (req is null)
                        {
                            await WriteBrokerResponseAsync(server, new BrokerResponse(false, "Requisição inválida."), cts.Token);
                            continue;
                        }

                        BrokerResponse resp = await ExecuteAuthorizedAsync(req);
                        await WriteBrokerResponseAsync(server, resp, cts.Token);
                    }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (IOException) when (!cts.IsCancellationRequested)
                    {
                        // The client can close a timed-out or abandoned pipe while
                        // Windows is authenticating it. Treat that as a failed
                        // connection, not as a fatal Broker startup error.
                    }
                    catch (OperationCanceledException) when (!cts.IsCancellationRequested)
                    {
                        // A bounded request/response timed out. Drop this client only.
                    }
                }
            }
        }
        finally
        {
            owner?.Dispose();
        }
    }

    internal static bool TryGetOwnerIdentity(string[] args, out int processId, out string ownerSid, out string expectedBrokerSha256)
    {
        processId = 0;
        ownerSid = string.Empty;
        expectedBrokerSha256 = string.Empty;
        if (args.Length != 3) return false;

        const string pidPrefix = "--owner-pid=";
        const string sidPrefix = "--owner-sid=";
        const string hashPrefix = "--broker-sha256=";
        string? pidValue = args.FirstOrDefault(x => x.StartsWith(pidPrefix, StringComparison.Ordinal))?[pidPrefix.Length..];
        string? sidValue = args.FirstOrDefault(x => x.StartsWith(sidPrefix, StringComparison.Ordinal))?[sidPrefix.Length..];
        string? hashValue = args.FirstOrDefault(x => x.StartsWith(hashPrefix, StringComparison.Ordinal))?[hashPrefix.Length..];
        if (pidValue is null || sidValue is null || hashValue is null ||
            !int.TryParse(pidValue, out processId) || processId <= 0 ||
            !BrokerExecutableTrustVerifier.TryNormalizeSha256(hashValue, out expectedBrokerSha256))
            return false;

        try
        {
            ownerSid = new SecurityIdentifier(sidValue).Value;
            return true;
        }
        catch (ArgumentException)
        {
            processId = 0;
            ownerSid = string.Empty;
            expectedBrokerSha256 = string.Empty;
            return false;
        }
    }

    private static async Task CancelWhenOwnerExitsAsync(Process owner, CancellationTokenSource cts)
    {
        try
        {
            await owner.WaitForExitAsync();
            if (!cts.IsCancellationRequested) cts.Cancel();
        }
        catch (InvalidOperationException)
        {
            if (!cts.IsCancellationRequested) cts.Cancel();
        }
    }

    private static bool IsAuthorizedClient(
        NamedPipeServerStream server,
        int ownerProcessId,
        string[] expectedUiPaths,
        string expectedSid,
        string expectedPublisherThumbprint,
        out string failureReason)
    {
        failureReason = string.Empty;
        if (!GetNamedPipeClientProcessId(server.SafePipeHandle, out uint clientPid))
        {
            failureReason = $"O Windows não informou o PID do cliente do pipe (erro {Marshal.GetLastWin32Error()}).";
            return false;
        }

        if (clientPid != (uint)ownerProcessId)
        {
            failureReason = $"PID conectado {clientPid} difere da janela proprietária {ownerProcessId}.";
            return false;
        }

        try
        {
            using Process client = Process.GetProcessById(ownerProcessId);
            string? clientPath = client.MainModule?.FileName;
            if (client.SessionId != Process.GetCurrentProcess().SessionId)
            {
                failureReason = "A janela e o Broker estão em sessões diferentes do Windows.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(clientPath) ||
                !expectedUiPaths.Any(p => string.Equals(Path.GetFullPath(clientPath), p, StringComparison.OrdinalIgnoreCase)))
            {
                failureReason = $"O cliente conectado executa '{(string.IsNullOrWhiteSpace(clientPath) ? "caminho indisponível" : Path.GetFileName(clientPath))}', não MyTali.exe desta pasta.";
                return false;
            }

            if (!BrokerExecutableTrustVerifier.VerifyPublisherAndProtectedPath(clientPath, expectedPublisherThumbprint, out string signatureFailure))
            {
                failureReason = $"A assinatura ou a pasta protegida da interface não foi validada: {signatureFailure}";
                return false;
            }

            string? clientSid = null;
            server.RunAsClient(() =>
            {
                using var identity = WindowsIdentity.GetCurrent();
                clientSid = identity.User?.Value;
            });

            if (string.IsNullOrWhiteSpace(clientSid))
            {
                failureReason = "O Windows não forneceu o SID do cliente durante a impersonação do pipe.";
                return false;
            }

            if (!string.Equals(clientSid, expectedSid, StringComparison.OrdinalIgnoreCase))
            {
                failureReason = "O SID conectado difere da conta que iniciou esta janela.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            failureReason = $"A verificação do cliente falhou ({ex.GetType().Name}: {ex.Message}).";
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    private static async Task WriteBrokerResponseAsync(Stream pipe, BrokerResponse response, CancellationToken brokerToken)
    {
        byte[] payload;
        try
        {
            using var bounded = new BoundedResponseStream(BrokerPipeProtocol.MaximumResponseFrameBytes);
            JsonSerializer.Serialize(bounded, response);
            payload = bounded.ToArray();
        }
        catch (InvalidDataException)
        {
            payload = JsonSerializer.SerializeToUtf8Bytes(new BrokerResponse(
                false, "A resposta excedeu o limite seguro do canal. Refine a consulta e tente novamente."));
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(brokerToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await BrokerPipeProtocol.WriteFrameAsync(
            pipe,
            payload,
            BrokerPipeProtocol.MaximumResponseFrameBytes,
            timeout.Token);
    }

    private sealed class BoundedResponseStream(int maximumBytes) : MemoryStream
    {
        private void EnsureCapacityFor(int count)
        {
            if (count < 0 || count > maximumBytes - Length)
                throw new InvalidDataException("A resposta do Broker excedeu o limite seguro de bytes.");
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            EnsureCapacityFor(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            EnsureCapacityFor(buffer.Length);
            base.Write(buffer);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            EnsureCapacityFor(count);
            return base.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            EnsureCapacityFor(buffer.Length);
            return base.WriteAsync(buffer, cancellationToken);
        }
    }
}
