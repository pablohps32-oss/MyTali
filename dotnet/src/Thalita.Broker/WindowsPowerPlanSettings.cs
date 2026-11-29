using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Thalita.Broker;

/// <summary>
/// Uses the Windows power-management API for the Broker's narrowly allowlisted power-setting operations.
/// This avoids depending on localized powercfg output and keeps argument construction out of the privileged path.
/// </summary>
internal static class WindowsPowerPlanSettings
{
    private static readonly Guid UsbSubgroup = new("2a737441-1930-4402-8d77-b2bebba308a3");
    private static readonly Guid UsbSelectiveSuspendSetting = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");

    internal static Guid GetActiveScheme()
    {
        uint result = PowerGetActiveScheme(IntPtr.Zero, out IntPtr schemePointer);
        CheckResult(nameof(PowerGetActiveScheme), result);
        if (schemePointer == IntPtr.Zero)
            throw new InvalidDataException("O Windows não retornou o GUID do plano de energia ativo.");

        try
        {
            Guid scheme = Marshal.PtrToStructure<Guid>(schemePointer);
            return scheme == Guid.Empty
                ? throw new InvalidDataException("O Windows retornou um GUID vazio para o plano de energia ativo.")
                : scheme;
        }
        finally
        {
            _ = LocalFree(schemePointer);
        }
    }

    internal static uint ReadUsbSelectiveSuspendAcIndex(Guid scheme)
    {
        Guid subgroup = UsbSubgroup;
        Guid setting = UsbSelectiveSuspendSetting;
        uint result = PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out uint index);
        CheckResult(nameof(PowerReadACValueIndex), result);
        return index;
    }

    internal static void WriteUsbSelectiveSuspendAcIndex(Guid scheme, uint index)
    {
        if (index is not (0 or 1))
            throw new ArgumentOutOfRangeException(nameof(index), "O índice USB aceito é 0 (desligado) ou 1 (ligado).");

        Guid subgroup = UsbSubgroup;
        Guid setting = UsbSelectiveSuspendSetting;
        uint result = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, index);
        CheckResult(nameof(PowerWriteACValueIndex), result);
    }

    internal static void ActivateScheme(Guid scheme)
    {
        uint result = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        CheckResult(nameof(PowerSetActiveScheme), result);
    }

    private static void CheckResult(string api, uint result)
    {
        if (result != 0)
            throw new Win32Exception(unchecked((int)result), $"{api} falhou (código Win32 {result}).");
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

    [DllImport("PowrProf.dll", ExactSpelling = true)]
    private static extern uint PowerWriteACValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupOfPowerSettingsGuid,
        ref Guid powerSettingGuid,
        uint acValueIndex);

    [DllImport("PowrProf.dll", ExactSpelling = true)]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}
