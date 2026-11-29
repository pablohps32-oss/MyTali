using System.ComponentModel;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Microsoft.Win32;
using Thalita.Core;

namespace Thalita.WindowsIntegration;

public sealed record ServiceStartupAssessment(bool CanManage, bool IsProtected, string Note);
public enum ServiceStartupRollbackDecision { RestorePrevious, AlreadyRestored, Conflict }

/// <summary>Reads service startup configuration and changes only its start mode; it never starts or stops a service.</summary>
public static class WindowsServiceStartupManager
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceChangeConfig = 0x0002;
    private const uint ServiceNoChange = 0xFFFFFFFF;
    private const string ServicesRegistryPath = @"SYSTEM\CurrentControlSet\Services";
    private static readonly HashSet<string> ProtectedServiceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "BFE", "DcomLaunch", "EventLog", "MpsSvc", "PlugPlay", "RpcEptMapper", "RpcSs",
        "SamSs", "Schedule", "SecurityHealthService", "WdNisSvc", "WinDefend", "Winmgmt"
    };

    public static IReadOnlyList<StartupEntry> ReadEntries()
    {
        if (!OperatingSystem.IsWindows()) return Array.Empty<StartupEntry>();

        ServiceController[] services;
        try { services = ServiceController.GetServices(); }
        catch { return Array.Empty<StartupEntry>(); }

        var entries = new List<StartupEntry>();
        foreach (ServiceController service in services)
        {
            try
            {
                if (!TryRead(service.ServiceName, out ServiceStartupState? state) || state is null) continue;
                ServiceStartupAssessment assessment = AssessManagement(
                    state.Name, state.StartValue, state.ServiceType, state.ImagePath, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
                entries.Add(new StartupEntry(
                    $"service:{state.Name}",
                    state.DisplayName,
                    state.AccountName,
                    $"Serviço · {state.StartMode}",
                    state.StartValue != 4,
                    assessment.IsProtected)
                {
                    SourceType = StartupEntry.WindowsServiceSource,
                    ServiceName = state.Name,
                    ServiceStartMode = state.StartMode,
                    ServiceIsRunning = state.IsRunning,
                    ServiceManagementNote = assessment.Note,
                    Command = state.ImagePath,
                    CanManage = assessment.CanManage
                });
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                // A service can disappear or become inaccessible while the inventory is read.
            }
            finally { service.Dispose(); }
        }

        return entries.OrderBy(x => x.Enabled ? 0 : 1)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static ServiceStartupState? ReadService(string serviceName)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("A leitura do Service Control Manager requer Windows.");
        if (!IsValidServiceName(serviceName)) throw new ArgumentException("Nome de serviço inválido.", nameof(serviceName));
        return TryRead(serviceName, out ServiceStartupState? state) ? state : null;
    }

    public static void SetStartMode(string serviceName, string startMode)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("A alteração do Service Control Manager requer Windows.");
        if (!IsValidServiceName(serviceName)) throw new ArgumentException("Nome de serviço inválido.", nameof(serviceName));

        uint desiredStartValue = startMode switch
        {
            "Automatic" => 2u,
            "Manual" => 3u,
            "Disabled" => 4u,
            _ => throw new ArgumentException("Modo de inicialização não permitido.", nameof(startMode))
        };

        ServiceStartupState? current = ReadService(serviceName);
        if (current is null) throw new InvalidOperationException("O serviço selecionado não existe mais.");
        ServiceStartupAssessment assessment = AssessManagement(
            current.Name, current.StartValue, current.ServiceType, current.ImagePath, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        if (!assessment.CanManage) throw new InvalidOperationException(assessment.Note);

        ChangeStartModeWithScm(serviceName, desiredStartValue);

        ServiceStartupState? updated = ReadService(serviceName);
        if (updated is null || !string.Equals(updated.StartMode, startMode, StringComparison.Ordinal))
            throw new InvalidOperationException("O Windows não confirmou o novo modo de inicialização do serviço.");
    }

    public static ServiceStartupAssessment AssessManagement(
        string serviceName, int startValue, int serviceType, string? imagePath, string windowsDirectory)
    {
        if (!IsValidServiceName(serviceName))
            return new(false, true, "Nome de serviço inválido; alteração protegida.");
        if (ProtectedServiceNames.Contains(serviceName))
            return new(false, true, "Serviço essencial ou relacionado à segurança protegido pelo My Tali.");
        if (startValue is not (2 or 3 or 4))
            return new(false, true, "Tipo de inicialização do driver ou modo desconhecido; alteração bloqueada.");
        if ((serviceType & 0x30) is not (0x10 or 0x20))
            return new(false, true, "Este item não é um serviço comum de processo Win32; alteração bloqueada.");
        if (!TryResolveExecutablePath(imagePath, windowsDirectory, out string executablePath))
            return new(false, true, "Executável do serviço não pôde ser identificado com segurança.");
        if (IsUnderDirectory(executablePath, windowsDirectory))
            return new(false, true, "Serviço executado a partir da pasta do Windows; alteração bloqueada.");
        return new(true, false, "Serviço de terceiros identificado. A mudança afeta somente a próxima inicialização do serviço; ele não será parado nem iniciado agora.");
    }

    public static bool IsValidServiceName(string? serviceName) =>
        !string.IsNullOrWhiteSpace(serviceName) && serviceName.Length <= 128 &&
        serviceName.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    public static bool IsAlwaysProtectedServiceName(string serviceName) => ProtectedServiceNames.Contains(serviceName);

    public static string StartValueToMode(int startValue) => startValue switch
    {
        2 => "Automatic",
        3 => "Manual",
        4 => "Disabled",
        _ => "Unknown"
    };

    public static ServiceStartupRollbackDecision DecideRollback(int currentStart, int beforeStart, int expectedStart)
    {
        if ((beforeStart is not (2 or 3 or 4)) || (expectedStart is not (2 or 3 or 4)) || beforeStart == expectedStart)
            return ServiceStartupRollbackDecision.Conflict;
        if (currentStart == expectedStart) return ServiceStartupRollbackDecision.RestorePrevious;
        if (currentStart == beforeStart) return ServiceStartupRollbackDecision.AlreadyRestored;
        return ServiceStartupRollbackDecision.Conflict;
    }

    private static bool TryRead(string serviceName, out ServiceStartupState? state)
    {
        state = null;
        if (!OperatingSystem.IsWindows() || !IsValidServiceName(serviceName)) return false;

        using RegistryKey? key = Registry.LocalMachine.OpenSubKey($"{ServicesRegistryPath}\\{serviceName}", writable: false);
        if (key is null) return false;
        object? startObject = key.GetValue("Start");
        object? typeObject = key.GetValue("Type");
        if (startObject is null || typeObject is null) return false;
        int start = Convert.ToInt32(startObject, System.Globalization.CultureInfo.InvariantCulture);
        int type = Convert.ToInt32(typeObject, System.Globalization.CultureInfo.InvariantCulture);
        string mode = start switch { 2 => "Automatic", 3 => "Manual", 4 => "Disabled", 0 => "Boot", 1 => "System", _ => "Unknown" };
        string displayName;
        bool running;
        using (var controller = new ServiceController(serviceName))
        {
            displayName = controller.DisplayName;
            controller.Refresh();
            running = controller.Status == ServiceControllerStatus.Running;
        }
        state = new ServiceStartupState(
            serviceName,
            displayName,
            mode,
            start,
            type,
            key.GetValue("ImagePath", "", RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? string.Empty,
            key.GetValue("ObjectName", "LocalSystem")?.ToString() ?? "LocalSystem",
            running);
        return true;
    }

    private static void ChangeStartModeWithScm(string serviceName, uint startValue)
    {
        IntPtr manager = OpenSCManager(null, null, ScManagerConnect);
        if (manager == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Não foi possível abrir o Service Control Manager.");
        try
        {
            IntPtr service = OpenService(manager, serviceName, ServiceChangeConfig);
            if (service == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "O Service Control Manager recusou acesso para alterar este serviço.");
            try
            {
                if (!ChangeServiceConfig(service, ServiceNoChange, startValue, ServiceNoChange,
                        null, null, IntPtr.Zero, null, null, null, null))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "O Windows não aceitou o novo modo de inicialização.");
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "OpenSCManagerW", SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "OpenServiceW", SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr manager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "ChangeServiceConfigW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig(
        IntPtr service, uint serviceType, uint startType, uint errorControl, string? binaryPath,
        string? loadOrderGroup, IntPtr tagId, string? dependencies, string? serviceStartName,
        string? password, string? displayName);

    [DllImport("advapi32.dll", EntryPoint = "CloseServiceHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    private static bool TryResolveExecutablePath(string? imagePath, string windowsDirectory, out string executablePath)
    {
        executablePath = string.Empty;
        if (string.IsNullOrWhiteSpace(imagePath)) return false;
        string expanded = Environment.ExpandEnvironmentVariables(imagePath.Trim());
        string candidate;
        if (expanded.StartsWith('"'))
        {
            int endQuote = expanded.IndexOf('"', 1);
            if (endQuote <= 1) return false;
            candidate = expanded[1..endQuote];
        }
        else
        {
            int exeIndex = expanded.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIndex < 0) return false;
            candidate = expanded[..(exeIndex + 4)].Trim();
        }

        string normalizedWindows = Path.GetFullPath(windowsDirectory);
        if (candidate.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            candidate = Path.Combine(normalizedWindows, candidate[12..]);
        else if (candidate.StartsWith(@"\??\", StringComparison.OrdinalIgnoreCase))
            candidate = candidate[4..];
        try
        {
            executablePath = Path.GetFullPath(candidate);
            return Path.IsPathFullyQualified(executablePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool IsUnderDirectory(string path, string directory)
    {
        try
        {
            string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullPath = Path.GetFullPath(path);
            return fullPath.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch { return true; }
    }
}

public sealed record ServiceStartupState(
    string Name,
    string DisplayName,
    string StartMode,
    int StartValue,
    int ServiceType,
    string ImagePath,
    string AccountName,
    bool IsRunning);
