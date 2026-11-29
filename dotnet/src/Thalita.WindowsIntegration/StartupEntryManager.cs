using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using Thalita.Core;

namespace Thalita.WindowsIntegration;

public sealed record StartupRegistryValue(string Name, string? Data, string Kind);
public sealed record StartupRegistryBackup(StartupRegistryValue Value, DateTimeOffset DisabledAtUtc);
public sealed record StartupChangeResult(bool Success, string Message);

/// <summary>
/// Reversible management for the signed-in user's HKCU\Run values and Startup-folder files.
/// Machine-wide Run keys, services, and scheduled tasks remain read-only/outside this manager.
/// </summary>
public sealed class StartupEntryManager
{
    private const string EnabledIdPrefix = "HKCU\\Run\\";
    private const string BackupIdPrefix = "HKCU\\MyTaliStartupBackup\\";
    private static readonly object MutationLock = new();
    private readonly IStartupRegistryStore _store;
    private readonly IStartupFolderStore _folderStore;

    public StartupEntryManager() : this(new WindowsStartupRegistryStore(), new StartupFolderStore()) { }

    public StartupEntryManager(IStartupRegistryStore store) : this(store, EmptyStartupFolderStore.Instance) { }

    public StartupEntryManager(IStartupRegistryStore store, IStartupFolderStore folderStore)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _folderStore = folderStore ?? throw new ArgumentNullException(nameof(folderStore));
    }

    public IReadOnlyList<StartupEntry> ReadEntries()
    {
        var result = new List<StartupEntry>();
        foreach (StartupRegistryValue value in _store.ReadEnabledValues())
        {
            bool protectedItem = IsProtected(value.Name, value.Data);
            result.Add(new StartupEntry(EnabledIdPrefix + value.Name, value.Name, "Não identificado",
                "HKCU\\Run · usuário atual", true, protectedItem)
            {
                Command = value.Data,
                RegistryValueName = value.Name,
                RegistryValueKind = value.Kind,
                SourceType = StartupEntry.RegistryRunSource,
                CanManage = IsSupportedKind(value.Kind) && !protectedItem
            });
        }

        foreach (StartupRegistryBackup backup in _store.ReadBackups())
        {
            StartupRegistryValue value = backup.Value;
            bool protectedItem = IsProtected(value.Name, value.Data);
            result.Add(new StartupEntry(BackupIdPrefix + BackupKeyFor(value.Name), value.Name, "Não identificado",
                $"Desativado pelo My Tali · {backup.DisabledAtUtc.ToLocalTime():dd/MM/yyyy HH:mm}", false, protectedItem)
            {
                Command = value.Data,
                RegistryValueName = value.Name,
                RegistryValueKind = value.Kind,
                SourceType = StartupEntry.RegistryRunSource,
                CanManage = IsSupportedKind(value.Kind) && !protectedItem
            });
        }

        result.AddRange(_folderStore.ReadEntries());
        return result.OrderByDescending(x => x.Enabled).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public StartupChangeResult SetEnabled(StartupEntry selectedEntry, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(selectedEntry);
        if (selectedEntry.SourceType == StartupEntry.UserStartupFolderSource ||
            selectedEntry.SourceType == StartupEntry.CommonStartupFolderSource)
            return _folderStore.SetEnabled(selectedEntry, enabled);
        if (selectedEntry.SourceType != StartupEntry.RegistryRunSource)
            return new(false, "A origem deste item não é reconhecida pelo gerenciador de inicialização.");
        if (selectedEntry.CriticalProtected)
            return new(false, "Esta entrada está protegida e não pode ser alterada pelo My Tali.");
        if (string.IsNullOrWhiteSpace(selectedEntry.RegistryValueName) ||
            selectedEntry.RegistryValueName.Length > 255 || selectedEntry.RegistryValueName.Contains('\0'))
            return new(false, "O nome da entrada não é válido.");

        string name = selectedEntry.RegistryValueName;
        string expectedId = enabled
            ? BackupIdPrefix + BackupKeyFor(name)
            : EnabledIdPrefix + name;
        if (!string.Equals(selectedEntry.Id, expectedId, StringComparison.Ordinal))
            return new(false, "A entrada selecionada não corresponde ao registro atual. Atualize a lista e tente novamente.");
        if (enabled == selectedEntry.Enabled)
            return new(false, "O estado da entrada já mudou. Atualize a lista antes de tentar novamente.");
        if (!selectedEntry.CanManage || !IsSupportedKind(selectedEntry.RegistryValueKind) || selectedEntry.Command is null)
            return new(false, "O tipo deste valor não é suportado para alteração segura. Nada foi modificado.");

        lock (MutationLock)
            return enabled ? Restore(selectedEntry) : Disable(selectedEntry);
    }

    private StartupChangeResult Disable(StartupEntry selected)
    {
        string name = selected.RegistryValueName!;
        StartupRegistryValue? current = _store.ReadEnabledValue(name);
        if (!MatchesSelection(current, selected))
            return new(false, "A entrada mudou desde que a lista foi carregada. Nenhum dado foi removido; atualize e confira novamente.");
        if (_store.ReadBackup(name) is not null)
            return new(false, "Já existe uma cópia de reversão para esta entrada. Nenhum dado foi removido.");

        var backup = new StartupRegistryBackup(current!, DateTimeOffset.UtcNow);
        if (!_store.TryWriteBackup(backup))
            return new(false, "Não foi possível gravar a cópia reversível. A entrada continua ativa.");

        StartupRegistryValue? latest = _store.ReadEnabledValue(name);
        if (!SameValue(current!, latest) || !_store.TryDeleteEnabledValue(name, current!))
        {
            // Keep the durable copy if another process changed the source while the operation ran.
            if (SameValue(current!, latest)) _store.TryDeleteBackup(name, current!);
            return new(false, "A entrada mudou durante a operação e não foi desativada. Confira a lista e tente novamente.");
        }

        return new(true, $"“{name}” foi desativada. O comando e o tipo original foram guardados para restauração.");
    }

    private StartupChangeResult Restore(StartupEntry selected)
    {
        string name = selected.RegistryValueName!;
        StartupRegistryBackup? backup = _store.ReadBackup(name);
        if (backup is null || !MatchesSelection(backup.Value, selected))
            return new(false, "A cópia original não corresponde à entrada selecionada. Nenhuma alteração foi feita.");
        if (_store.ReadEnabledValue(name) is not null)
            return new(false, "Já existe uma entrada ativa com esse nome. Para evitar sobrescrever dados, a restauração foi bloqueada.");

        if (!_store.TryWriteEnabledValue(backup.Value))
            return new(false, "Não foi possível restaurar a entrada. A cópia de reversão continua guardada.");

        if (!SameValue(backup.Value, _store.ReadEnabledValue(name)))
        {
            // Do not remove the backup if the registry provider did not confirm the exact value.
            return new(false, "O Windows não confirmou o valor restaurado. A cópia original foi mantida.");
        }

        if (!_store.TryDeleteBackup(name, backup.Value))
            return new(true, "A entrada foi restaurada e conferida. A cópia auxiliar permaneceu guardada; atualize a lista.");
        return new(true, $"“{name}” foi restaurada com o tipo e comando originais.");
    }

    private static bool MatchesSelection(StartupRegistryValue? value, StartupEntry selected) =>
        value is not null &&
        string.Equals(value.Name, selected.RegistryValueName, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(value.Data, selected.Command, StringComparison.Ordinal) &&
        string.Equals(value.Kind, selected.RegistryValueKind, StringComparison.OrdinalIgnoreCase);

    private static bool SameValue(StartupRegistryValue? left, StartupRegistryValue? right) =>
        left is not null && right is not null &&
        string.Equals(left.Name, right.Name, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Data, right.Data, StringComparison.Ordinal) &&
        string.Equals(left.Kind, right.Kind, StringComparison.OrdinalIgnoreCase);

    private static bool IsSupportedKind(string? kind) =>
        string.Equals(kind, RegistryValueKind.String.ToString(), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(kind, RegistryValueKind.ExpandString.ToString(), StringComparison.OrdinalIgnoreCase);

    private static bool IsProtected(string name, string? data) =>
        new[] { name, data ?? string.Empty }.Any(value =>
            value.Contains("SecurityHealth", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("WindowsDefender", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("Microsoft.WindowsSecurity", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("WinDefend", StringComparison.OrdinalIgnoreCase));

    private static string BackupKeyFor(string name) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToUpperInvariant()))).ToLowerInvariant();
}

public interface IStartupRegistryStore
{
    IReadOnlyList<StartupRegistryValue> ReadEnabledValues();
    StartupRegistryValue? ReadEnabledValue(string name);
    IReadOnlyList<StartupRegistryBackup> ReadBackups();
    StartupRegistryBackup? ReadBackup(string name);
    bool TryWriteBackup(StartupRegistryBackup backup);
    bool TryDeleteBackup(string name, StartupRegistryValue expectedValue);
    bool TryDeleteEnabledValue(string name, StartupRegistryValue expectedValue);
    bool TryWriteEnabledValue(StartupRegistryValue value);
}

internal sealed class WindowsStartupRegistryStore : IStartupRegistryStore
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string BackupPath = @"Software\My Tali\StartupBackup";

    public IReadOnlyList<StartupRegistryValue> ReadEnabledValues()
    {
        if (!OperatingSystem.IsWindows()) return Array.Empty<StartupRegistryValue>();
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunPath, writable: false);
        if (key is null) return Array.Empty<StartupRegistryValue>();
        return key.GetValueNames().Select(name => ReadValue(key, name)).Where(x => x is not null).Cast<StartupRegistryValue>().ToArray();
    }

    public StartupRegistryValue? ReadEnabledValue(string name)
    {
        if (!OperatingSystem.IsWindows()) return null;
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunPath, writable: false);
        return key is null || !key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase) ? null : ReadValue(key, name);
    }

    public IReadOnlyList<StartupRegistryBackup> ReadBackups()
    {
        if (!OperatingSystem.IsWindows()) return Array.Empty<StartupRegistryBackup>();
        using RegistryKey? root = Registry.CurrentUser.OpenSubKey(BackupPath, writable: false);
        if (root is null) return Array.Empty<StartupRegistryBackup>();
        var backups = new List<StartupRegistryBackup>();
        foreach (string childName in root.GetSubKeyNames())
        {
            using RegistryKey? key = root.OpenSubKey(childName, writable: false);
            if (key is null) continue;
            string? name = key.GetValue("ValueName") as string;
            string? data = key.GetValue("ValueData", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            string? kind = key.GetValue("ValueKind") as string;
            string? timestamp = key.GetValue("DisabledAtUtc") as string;
            if (string.IsNullOrWhiteSpace(name) || data is null || !StartupEntryManagerKind.IsSupported(kind) ||
                !DateTimeOffset.TryParse(timestamp, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset disabledAt)) continue;
            backups.Add(new StartupRegistryBackup(new StartupRegistryValue(name, data, kind!), disabledAt));
        }
        return backups;
    }

    public StartupRegistryBackup? ReadBackup(string name) => ReadBackups()
        .FirstOrDefault(x => string.Equals(x.Value.Name, name, StringComparison.OrdinalIgnoreCase));

    public bool TryWriteBackup(StartupRegistryBackup backup)
    {
        if (!OperatingSystem.IsWindows() || !StartupEntryManagerKind.IsSupported(backup.Value.Kind) || backup.Value.Data is null) return false;
        try
        {
            using RegistryKey root = Registry.CurrentUser.CreateSubKey(WindowsStartupRegistryStore.BackupPath, writable: true);
            string keyName = BackupKeyFor(backup.Value.Name);
            using RegistryKey? existing = root.OpenSubKey(keyName, writable: false);
            if (existing is not null) return false;
            using RegistryKey key = root.CreateSubKey(keyName, writable: true);
            key.SetValue("ValueName", backup.Value.Name, RegistryValueKind.String);
            key.SetValue("ValueData", backup.Value.Data, RegistryValueKind.String);
            key.SetValue("ValueKind", backup.Value.Kind, RegistryValueKind.String);
            key.SetValue("DisabledAtUtc", backup.DisabledAtUtc.ToUniversalTime().ToString("O"), RegistryValueKind.String);
            key.Flush();
            root.Flush();
            return true;
        }
        catch { return false; }
    }

    public bool TryDeleteBackup(string name, StartupRegistryValue expectedValue)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using RegistryKey? root = Registry.CurrentUser.OpenSubKey(BackupPath, writable: true);
            if (root is null) return false;
            string keyName = BackupKeyFor(name);
            using RegistryKey? key = root.OpenSubKey(keyName, writable: false);
            if (key is null || !string.Equals(key.GetValue("ValueName") as string, expectedValue.Name, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(key.GetValue("ValueData", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string, expectedValue.Data, StringComparison.Ordinal) ||
                !string.Equals(key.GetValue("ValueKind") as string, expectedValue.Kind, StringComparison.OrdinalIgnoreCase)) return false;
            key.Dispose();
            root.DeleteSubKeyTree(keyName, throwOnMissingSubKey: false);
            root.Flush();
            return true;
        }
        catch { return false; }
    }

    public bool TryDeleteEnabledValue(string name, StartupRegistryValue expectedValue)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunPath, writable: true);
            if (key is null || !string.Equals(key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string, expectedValue.Data, StringComparison.Ordinal) ||
                !string.Equals(key.GetValueKind(name).ToString(), expectedValue.Kind, StringComparison.OrdinalIgnoreCase)) return false;
            key.DeleteValue(name, throwOnMissingValue: false);
            key.Flush();
            return true;
        }
        catch { return false; }
    }

    public bool TryWriteEnabledValue(StartupRegistryValue value)
    {
        if (!OperatingSystem.IsWindows() || value.Data is null || !StartupEntryManagerKind.IsSupported(value.Kind)) return false;
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunPath, writable: true);
            if (key.GetValueNames().Contains(value.Name, StringComparer.OrdinalIgnoreCase)) return false;
            RegistryValueKind kind = Enum.Parse<RegistryValueKind>(value.Kind, ignoreCase: true);
            key.SetValue(value.Name, value.Data, kind);
            key.Flush();
            return true;
        }
        catch { return false; }
    }

    private static StartupRegistryValue? ReadValue(RegistryKey key, string name)
    {
        try
        {
            RegistryValueKind kind = key.GetValueKind(name);
            object? raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            string? data = raw as string;
            if (raw is not string && raw is not null) data = $"[Tipo não textual: {kind}]";
            return new StartupRegistryValue(name, data, kind.ToString());
        }
        catch { return null; }
    }

    private static string BackupKeyFor(string name) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToUpperInvariant()))).ToLowerInvariant();
}

internal static class StartupEntryManagerKind
{
    public static bool IsSupported(string? kind) =>
        string.Equals(kind, RegistryValueKind.String.ToString(), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(kind, RegistryValueKind.ExpandString.ToString(), StringComparison.OrdinalIgnoreCase);
}
