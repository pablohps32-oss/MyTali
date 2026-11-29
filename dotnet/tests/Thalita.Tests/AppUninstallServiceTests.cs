using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class AppUninstallServiceTests
{
    [Fact]
    public void FindUninstallerReturnsNotFoundGracefully()
    {
        var info = AppUninstallService.FindUninstaller(@"C:\definitely\not\an\install");
        Assert.False(info.Found);
        Assert.Null(info.UninstallerPath);
        Assert.False(string.IsNullOrWhiteSpace(info.Detail));
    }

    [Fact]
    public void ArgumentsSilentNoRestartNoDataFlag()
    {
        string args = AppUninstallService.BuildArguments(new UninstallOptions(RemoveUserData: true, RemoveMachineData: true, Silent: true));
        Assert.Contains("/NORESTART", args);
        Assert.Contains("/VERYSILENT", args);
        // data removal is never a hidden silent flag
        Assert.DoesNotContain("data", args, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DataPathsAreProjectThalitaFolders()
    {
        var (user, machine) = AppUninstallService.DataPaths();
        Assert.EndsWith("ProjectThalita", user);
        Assert.EndsWith("ProjectThalita", machine);
    }

    [Fact]
    public void UserDataNeverSilentlyDeletedList()
    {
        Assert.Contains(@"%LOCALAPPDATA%\ProjectThalita", AppUninstallService.NeverSilentlyDelete);
        Assert.Contains(@"%PROGRAMDATA%\ProjectThalita", AppUninstallService.NeverSilentlyDelete);
    }

    [Fact]
    public void InnoAppIdMatchesInstaller()
        => Assert.Equal("8D6B4A1E-301F-49D2-9B61-7C3042C5E931", AppUninstallService.InnoAppId);
}
