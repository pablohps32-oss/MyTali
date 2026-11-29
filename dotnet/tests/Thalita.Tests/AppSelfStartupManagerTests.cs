using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class AppSelfStartupManagerTests
{
    [Theory]
    [InlineData(AppStartupMechanism.HkcuRun, AppStartupScope.CurrentUser, false)]
    [InlineData(AppStartupMechanism.HklmRun, AppStartupScope.CurrentUser, true)]
    [InlineData(AppStartupMechanism.HkcuRun, AppStartupScope.AllUsers, true)]
    [InlineData(AppStartupMechanism.CommonStartupFolder, AppStartupScope.AllUsers, true)]
    [InlineData(AppStartupMechanism.ScheduledTask, AppStartupScope.CurrentUser, true)]
    public void MachineWideRequiresElevation_NoSilentElevation(AppStartupMechanism m, AppStartupScope s, bool expected)
        => Assert.Equal(expected, AppSelfStartupManager.RequiresElevation(m, s));

    [Fact]
    public void CommandIsQuotedPath()
        => Assert.Equal("\"C:\\Apps\\MyTali.exe\"", AppSelfStartupManager.BuildCommand(" C:\\Apps\\MyTali.exe "));

    [Fact]
    public void ConflictDetectedForForeignExistingValue()
    {
        string ours = AppSelfStartupManager.BuildCommand(@"C:\Apps\MyTali.exe");
        Assert.True(AppSelfStartupManager.IsConflict(@"C:\Other\thing.exe", ours));
        Assert.False(AppSelfStartupManager.IsConflict(ours, ours));
        Assert.False(AppSelfStartupManager.IsConflict(null, ours));
    }

    [Fact]
    public void MachineWideSetEnabledRefusesWithoutElevation()
    {
        var result = AppSelfStartupManager.SetEnabled(true, @"C:\Apps\MyTali.exe",
            AppStartupScope.AllUsers, AppStartupMechanism.HklmRun);
        Assert.False(result.Success);
        Assert.Contains("admin", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InvalidExecutableRejected()
    {
        var result = AppSelfStartupManager.SetEnabled(true, "  ");
        Assert.False(result.Success);
    }
}
