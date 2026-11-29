using System.Diagnostics;
using Microsoft.Win32;

namespace Thalita.WindowsIntegration;

public sealed record UninstallOptions(bool RemoveUserData = false, bool RemoveMachineData = false, bool Silent = true);

public sealed record UninstallerInfo(bool Found, string? UninstallerPath, string? InstallDirectory, string Detail);

/// <summary>
/// C2: locate and invoke MyTali's installed uninstaller (Inno Setup unins000.exe / registry Uninstall key).
/// Does NOT delete user data by default; removing data is an explicit separate choice. Never deletes
/// %LocalAppData%\ProjectThalita or %ProgramData%\ProjectThalita silently. Removes app startup entry first.
/// </summary>
public static class AppUninstallService
{
    public const string InnoAppId = "8D6B4A1E-301F-49D2-9B61-7C3042C5E931";
    public const string UninstallerFileName = "unins000.exe";
    public const string UserDataFolderName = "ProjectThalita";

    public static readonly string[] NeverSilentlyDelete = new[]
    {
        @"%LOCALAPPDATA%\ProjectThalita", @"%PROGRAMDATA%\ProjectThalita"
    };

    public static UninstallerInfo FindUninstaller(string appBaseDirectory)
    {
        // 1) unins000.exe next to the app
        try
        {
            string local = System.IO.Path.Combine(appBaseDirectory, UninstallerFileName);
            if (System.IO.File.Exists(local))
                return new UninstallerInfo(true, local, appBaseDirectory, "unins000.exe na pasta de instalação.");
        }
        catch { }

        // 2) registry Uninstall key (Inno)
        if (OperatingSystem.IsWindows())
        {
            foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            {
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
                        using RegistryKey? k = baseKey.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{InnoAppId}_is1");
                        if (k is null) continue;
                        string? q = k.GetValue("QuietUninstallString") as string ?? k.GetValue("UninstallString") as string;
                        string? loc = k.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrWhiteSpace(q))
                        {
                            string path = ExtractExe(q);
                            if (System.IO.File.Exists(path)) return new UninstallerInfo(true, path, loc, "Registro Uninstall.");
                        }
                        if (!string.IsNullOrWhiteSpace(loc))
                        {
                            string cand = System.IO.Path.Combine(loc, UninstallerFileName);
                            if (System.IO.File.Exists(cand)) return new UninstallerInfo(true, cand, loc, "Registro Uninstall.");
                        }
                    }
                    catch { }
                }
            }
        }

        return new UninstallerInfo(false, null, null,
            "Desinstalador não encontrado (app não instalado por instalador, ou já removido). Use 'Desinstalar My Tali' no menu do Windows.");
    }

    public static string BuildArguments(UninstallOptions o)
    {
        // Inno Setup: /SILENT, /VERYSILENT, /NORESTART. We never pass data-deletion silently.
        var args = new List<string>();
        if (o.Silent) args.Add("/VERYSILENT");
        args.Add("/NORESTART");
        // Data removal is handled explicitly by caller after confirmation; not a hidden flag here.
        return string.Join(' ', args);
    }

    /// <summary>User data + machine data paths that require explicit confirmation before any removal.</summary>
    public static (string UserData, string MachineData) DataPaths()
    {
        string user = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), UserDataFolderName);
        string machine = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), UserDataFolderName);
        return (user, machine);
    }

    /// <summary>
    /// Prepare self-cleanup (remove app's own startup entries) then start the uninstaller.
    /// Caller is responsible for having shown confirmation. Returns (started, message).
    /// </summary>
    public static (bool Started, string Message) StartUninstall(
        string appBaseDirectory, string executablePath, UninstallOptions options)
    {
        // C7 tie-in: don't leave a startup entry pointing at a removed app.
        try { _ = AppSelfStartupManager.SetEnabled(false, executablePath); } catch { }

        UninstallerInfo info = FindUninstaller(appBaseDirectory);
        if (!info.Found || string.IsNullOrWhiteSpace(info.UninstallerPath))
            return (false, info.Detail);

        try
        {
            var psi = new ProcessStartInfo(info.UninstallerPath, BuildArguments(options))
            {
                UseShellExecute = true,
                WorkingDirectory = info.InstallDirectory ?? appBaseDirectory
            };
            Process.Start(psi);
            string dataNote = options.RemoveUserData || options.RemoveMachineData
                ? "Remoção de dados solicitada explicitamente; confira o resultado."
                : "Dados do usuário preservados por padrão.";
            return (true, $"Desinstalador iniciado. {dataNote}");
        }
        catch (Exception ex)
        {
            return (false, $"Não foi possível iniciar o desinstalador ({ex.GetType().Name}). Nada foi removido.");
        }
    }

    private static string ExtractExe(string cmd)
    {
        cmd = cmd.Trim();
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            return end > 1 ? cmd[1..end] : cmd.Trim('"');
        }
        int space = cmd.IndexOf(' ');
        return space > 0 ? cmd[..space] : cmd;
    }
}
