using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Thalita.Core;

/// <summary>
/// Removes the current directory and PATH from the process DLL search order.
/// Call before loading optional/native components.
/// </summary>
public static class NativeDllSearchPolicy
{
    public const uint LoadLibrarySearchDefaultDirs = 0x00001000;

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDefaultDllDirectories(uint directoryFlags);

    public static void ApplyOrThrow()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("A política de busca de DLLs do My Tali requer Windows.");

        if (!TryApply(SetDefaultDllDirectories, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "O Windows recusou SetDefaultDllDirectories.");
    }

    /// <summary>Seam for deterministic policy tests; production passes the Win32 API.</summary>
    public static bool TryApply(Func<uint, bool> setDefaultDllDirectories, out uint requestedFlags)
    {
        ArgumentNullException.ThrowIfNull(setDefaultDllDirectories);
        requestedFlags = LoadLibrarySearchDefaultDirs;
        return setDefaultDllDirectories(requestedFlags);
    }
}
