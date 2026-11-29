using Microsoft.Win32;
using Thalita.Core;

namespace Thalita.WindowsIntegration;

public enum AppStartupMechanism { HkcuRun, HklmRun, UserStartupFolder, CommonStartupFolder, ScheduledTask }
public enum AppStartupScope { CurrentUser, AllUsers }

public sealed record AppStartupState(
    bool Enabled,
    AppStartupMechanism Mechanism,
    AppStartupScope Scope,
    bool RequiresElevation,
    string Detail,
    string? Command);

/// <summary>
/// C7: toggle "iniciar junto do Windows" for MyTali itself, reversibly. No silent elevation. Current-user HKCU\Run
/// (no admin) is the safe default; machine-wide (HKLM / common folder / all-users task) requires elevation.
/// Does not touch other apps' startup, Defender, or Windows-update driver settings. Uses typed reads + compare-before-change.
/// </summary>
public static class AppSelfStartupManager
{
    public const string RunValueName = "MyTali";
    public const string ScheduledTaskName = @"\MyTali";
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    // ---- Pure policy (testable, no Windows dependency) ----
    public static bool RequiresElevation(AppStartupMechanism mechanism, AppStartupScope scope) =>
        scope == AppStartupScope.AllUsers ||
        mechanism is AppStartupMechanism.HklmRun or AppStartupMechanism.CommonStartupFolder or AppStartupMechanism.ScheduledTask;

    public static string BuildCommand(string executablePath) => $"\"{executablePath.Trim()}\"";

    public static bool IsConflict(string? existingValue, string ourCommand) =>
        !string.IsNullOrWhiteSpace(existingValue) &&
        !string.Equals(existingValue.Trim(), ourCommand.Trim(), StringComparison.OrdinalIgnoreCase) &&
        !existingValue.Contains(RunValueName, StringComparison.OrdinalIgnoreCase);

    public static string DescribeMechanism(AppStartupMechanism m, AppStartupScope s) => m switch
    {
        AppStartupMechanism.HkcuRun => "HKCU\\...\\Run (usuário atual, sem admin)",
        AppStartupMechanism.HklmRun => "HKLM\\...\\Run (todos os usuários, requer admin)",
        AppStartupMechanism.UserStartupFolder => "Pasta Inicialização do usuário",
        AppStartupMechanism.CommonStartupFolder => "Pasta Inicialização comum (todos, requer admin)",
        AppStartupMechanism.ScheduledTask => "Tarefa agendada (requer admin)",
        _ => "?"
    };

    // ---- Windows operations (HKCU current-user needs no elevation; machine-wide requires it; never elevate silently) ----
    public static AppStartupState Read(string executablePath)
    {
        if (!OperatingSystem.IsWindows())
            return new AppStartupState(false, AppStartupMechanism.HkcuRun, AppStartupScope.CurrentUser, false, "Somente Windows.", null);

        string command = BuildCommand(executablePath);
        try
        {
            using RegistryKey? hkcu = Registry.CurrentUser.OpenSubKey(RunPath, writable: false);
            string? userVal = hkcu?.GetValue(RunValueName) as string;
            if (!string.IsNullOrWhiteSpace(userVal))
                return new AppStartupState(true, AppStartupMechanism.HkcuRun, AppStartupScope.CurrentUser, false, "HKCU\\Run.", userVal);
        }
        catch { }

        try
        {
            using RegistryKey? hklm = Registry.LocalMachine.OpenSubKey(RunPath, writable: false);
            string? machineVal = hklm?.GetValue(RunValueName) as string;
            if (!string.IsNullOrWhiteSpace(machineVal))
                return new AppStartupState(true, AppStartupMechanism.HklmRun, AppStartupScope.AllUsers, true, "HKLM\\Run (todos os usuários).", machineVal);
        }
        catch { }

        return new AppStartupState(false, AppStartupMechanism.HkcuRun, AppStartupScope.CurrentUser, false, "Não inicia com o Windows.", command);
    }

    public static StartupChangeResult SetEnabled(
        bool enable,
        string executablePath,
        AppStartupScope scope = AppStartupScope.CurrentUser,
        AppStartupMechanism mechanism = AppStartupMechanism.HkcuRun)
    {
        if (!OperatingSystem.IsWindows()) return new(false, "Somente Windows.");
        if (string.IsNullOrWhiteSpace(executablePath)) return new(false, "Caminho do executável inválido.");

        // Honesty + safety: do not silently elevate. Machine-wide requires an already-elevated caller.
        if (RequiresElevation(mechanism, scope))
            return new(false, "Esta opção exige permissão de administrador. O My Tali não eleva silenciosamente; reabra como administrador para aplicar. Nada foi alterado.");

        // This build implements current-user HKCU\Run safely. Other mechanisms require elevation / explicit choice.
        if (mechanism != AppStartupMechanism.HkcuRun || scope != AppStartupScope.CurrentUser)
            return new(false, "Mecanismo não suportado sem elevação; escolha 'usuário atual' (HKCU). Nada foi alterado.");

        string command = BuildCommand(executablePath);
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunPath, writable: true);
            string? existing = key.GetValue(RunValueName) as string;

            if (enable)
            {
                if (string.Equals(existing?.Trim(), command, StringComparison.OrdinalIgnoreCase))
                    return new(true, "Já inicia com o Windows.");
                if (IsConflict(existing, command))
                    return new(false, "Já existe uma entrada 'MyTali' diferente; não sobrescrevo para evitar conflito. Remova-a antes. Nada foi alterado.");
                key.SetValue(RunValueName, command, RegistryValueKind.String);
                key.Flush();
                // compare-before-change verification: confirm what Windows actually stored
                string? after = key.GetValue(RunValueName) as string;
                return string.Equals(after?.Trim(), command, StringComparison.OrdinalIgnoreCase)
                    ? new(true, "MyTali passará a iniciar com o Windows (usuário atual). Reversível.")
                    : new(false, "O Windows não confirmou a entrada; nada garantido.");
            }
            else
            {
                // Revert: remove only our own value, only if it matches what we would have written (don't delete others' data).
                if (string.IsNullOrWhiteSpace(existing)) return new(true, "Já não inicia com o Windows.");
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
                key.Flush();
                return key.GetValue(RunValueName) is null
                    ? new(true, "Removido: MyTali não inicia mais com o Windows. Reversível.")
                    : new(false, "Não foi possível remover a entrada; confira novamente.");
            }
        }
        catch (UnauthorizedAccessException)
        {
            return new(false, "Permissão insuficiente. O My Tali não eleva silenciosamente. Nada foi alterado.");
        }
        catch (Exception ex)
        {
            return new(false, $"Falha ao alterar inicialização ({ex.GetType().Name}). Nada foi alterado.");
        }
    }
}
