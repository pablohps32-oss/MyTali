using System.Runtime.InteropServices;

namespace Thalita.WindowsIntegration;

public sealed record LiveSystemMetrics(
    DateTimeOffset CapturedAtUtc,
    double? CpuBusyPercent,
    ulong? TotalPhysicalBytes,
    ulong? AvailablePhysicalBytes,
    double? PhysicalMemoryUsedPercent);

/// <summary>Reads lightweight system-wide CPU and physical-memory counters from Windows.</summary>
public sealed class WindowsPerformanceMetricsCollector
{
    private ulong? _previousIdle;
    private ulong? _previousKernel;
    private ulong? _previousUser;

    public LiveSystemMetrics Read()
    {
        double? cpuBusyPercent = null;
        if (GetSystemTimes(out NativeFileTime idle, out NativeFileTime kernel, out NativeFileTime user))
        {
            ulong currentIdle = idle.ToUInt64();
            ulong currentKernel = kernel.ToUInt64();
            ulong currentUser = user.ToUInt64();
            if (_previousIdle is ulong oldIdle && _previousKernel is ulong oldKernel && _previousUser is ulong oldUser &&
                currentIdle >= oldIdle && currentKernel >= oldKernel && currentUser >= oldUser)
            {
                cpuBusyPercent = CalculateCpuBusyPercent(
                    currentIdle - oldIdle,
                    currentKernel - oldKernel,
                    currentUser - oldUser);
            }
            _previousIdle = currentIdle;
            _previousKernel = currentKernel;
            _previousUser = currentUser;
        }

        var memory = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref memory) || memory.TotalPhysicalBytes == 0 || memory.AvailablePhysicalBytes > memory.TotalPhysicalBytes)
            return new LiveSystemMetrics(DateTimeOffset.UtcNow, cpuBusyPercent, null, null, null);

        return new LiveSystemMetrics(
            DateTimeOffset.UtcNow,
            cpuBusyPercent,
            memory.TotalPhysicalBytes,
            memory.AvailablePhysicalBytes,
            CalculatePhysicalMemoryUsedPercent(memory.TotalPhysicalBytes, memory.AvailablePhysicalBytes));
    }

    public static double? CalculateCpuBusyPercent(ulong idleDelta, ulong kernelDelta, ulong userDelta)
    {
        double total = (double)kernelDelta + userDelta;
        if (!double.IsFinite(total) || total <= 0 || idleDelta > total) return null;
        double busy = total - idleDelta;
        return Math.Clamp(busy * 100d / total, 0d, 100d);
    }

    public static double? CalculatePhysicalMemoryUsedPercent(ulong totalBytes, ulong availableBytes)
    {
        if (totalBytes == 0 || availableBytes > totalBytes) return null;
        return Math.Clamp((totalBytes - availableBytes) * 100d / totalBytes, 0d, 100d);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFileTime
    {
        public uint LowDateTime;
        public uint HighDateTime;
        public readonly ulong ToUInt64() => ((ulong)HighDateTime << 32) | LowDateTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysicalBytes;
        public ulong AvailablePhysicalBytes;
        public ulong TotalPageFileBytes;
        public ulong AvailablePageFileBytes;
        public ulong TotalVirtualBytes;
        public ulong AvailableVirtualBytes;
        public ulong AvailableExtendedVirtualBytes;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out NativeFileTime idleTime, out NativeFileTime kernelTime, out NativeFileTime userTime);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
