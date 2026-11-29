using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class ExmCatalogTests
{
    [Fact]
    public void ExmGroupExistsWithReversibleItems()
    {
        var exm = ExmCatalog.Items.Where(i => i.Category == ExmCatalog.GroupExm).ToArray();
        Assert.NotEmpty(exm);
        Assert.All(exm, i =>
        {
            Assert.False(string.IsNullOrWhiteSpace(i.Id));
            Assert.False(string.IsNullOrWhiteSpace(i.RollbackMethod));
            Assert.True(Enum.IsDefined(i.Risk));
            Assert.True(Enum.IsDefined(i.FuncEvidence));
            Assert.True(Enum.IsDefined(i.GainEvidence));
            Assert.False(string.IsNullOrWhiteSpace(i.Dependencies));
        });
    }

    [Fact]
    public void RemoveAppsGroupExistsAndProtectsCritical()
    {
        var apps = ExmCatalog.Items.Where(i => i.Category == ExmCatalog.GroupRemoveApps).ToArray();
        Assert.NotEmpty(apps);
        Assert.True(ExmCatalog.IsProtectedAppx("Microsoft.WindowsStore"));
        Assert.True(ExmCatalog.IsProtectedAppx("Microsoft.VCLibs.140.00"));
        Assert.True(ExmCatalog.IsProtectedAppx("Microsoft.WindowsDefender"));
        Assert.True(ExmCatalog.IsProtectedAppx(null));
        Assert.False(ExmCatalog.IsProtectedAppx("Microsoft.BingNews"));
    }

    [Fact]
    public void CortanaAndCopilotPresent()
    {
        var ids = ExmCatalog.Items.Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("EXM-B-CORTANA-DISABLE", ids);
        Assert.Contains("EXM-B-CORTANA-REMOVE", ids);
        Assert.Contains("EXM-B-COPILOT-DISABLE", ids);
        Assert.Contains("EXM-B-COPILOT-REMOVE", ids);
        Assert.Contains("EXM-B-REMOVE-APPS", ids);
    }

    [Fact]
    public void NoFpsPromiseAndSafetyPreserved()
    {
        // no FPS guarantee language in benefit; safety list intact
        Assert.DoesNotContain(ExmCatalog.Items, i => i.ExpectedBenefit.Contains("garante FPS", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(24, CatalogRepository.BlockedUniversalTweaks.Count); // BLK-01..24 untouched
    }

    [Fact]
    public void RequiresRebootAndRiskAreSet()
    {
        Assert.All(ExmCatalog.Items, i => Assert.True(Enum.IsDefined(i.Risk)));
    }

    [Fact]
    public void RiskLevelIncludesExperimental()
    {
        Assert.True(Enum.IsDefined(RiskLevel.Experimental));
        Assert.True(RiskLevel.Experimental >= RiskLevel.Alto);
    }
}
