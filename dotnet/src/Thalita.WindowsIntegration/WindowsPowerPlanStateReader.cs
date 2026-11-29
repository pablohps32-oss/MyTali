using System.Runtime.InteropServices;

namespace Thalita.WindowsIntegration;

/// <summary>Read-only power-plan state used by inventory screens; it never writes a setting.</summary>
public static class WindowsPowerPlanStateReader
{
    private static readonly Guid UsbSubgroup = new("2a737441-1930-4402-8d77-b2bebba308a3");
    private static readonly Guid UsbSelectiveSuspendSetting = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");

    public static int? TryReadUsbSelectiveSuspendAcIndex()
    {
        if (!OperatingSystem.IsWindows()) return null;

        IntPtr schemePointer = IntPtr.Zero;
        try
        {
            uint result = PowerGetActiveScheme(IntPtr.Zero, out schemePointer);
            if (result != 0 || schemePointer == IntPtr.Zero) return null;

            Guid scheme = Marshal.PtrToStructure<Guid>(schemePointer);
            if (scheme == Guid.Empty) return null;

            Guid subgroup = UsbSubgroup;
            Guid setting = UsbSelectiveSuspendSetting;
            result = PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out uint index);
            return result == 0 && index <= int.MaxValue ? (int)index : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (schemePointer != IntPtr.Zero) _ = LocalFree(schemePointer);
        }
    }

    [DllImport("PowrProf.dll", ExactSpelling = true)]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("PowrProf.dll", ExactSpelling = true)]
    private static extern uint PowerReadACValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        out uint acValueIndex);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}
