using System.Management;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class DefenderQuickScanIntegrationTests
{
    [Fact]
    [Trait("Category", "Integration")]
    public void DefenderProviderExposesFixedQuickScanMethodWithoutExecutingIt()
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            var scope = new ManagementScope(DefenderQuickScanContract.NamespacePath);
            scope.Connect();
            using var scanClass = new ManagementClass(scope, new ManagementPath(DefenderQuickScanContract.ClassName), null);
            using ManagementBaseObject? input = scanClass.GetMethodParameters(DefenderQuickScanContract.MethodName);

            Assert.NotNull(input);
            Assert.Contains("ScanType", input.Properties.Cast<PropertyData>().Select(property => property.Name));
            Assert.Contains("ScanPath", input.Properties.Cast<PropertyData>().Select(property => property.Name));
        }
        catch (UnauthorizedAccessException)
        {
            Assert.Skip("O provedor WMI do Defender negou leitura para esta conta; a integração exige permissão local.");
        }
    }
}
