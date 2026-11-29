using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class WindowsServiceStartupManagerTests
{
    [Fact]
    public void AllowsOnlyExternalWin32ServicesWithKnownStartModes()
    {
        ServiceStartupAssessment result = WindowsServiceStartupManager.AssessManagement(
            "VendorAgent", 2, 0x10, @"C:\Program Files\Vendor\Agent\agent.exe --service", @"C:\Windows");

        Assert.True(result.CanManage);
        Assert.False(result.IsProtected);
        Assert.Contains("não será parado", result.Note, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("WinDefend", 2, 0x20, @"C:\Program Files\Defender\service.exe", @"C:\Windows")]
    [InlineData("VendorDriver", 1, 1, @"C:\Drivers\vendor.sys", @"C:\Windows")]
    [InlineData("VendorAgent", 2, 0x10, @"C:\Windows\System32\svchost.exe -k netsvcs", @"C:\Windows")]
    [InlineData("Bad/Name", 2, 0x10, @"C:\Program Files\Vendor\Agent.exe", @"C:\Windows")]
    public void ProtectsEssentialDriverSystemAndInvalidServiceRecords(string name, int start, int type, string image, string windows)
    {
        ServiceStartupAssessment result = WindowsServiceStartupManager.AssessManagement(name, start, type, image, windows);

        Assert.False(result.CanManage);
        Assert.True(result.IsProtected);
        Assert.NotEmpty(result.Note);
    }

    [Fact]
    public void MissingOrUnparseableImagePathRemainsProtected()
    {
        ServiceStartupAssessment missing = WindowsServiceStartupManager.AssessManagement(
            "VendorAgent", 2, 0x10, null, @"C:\Windows");
        ServiceStartupAssessment unparseable = WindowsServiceStartupManager.AssessManagement(
            "VendorAgent", 2, 0x10, "vendor-agent", @"C:\Windows");

        Assert.False(missing.CanManage);
        Assert.False(unparseable.CanManage);
    }

    [Fact]
    public void RollbackRestoresOnlyIfStartupModeStillMatchesTheRecordedResult()
    {
        Assert.Equal(ServiceStartupRollbackDecision.RestorePrevious,
            WindowsServiceStartupManager.DecideRollback(currentStart: 4, beforeStart: 2, expectedStart: 4));
        Assert.Equal(ServiceStartupRollbackDecision.AlreadyRestored,
            WindowsServiceStartupManager.DecideRollback(currentStart: 2, beforeStart: 2, expectedStart: 4));
        Assert.Equal(ServiceStartupRollbackDecision.Conflict,
            WindowsServiceStartupManager.DecideRollback(currentStart: 3, beforeStart: 2, expectedStart: 4));
        Assert.Equal(ServiceStartupRollbackDecision.Conflict,
            WindowsServiceStartupManager.DecideRollback(currentStart: 4, beforeStart: 1, expectedStart: 4));
    }
}
