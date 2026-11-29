using Thalita.Broker;
using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class NetworkMutationPolicyTests
{
    private static readonly string[] BlockedCatalogIds = ["NET-01", "NET-02", "NET-03", "NET-05", "NET-06", "NET-07"];

    [Fact]
    public void CatalogMarksNetworkConfigurationWritesUnavailableButKeepsMtuAuditReadOnly()
    {
        SystemSnapshot snapshot = CreateSnapshot();
        IReadOnlyDictionary<string, CatalogEvaluation> evaluations = CatalogRepository.Evaluate(snapshot)
            .ToDictionary(item => item.Item.Id, StringComparer.OrdinalIgnoreCase);

        foreach (string id in BlockedCatalogIds)
        {
            Assert.False(evaluations[id].Applies);
            Assert.Contains("somente leitura", evaluations[id].ReasonIfNot, StringComparison.OrdinalIgnoreCase);
        }

        Assert.True(evaluations["NET-04"].Applies);
        Assert.True(evaluations["NET-04"].StateKnown);
    }

    [Fact]
    public void BrokerRejectsNetworkWritesBeforePreflightOrHardwareDispatch()
    {
        foreach (string id in BlockedCatalogIds)
        {
            BrokerResponse response = BrokerDispatcher.ValidateAndDispatch(
                new BrokerRequest(BrokerCommandType.ApplyCatalogItem, id, null, SimulationOnly: false),
                preflight: null,
                snapshot: null,
                userConsent: true);

            Assert.False(response.Success);
            Assert.Contains("desativados por política de segurança", response.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(BrokerDispatcher.IsCatalogOperationImplemented(id));
        }
    }

    [Theory]
    [InlineData("L01")]
    [InlineData("L02")]
    public void BrokerRejectsLegacyIpv6AndConnectivityWrites(string repairId)
    {
        BrokerResponse response = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ApplyLegacyRepair, repairId, null, SimulationOnly: false),
            preflight: null,
            userConsent: true);

        Assert.False(response.Success);
        Assert.Contains("desativados por política de segurança", response.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(BrokerDispatcher.IsLegacyRepairImplemented(repairId));
    }

    private static SystemSnapshot CreateSnapshot()
    {
        return new SystemSnapshot(
            DateTimeOffset.UtcNow,
            IsLaptop: false,
            false,
            "Test Workstation",
            "B650E",
            "1.00",
            32,
            [new MemoryDimm("A2", 16, "DDR5", 6000, 4800, "Vendor", "Module")],
            new WindowsInfo("Windows 11 Pro", 26100, "24H2", "Professional", "X64", true, true, true, false, "Suporte ativo"),
            new CpuInfo("Test CPU", "Test", "X64", "Test", 8, 16, 1024, 5000, false, false, false, ConfidenceLevel.Alta, true),
            [new GpuInfo("Test GPU", "Vendor", "0000", "0000", true, "1.0", "WDDM 3.2", "Enabled", ConfidenceLevel.Alta, "Ligado")],
            [new StorageDiskInfo("0", "Test SSD", "NVMe", "SSD", "Healthy", 1000, "1", 40, true)],
            250,
            0,
            "381b4222-f694-41f0-9685-ff5bb260df2e",
            "Equilibrado",
            true,
            false,
            true,
            2,
            new SecuritySnapshot(true, false, "Ativado", "TPM 2.0", true, true, "Normal", true, 0, 0),
            [new MonitorInfo("Vendor", "Test Monitor", "1", "1920x1080", 60, "DP", "None", "Ativo", "Off", true)],
            [new NetworkSummary("Test Ethernet", "Ethernet", "1 Gbps", "1.0", true, 0.1, 0.1, 40, 0)
            {
                RssEnabled = false,
                RscEnabled = true,
                EeeEnabled = true,
                InterruptModerationSupported = true,
                InterruptModeration = "Enabled",
                Mtu = 1500,
                TcpAutoTuning = "disabled"
            }],
            [],
            []);
    }
}
