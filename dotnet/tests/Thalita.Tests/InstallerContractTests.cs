using Xunit;

namespace Thalita.Tests;

public sealed class InstallerContractTests
{
    [Fact]
    public void InstallerPreservesUpgradeIdentityAndUsesPerMachineTarget()
    {
        string source = ReadInstaller();

        Assert.Contains("AppId={{8D6B4A1E-301F-49D2-9B61-7C3042C5E931}", source, StringComparison.Ordinal);
        Assert.Contains("DefaultDirName={autopf}\\My Tali", source, StringComparison.Ordinal);
        Assert.Contains("UsePreviousAppDir=yes", source, StringComparison.Ordinal);
        Assert.Contains("PrivilegesRequired=admin", source, StringComparison.Ordinal);
        Assert.Contains("MinVersion=10.0.22000", source, StringComparison.Ordinal);
        Assert.Contains("ArchitecturesAllowed=x64compatible", source, StringComparison.Ordinal);
        Assert.Contains("CloseApplications=yes", source, StringComparison.Ordinal);
        Assert.Contains("ProjectThalita", source, StringComparison.Ordinal);
    }

    [Fact]
    public void InstallerRefusesArm64AndDowngradesFailClosed()
    {
        string source = ReadInstaller();

        Assert.Contains("if IsArm64 then", source, StringComparison.Ordinal);
        Assert.Contains("Windows ARM64 não é suportado", source, StringComparison.Ordinal);
        Assert.Contains("RegQueryStringValue(HKLM64", source, StringComparison.Ordinal);
        Assert.Contains("StrToVersion(ExistingVersionText, ExistingVersion)", source, StringComparison.Ordinal);
        Assert.Contains("StrToVersion('{#MyAppVersion}', NewVersion)", source, StringComparison.Ordinal);
        Assert.Contains("ComparePackedVersion(NewVersion, ExistingVersion) < 0", source, StringComparison.Ordinal);
        Assert.Contains("a instalação foi cancelada", source, StringComparison.Ordinal);
    }

    [Fact]
    public void UninstallerKeepsProtectedDataUnlessUserExplicitlyConfirms()
    {
        string source = ReadInstaller();
        int uninstallCode = source.IndexOf("procedure CurUninstallStepChanged", StringComparison.Ordinal);
        Assert.True(uninstallCode >= 0, "Uninstall confirmation handler is missing.");

        string uninstallSection = source[uninstallCode..];
        int confirmation = uninstallSection.IndexOf("MB_YESNO or MB_DEFBUTTON2", StringComparison.Ordinal);
        int explicitYes = uninstallSection.IndexOf("= IDYES", StringComparison.Ordinal);
        int delete = uninstallSection.IndexOf("DelTree(SharedDataPath, True, True, True)", StringComparison.Ordinal);

        Assert.True(confirmation >= 0 && explicitYes > confirmation && delete > explicitYes,
            "Protected shared app data must only be deleted after an explicit Yes; No is the default.");
        Assert.Contains("diário de alterações, cópias de reversão, quarentena e relatórios", uninstallSection, StringComparison.Ordinal);
        Assert.Contains("and not UninstallSilent", uninstallSection, StringComparison.Ordinal);
        Assert.DoesNotContain("[UninstallDelete]", source, StringComparison.Ordinal);
    }

    private static string ReadInstaller()
    {
        string? configuredRoot = Environment.GetEnvironmentVariable("THALITA_REPO_ROOT");
        if (!string.IsNullOrWhiteSpace(configuredRoot))
        {
            string configuredPath = Path.Combine(configuredRoot, "installer", "ThalitaSetup.iss");
            if (File.Exists(configuredPath)) return File.ReadAllText(configuredPath);
        }

        for (DirectoryInfo? current = new(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            string candidate = Path.Combine(current.FullName, "installer", "ThalitaSetup.iss");
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }

        throw new FileNotFoundException("ThalitaSetup.iss was not found above the test output directory.");
    }
}
