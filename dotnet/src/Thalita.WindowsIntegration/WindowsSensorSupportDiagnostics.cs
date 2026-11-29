using Microsoft.Win32;
using System.Security;
using System.Security.Principal;
using Thalita.Core;

namespace Thalita.WindowsIntegration;

/// <summary>Explains missing CPU temperature telemetry without changing privileges or installing drivers.</summary>
public static class WindowsSensorSupportDiagnostics
{
    private static readonly Lazy<bool> ApplicationElevated = new(DetectElevation);
    private static readonly Lazy<bool?> PawnIoInstalled = new(DetectPawnIoInstallation);

    public static string? DescribeCpuTemperature(HardwareSensorSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        bool temperatureAvailable = snapshot.Readings.Any(reading =>
            reading.HardwareType.Equals("Cpu", StringComparison.OrdinalIgnoreCase) &&
            reading.SensorType.Equals("Temperature", StringComparison.OrdinalIgnoreCase) &&
            reading.Value is double value && double.IsFinite(value));
        return CpuTemperatureDiagnosticPolicy.Describe(
            temperatureAvailable, ApplicationElevated.Value, PawnIoInstalled.Value);
    }

    private static bool DetectElevation()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool? DetectPawnIoInstallation()
    {
        if (!OperatingSystem.IsWindows()) return null;
        bool registryReadSucceeded = false;
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using RegistryKey? service = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
                if (service is not null) return true;

                using RegistryKey? uninstall = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstall is null)
                {
                    registryReadSucceeded = true;
                    continue;
                }

                foreach (string name in uninstall.GetSubKeyNames())
                {
                    using RegistryKey? entry = uninstall.OpenSubKey(name);
                    string? displayName = entry?.GetValue("DisplayName") as string;
                    if (name.Contains("PawnIO", StringComparison.OrdinalIgnoreCase) ||
                        displayName?.Contains("PawnIO", StringComparison.OrdinalIgnoreCase) == true)
                        return true;
                }

                registryReadSucceeded = true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException or ArgumentException)
            {
                // Continue with the other registry view; a failed view must not be treated as "not installed".
            }
        }

        return registryReadSucceeded ? false : null;
    }
}
