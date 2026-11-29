using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class WindowsMonitorCollectorTests
{
    [Fact]
    public void CollectionNeverReturnsInventedVrrHdrOrConnectionState()
    {
        IReadOnlyList<Thalita.Core.MonitorInfo> monitors = WindowsMonitorCollector.Collect();

        if (Environment.UserInteractive) Assert.NotEmpty(monitors);

        Assert.All(monitors, monitor =>
        {
            Assert.NotEqual("Display", monitor.Manufacturer);
            Assert.NotEqual("Ativo no Windows", monitor.ConnectionType);
            Assert.NotEqual("Consultar painel GPU", monitor.VrrDeclared);
            Assert.NotEqual("Depende de janela VRR", monitor.VrrActive);
            Assert.NotEqual("Consultar Windows HDR", monitor.HdrState);
            Assert.Equal("Indisponível", monitor.ConnectionType);
            Assert.Equal("Indisponível", monitor.VrrDeclared);
            Assert.Equal("Indisponível", monitor.VrrActive);
            Assert.Equal("Indisponível", monitor.HdrState);
            if (!monitor.EdidAvailable)
            {
                Assert.Equal("Indisponível", monitor.Manufacturer);
                Assert.Equal("Indisponível", monitor.Serial);
            }
        });
    }
}
