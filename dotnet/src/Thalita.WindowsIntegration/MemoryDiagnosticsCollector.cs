using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Thalita.Core;

namespace Thalita.WindowsIntegration;

/// <summary>Reads memory metrics on demand. A separate explicit action can request working-set trimming for selected processes.</summary>
public static class MemoryDiagnosticsCollector
{
    private const int DefaultProcessLimit = 12;
    private const uint ProcessSetQuota = 0x0100;
    private const uint ProcessQueryInformation = 0x0400;
    private static readonly HashSet<string> ProtectedTrimTargets = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass",
        "svchost", "dwm", "fontdrvhost", "memcompression", "memory compression", "explorer", "mytali", "projectthalita",
        "thalita.broker", "runtimebroker", "shellexperiencehost", "startmenuexperiencehost", "searchhost",
        "searchindexer", "applicationframehost", "audiodg", "securityhealthservice", "msmpeng", "wmiprvse"
    };

    [DllImport("kernel32.dll", EntryPoint = "GlobalMemoryStatusEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    [DllImport("psapi.dll", EntryPoint = "GetPerformanceInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPerformanceInfo(ref PerformanceInformation information, uint size);

    [DllImport("kernel32.dll", EntryPoint = "OpenProcess", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", EntryPoint = "GetProcessTimes", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(
        SafeProcessHandle process,
        out System.Runtime.InteropServices.ComTypes.FILETIME creationTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME exitTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME kernelTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME userTime);

    [DllImport("psapi.dll", EntryPoint = "EmptyWorkingSet", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(SafeProcessHandle process);

    public sealed record WorkingSetTrimResult(
        int ProcessId,
        string ProcessName,
        bool Success,
        long BeforeBytes,
        long AfterBytes,
        string Message);

    /// <summary>Allows only a process with a verified start time that is not My Tali or on the protected-process list.</summary>
    public static bool CanRequestWorkingSetTrim(ProcessMemoryUsage process) =>
        process.ProcessId > 0 &&
        process.CreationTimeFileTimeUtc.HasValue &&
        process.ProcessId != Environment.ProcessId &&
        !ProtectedTrimTargets.Contains(process.ProcessName);

    /// <summary>Asks Windows to trim selected processes' resident pages; it does not close them and can cause later page faults.</summary>
    public static IReadOnlyList<WorkingSetTrimResult> RequestWorkingSetTrim(IReadOnlyList<ProcessMemoryUsage> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("A redução de working set requer Windows.");
        if (targets.Count is < 1 or > DefaultProcessLimit)
            throw new ArgumentOutOfRangeException(nameof(targets), $"Selecione de 1 a {DefaultProcessLimit} processos.");

        using Process current = Process.GetCurrentProcess();
        int currentSessionId = current.SessionId;
        var results = new List<WorkingSetTrimResult>(targets.Count);
        foreach (ProcessMemoryUsage target in targets)
        {
            if (!CanRequestWorkingSetTrim(target))
            {
                results.Add(new WorkingSetTrimResult(target.ProcessId, target.ProcessName, false, 0, 0,
                    "Este processo é protegido ou não tem identificação suficiente para confirmar que continua sendo o mesmo."));
                continue;
            }

            try
            {
                using Process process = Process.GetProcessById(target.ProcessId);
                if (process.SessionId != currentSessionId ||
                    !process.ProcessName.Equals(target.ProcessName, StringComparison.OrdinalIgnoreCase) ||
                    process.StartTime.ToUniversalTime().ToFileTimeUtc() != target.CreationTimeFileTimeUtc)
                {
                    results.Add(new WorkingSetTrimResult(target.ProcessId, target.ProcessName, false, 0, 0,
                        "O processo mudou desde a leitura; atualize a lista antes de tentar novamente."));
                    continue;
                }

                using SafeProcessHandle handle = OpenProcess(ProcessSetQuota | ProcessQueryInformation, false, target.ProcessId);
                if (handle.IsInvalid)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "O Windows não autorizou o acesso a este processo.");
                if (!GetProcessTimes(handle, out var creationTime, out _, out _, out _))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Não foi possível confirmar a identidade do processo.");
                long openedCreationTime = ((long)(uint)creationTime.dwHighDateTime << 32) | (uint)creationTime.dwLowDateTime;
                if (openedCreationTime != target.CreationTimeFileTimeUtc)
                {
                    results.Add(new WorkingSetTrimResult(target.ProcessId, target.ProcessName, false, 0, 0,
                        "O identificador do processo foi reutilizado; nada foi alterado."));
                    continue;
                }

                long before = process.WorkingSet64;
                if (!EmptyWorkingSet(handle))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "O Windows não concluiu a solicitação de redução de memória.");
                process.Refresh();
                long after = process.WorkingSet64;
                results.Add(new WorkingSetTrimResult(target.ProcessId, target.ProcessName, true, before, after,
                    "Solicitação concluída. O processo pode voltar a usar memória quando precisar dela."));
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
            {
                results.Add(new WorkingSetTrimResult(target.ProcessId, target.ProcessName, false, 0, 0,
                    $"Não foi possível reduzir o conjunto de memória ({ex.GetType().Name})."));
            }
        }
        return results;
    }

    public static MemorySnapshot Collect(int processLimit = DefaultProcessLimit)
    {
        if (processLimit is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(processLimit), "O limite deve estar entre 1 e 100 processos.");

        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "O Windows não informou o estado atual da memória física.");

        var performance = new PerformanceInformation { Size = (uint)Marshal.SizeOf<PerformanceInformation>() };
        if (!GetPerformanceInfo(ref performance, performance.Size))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "O Windows não informou os dados atuais de memória comprometida.");

        ulong pageSize = performance.PageSize.ToUInt64();
        if (pageSize == 0)
            throw new InvalidDataException("O Windows retornou um tamanho de página inválido para a memória.");
        var processRead = ReadProcesses(processLimit);
        return new MemorySnapshot(
            DateTimeOffset.UtcNow,
            status.TotalPhysicalBytes,
            status.AvailablePhysicalBytes,
            MultiplyPages(performance.CommitTotal, pageSize),
            MultiplyPages(performance.CommitLimit, pageSize),
            MultiplyPages(performance.SystemCache, pageSize),
            status.MemoryLoadPercent,
            performance.ProcessCount,
            processRead.Processes,
            processRead.Unreadable,
            processRead.Available);
    }

    private static (IReadOnlyList<ProcessMemoryUsage> Processes, int Unreadable, bool Available) ReadProcesses(int limit)
    {
        Process[] processes;
        int currentSessionId;
        try { processes = Process.GetProcesses(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            return (Array.Empty<ProcessMemoryUsage>(), 0, false);
        }

        try
        {
            using Process currentProcess = Process.GetCurrentProcess();
            currentSessionId = currentProcess.SessionId;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            foreach (Process process in processes) process.Dispose();
            return (Array.Empty<ProcessMemoryUsage>(), 0, false);
        }

        var entries = new List<ProcessMemoryUsage>(processes.Length);
        int unreadable = 0;
        foreach (Process process in processes)
        {
            try
            {
                int processId = process.Id;
                if (processId <= 0) continue; // Exclude the Windows Idle pseudo-process.
                if (process.SessionId != currentSessionId) continue;
                long? creationTimeFileTimeUtc = null;
                try { creationTimeFileTimeUtc = process.StartTime.ToUniversalTime().ToFileTimeUtc(); }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException) { }
                entries.Add(new ProcessMemoryUsage(
                    processId,
                    process.ProcessName,
                    Math.Max(0, process.WorkingSet64),
                    Math.Max(0, process.PrivateMemorySize64))
                {
                    CreationTimeFileTimeUtc = creationTimeFileTimeUtc
                });
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
            {
                unreadable++;
            }
            finally
            {
                process.Dispose();
            }
        }

        return (entries.OrderByDescending(p => p.WorkingSetBytes).Take(limit).ToArray(), unreadable, true);
    }

    private static ulong MultiplyPages(UIntPtr pages, ulong pageSize)
    {
        ulong count = pages.ToUInt64();
        return count > ulong.MaxValue / Math.Max(pageSize, 1) ? ulong.MaxValue : count * pageSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoadPercent;
        public ulong TotalPhysicalBytes;
        public ulong AvailablePhysicalBytes;
        public ulong TotalPageFileBytes;
        public ulong AvailablePageFileBytes;
        public ulong TotalVirtualBytes;
        public ulong AvailableVirtualBytes;
        public ulong AvailableExtendedVirtualBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInformation
    {
        public uint Size;
        public UIntPtr CommitTotal;
        public UIntPtr CommitLimit;
        public UIntPtr CommitPeak;
        public UIntPtr PhysicalTotal;
        public UIntPtr PhysicalAvailable;
        public UIntPtr SystemCache;
        public UIntPtr KernelTotal;
        public UIntPtr KernelPaged;
        public UIntPtr KernelNonpaged;
        public UIntPtr PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }
}
