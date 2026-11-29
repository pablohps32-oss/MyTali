using System.Runtime.InteropServices;
using Microsoft.Win32;
using Thalita.Core;

namespace Thalita.WindowsIntegration;

/// <summary>Collects one row per active HMONITOR and enriches it with EDID data when available.</summary>
public static class WindowsMonitorCollector
{
    private const int EnumCurrentSettings = -1;
    private const uint DisplayDeviceAttachedToDesktop = 0x00000001;
    private const uint DisplayDeviceMirroringDriver = 0x00000008;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public uint Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public uint Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public short SpecVersion, DriverVersion, Size, DriverExtra;
        public int Fields;
        public int PositionX, PositionY, DisplayOrientation, DisplayFixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public short LogPixels;
        public int BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
        public int ICMMethod, ICMIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref Rect rect, IntPtr data);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumDisplayDevices(string? device, uint deviceNumber, ref DisplayDevice displayDevice, uint flags);

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumDisplaySettingsEx(string? deviceName, int modeNum, ref DevMode devMode, uint flags);

    public static IReadOnlyList<MonitorInfo> Collect()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var monitors = new List<MonitorInfo>();
        MonitorEnumProc callback = (IntPtr handle, IntPtr _, ref Rect bounds, IntPtr __) =>
        {
            try
            {
                var info = new MonitorInfoEx { Size = (uint)Marshal.SizeOf<MonitorInfoEx>(), DeviceName = string.Empty };
                if (!GetMonitorInfo(handle, ref info) || string.IsNullOrWhiteSpace(info.DeviceName)) return true;
                if (IsMirroringAdapter(info.DeviceName)) return true;

                var mode = new DevMode { Size = (short)Marshal.SizeOf<DevMode>(), DeviceName = string.Empty, FormName = string.Empty };
                bool hasMode = EnumDisplaySettingsEx(info.DeviceName, EnumCurrentSettings, ref mode, 0);
                int width = hasMode && mode.PelsWidth > 0 ? mode.PelsWidth : Math.Max(0, bounds.Right - bounds.Left);
                int height = hasMode && mode.PelsHeight > 0 ? mode.PelsHeight : Math.Max(0, bounds.Bottom - bounds.Top);

                var device = FindMonitorDevice(info.DeviceName);
                var identity = device is null ? null : ReadEdidIdentity(device.Value.DeviceId);
                string fallback = string.IsNullOrWhiteSpace(device?.DeviceString) ? info.DeviceName : device.Value.DeviceString.Trim();
                string name = identity?.DisplayName ?? fallback;
                string manufacturer = identity?.Manufacturer ?? "Indisponível";
                string serial = identity?.Serial ?? "Indisponível";
                int? activeHz = hasMode && mode.DisplayFrequency > 1 ? mode.DisplayFrequency : null;

                monitors.Add(new MonitorInfo(
                    manufacturer,
                    name,
                    serial,
                    width > 0 && height > 0 ? $"{width}x{height}" : "Indisponível",
                    activeHz,
                    "Indisponível",
                    "Indisponível",
                    "Indisponível",
                    "Indisponível",
                    identity is not null));
            }
            catch
            {
                // One inaccessible or disconnected monitor must not hide the remaining displays.
            }
            return true;
        };

        try
        {
            if (!EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero)) return [];
        }
        catch { return []; }
        return monitors;
    }

    private static (string DeviceId, string DeviceString)? FindMonitorDevice(string adapterName)
    {
        (string DeviceId, string DeviceString)? match = null;
        for (uint i = 0; i < 32; i++)
        {
            var device = new DisplayDevice { Size = (uint)Marshal.SizeOf<DisplayDevice>(), DeviceName = string.Empty, DeviceString = string.Empty, DeviceId = string.Empty, DeviceKey = string.Empty };
            if (!EnumDisplayDevices(adapterName, i, ref device, 0)) break;
            if ((device.StateFlags & DisplayDeviceMirroringDriver) != 0) continue;
            if ((device.StateFlags & DisplayDeviceAttachedToDesktop) == 0) continue;
            // GetMonitorInfo identifies the display adapter but not a specific target
            // when an adapter drives multiple active monitors. In that case avoid
            // assigning one monitor's EDID/serial to another monitor by guesswork.
            if (match is not null) return null;
            match = (device.DeviceId ?? string.Empty, device.DeviceString ?? string.Empty);
        }
        return match;
    }

    private static bool IsMirroringAdapter(string adapterName)
    {
        for (uint i = 0; i < 32; i++)
        {
            var adapter = new DisplayDevice { Size = (uint)Marshal.SizeOf<DisplayDevice>(), DeviceName = string.Empty, DeviceString = string.Empty, DeviceId = string.Empty, DeviceKey = string.Empty };
            if (!EnumDisplayDevices(null, i, ref adapter, 0)) break;
            if (adapter.DeviceName.Equals(adapterName, StringComparison.OrdinalIgnoreCase))
                return (adapter.StateFlags & DisplayDeviceMirroringDriver) != 0;
        }
        return false;
    }

    private static MonitorEdidIdentity? ReadEdidIdentity(string deviceId)
    {
        // Use only the exact PnP instance. The hardware ID alone can match several
        // identical monitors with different serial numbers; never choose the first EDID.
        if (!MonitorEdidParser.TryParseMonitorInstanceId(deviceId, out string hardwareId, out string instanceId)) return null;
        try
        {
            using RegistryKey? parameters = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{hardwareId}\{instanceId}\Device Parameters", writable: false);
            if (parameters?.GetValue("EDID") is byte[] edid) return MonitorEdidParser.Parse(edid);
        }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        catch (IOException) { }
        return null;
    }
}
