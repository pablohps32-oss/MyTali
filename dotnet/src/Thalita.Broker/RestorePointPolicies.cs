using Thalita.Core;

namespace Thalita.Broker;

/// <summary>
/// Stores the user's decision for the current elevated Broker process. A choice
/// is requested at most once; a rejection also remains in effect until the
/// Broker closes so repeated actions do not reopen the same warning.
/// </summary>
public sealed class OneTimeRestorePointFallbackConsent
{
    private readonly object _gate = new();
    private bool? _decision;

    public bool TryConfirm(Func<bool> prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        lock (_gate)
        {
            if (_decision is bool previousDecision)
                return previousDecision;

            bool decision = prompt();
            _decision = decision;
            return decision;
        }
    }
}

/// <summary>Restore-point coverage for catalog operations and authenticated rollback records.</summary>
public static class SystemRestorePointPolicy
{
    private static readonly HashSet<string> WindowsMutationJournalKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "reg",
        "fsutil-trim",
        "service-startup",
        "scheduled-task-startup",
        "scheduled-task",
        "net-rsc",
        "net-rss",
        "net-advanced-property",
        "tcp-autotuning",
        "power-plan",
        "usb-selective",
        "accessibility-hotkeys"
    };

    /// <summary>NET-04 is read-only; policy-blocked entries cannot be applied and do not request System Restore.</summary>
    public static bool CatalogItemRequiresRestorePoint(string? catalogId) =>
        !string.IsNullOrWhiteSpace(catalogId) &&
        !catalogId.Equals("NET-04", StringComparison.OrdinalIgnoreCase) &&
        !NetworkMutationPolicy.IsCatalogMutationBlocked(catalogId);

    /// <summary>
    /// Describes an already validated Windows mutation that may continue after
    /// the user accepts the one-time no-restore-point warning. The UI's
    /// per-operation confirmation and command-specific validation still apply.
    /// </summary>
    public static string? DescribeJournalOnlyFallback(BrokerCommandType command, string? targetId) => command switch
    {
        BrokerCommandType.ApplyCatalogItem when CatalogItemRequiresRestorePoint(targetId) &&
            BrokerDispatcher.IsCatalogOperationImplemented(targetId) => $"aplicar o ajuste {targetId}",
        BrokerCommandType.ManageStartupService => "alterar o serviço de inicialização",
        BrokerCommandType.ManageScheduledTask => "alterar a tarefa agendada",
        BrokerCommandType.ApplyLegacyRepair => "executar o reparo selecionado do Windows",
        BrokerCommandType.RepairSystemHealth => "executar o reparo de integridade do Windows",
        _ => null
    };

    /// <summary>
    /// File quarantine is managed through its own WAL, and permanent purge cannot
    /// be recovered by System Restore. Known Windows-setting mutations require a
    /// verified point before they are applied or reversed.
    /// </summary>
    public static bool JournalKindRequiresRestorePoint(string? kind) =>
        !string.IsNullOrWhiteSpace(kind) && WindowsMutationJournalKinds.Contains(kind);
}

public enum UsbSelectiveSuspendAction
{
    AlreadyDisabled,
    Apply,
    Unknown
}

/// <summary>Fail-closed interpretation of the active power plan's USB AC index.</summary>
public static class UsbSelectiveSuspendPolicy
{
    public static UsbSelectiveSuspendAction GetAction(int acIndex) => acIndex switch
    {
        0 => UsbSelectiveSuspendAction.AlreadyDisabled,
        1 => UsbSelectiveSuspendAction.Apply,
        _ => UsbSelectiveSuspendAction.Unknown
    };
}
