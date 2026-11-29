using Thalita.Broker;
using Xunit;

namespace Thalita.Tests;

public sealed class WindowsPowerPlanSettingsIntegrationTests
{
    [Fact]
    [Trait("Category", "Integration")]
    public void WindowsPowerApiReadsActiveSchemeAndUsbSelectiveSuspendWithoutMutation()
    {
        if (!OperatingSystem.IsWindows()) return;

        Guid scheme = WindowsPowerPlanSettings.GetActiveScheme();
        Assert.NotEqual(Guid.Empty, scheme);

        uint acIndex = WindowsPowerPlanSettings.ReadUsbSelectiveSuspendAcIndex(scheme);
        Assert.True(acIndex is 0 or 1, $"Índice USB inesperado: {acIndex}; nenhuma configuração foi alterada.");
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void InventoryPowerReaderReadsActiveUsbStateWithoutMutation()
    {
        if (!OperatingSystem.IsWindows()) return;

        int? acIndex = Thalita.WindowsIntegration.WindowsPowerPlanStateReader.TryReadUsbSelectiveSuspendAcIndex();

        Assert.NotNull(acIndex);
        Assert.InRange(acIndex.Value, 0, 1);
    }
}
