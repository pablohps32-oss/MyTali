namespace Thalita.WindowsIntegration;

/// <summary>Fixed WMI contract for requesting a Defender quick scan; no UI text is accepted.</summary>
public static class DefenderQuickScanContract
{
    public const string NamespacePath = @"\\.\root\Microsoft\Windows\Defender";
    public const string ClassName = "MSFT_MpScan";
    public const string MethodName = "Start";
    public const byte QuickScanType = 1;
    public const string QuickScanPath = "";

    public static bool IsAccepted(uint? returnValue) => returnValue == 0;
}
