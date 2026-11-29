namespace Thalita.WindowsIntegration;

/// <summary>Recognizes Windows device notifications that should refresh the hardware inventory.</summary>
public static class HardwareDeviceChangePolicy
{
    private const int WmDeviceChange = 0x0219;
    private const long DbtDevNodesChanged = 0x0007;
    private const long DbtDeviceArrival = 0x8000;
    private const long DbtDeviceRemoveComplete = 0x8004;

    public static bool ShouldRefreshHardware(int message, long eventCode) =>
        message == WmDeviceChange && eventCode is DbtDevNodesChanged or DbtDeviceArrival or DbtDeviceRemoveComplete;
}
