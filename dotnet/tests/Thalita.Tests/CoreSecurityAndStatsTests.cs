using System.Security.Cryptography;
using System.Text;
using Thalita.Broker;
using Thalita.Core;
using Thalita.Intelligence;
using Thalita.PerformanceLab;
using Thalita.SecurityCore;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class CoreSecurityAndStatsTests
{
    private static string CreateWritableTestDirectory(string prefix)
    {
        string configuredRoot = Environment.GetEnvironmentVariable("THALITA_TEST_ROOT") ?? string.Empty;
        string root = string.IsNullOrWhiteSpace(configuredRoot)
            ? Path.GetTempPath()
            : Path.GetFullPath(configuredRoot);
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static SystemSnapshot CreateSampleSnapshot(
        bool isLaptop = false,
        bool isDualCcdX3d = false,
        bool isIntelHybrid = false,
        string edition = "Professional")
    {
        return new SystemSnapshot(
            DateTimeOffset.UtcNow,
            isLaptop,
            false,
            "Custom Workstation",
            "B650E",
            "1.00",
            32,
            new[] { new MemoryDimm("A2", 16, "DDR5", 6000, 4800, "Corsair", "CMK"), new MemoryDimm("B2", 16, "DDR5", 6000, 4800, "Corsair", "CMK") },
            new WindowsInfo(edition.Equals("Core", StringComparison.OrdinalIgnoreCase) ? "Windows 11 Home" : "Windows 11 Pro", 26100, "24H2", edition, "X64", true,
                !edition.Contains("Home", StringComparison.OrdinalIgnoreCase) && !edition.Equals("Core", StringComparison.OrdinalIgnoreCase),
                !edition.Contains("Home", StringComparison.OrdinalIgnoreCase) && !edition.Equals("Core", StringComparison.OrdinalIgnoreCase), false, "Suporte ativo"),
            new CpuInfo(isDualCcdX3d ? "Ryzen 9 7950X3D" : "Core i7-14700K", isDualCcdX3d ? "AMD" : "Intel", "X64",
                isDualCcdX3d ? "Zen 4" : "Raptor Lake", 16, 32, 131072, 5500, isDualCcdX3d, isDualCcdX3d, isIntelHybrid,
                ConfidenceLevel.Alta, true),
            new[] { new GpuInfo("RTX 4080", "NVIDIA", "10DE", "10DE", true, "566.36", "WDDM 3.2", "Enabled", ConfidenceLevel.Alta, "Ligado (2)") },
            new[] { new StorageDiskInfo("0", "WD SN850X", "NVMe", "SSD", "Healthy", 1000, "6203", 42, true) },
            250.0,
            0,
            "381b4222-f694-41f0-9685-ff5bb260df2e",
            "Equilibrado (Balanced)",
            true,
            false,
            true,
            2,
            new SecuritySnapshot(true, false, "Ativado", "TPM 2.0", true, true, "Normal", true, 0, 0),
            new[] { new MonitorInfo("LG", "27GR95QE", "123", "2560x1440", 240, "DP", "G-SYNC", "Ativo", "Off", true) },
            new[] { new NetworkSummary("Intel I225-V", "Ethernet", "2500 Mbps", "2.1", true, 0.8, 0.2, 48.0, 0.0) },
            new[] { new PeripheralDevice("Mouse", "Superlight 2", "OK", "HID\\VID_046D", false) },
            Array.Empty<StartupEntry>()
        );
    }

    [Fact]
    public void SessionModeLock_StartsInSimulacao_AndBlocksChangesMidTransaction()
    {
        var lockSvc = new SessionModeLock();
        Assert.Equal(OperationalMode.Simulacao, lockSvc.CurrentMode);

        lockSvc.BeginTransactionSnapshot();
        try
        {
            Assert.Throws<InvalidOperationException>(() => lockSvc.SetMode(OperationalMode.AplicacaoReal));
        }
        finally
        {
            lockSvc.EndTransaction();
        }
    }

    [Fact]
    public void CatalogAndIntelligence_ProtectX3DDualCcd_AndHomeEdition()
    {
        var x3d = CreateSampleSnapshot(isDualCcdX3d: true, edition: "Core");
        var evals = CatalogRepository.Evaluate(x3d).ToDictionary(e => e.Item.Id);

        Assert.False(evals["EXP-03"].Applies);
        Assert.False(evals["PRI-01"].Applies);
        Assert.Equal(24, CatalogRepository.BlockedUniversalTweaks.Count);

        var insights = IntelligenceEngine.AnalyzeArchitecture(x3d);
        Assert.Contains(insights, i => i.Subsystem == "CPU & Scheduler" && i.Classification.Contains("Dual-CCD", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(insights, i => i.Subsystem == "Memória RAM" && i.BottleneckAnalysis.Contains("XMP", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(insights, i => i.Subsystem == "Rede" && i.BottleneckAnalysis.Contains("operadora", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BrokerDispatcher_EnforcesAllowlist_Preflight_AndThreatGates()
    {
        var normalPreflight = new PreflightReport(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(-1),
            PreflightSeverity.Normal, true, true, true, 0, Array.Empty<string>());
        var snapshot = CreateSampleSnapshot() with { GameModeEnabled = false };

        var unknownId = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ApplyCatalogItem, "Invoke-Expression", null, true), normalPreflight, snapshot);
        Assert.False(unknownId.Success);

        var supportedHighRiskSimulation = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ApplyCatalogItem, "EXP-01", null, true), normalPreflight, snapshot);
        Assert.True(supportedHighRiskSimulation.Success);
        Assert.Contains("sem alterações", supportedHighRiskSimulation.Message, StringComparison.OrdinalIgnoreCase);

        var criticalBlocksExp = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ApplyCatalogItem, "ESS-01", null, true),
            normalPreflight with { Severity = PreflightSeverity.Critical }, snapshot);
        Assert.False(criticalBlocksExp.Success);

        var threatBlocksCatalog = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ApplyCatalogItem, "ESS-01", null, true),
            normalPreflight with { Severity = PreflightSeverity.Threat }, snapshot);
        Assert.False(threatBlocksCatalog.Success);

        var staleInventoryBlocksSimulation = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ApplyCatalogItem, "ESS-01", null, true), normalPreflight);
        Assert.False(staleInventoryBlocksSimulation.Success);

        var validEss = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ApplyCatalogItem, "ESS-01", null, true), normalPreflight, snapshot);
        Assert.True(validEss.Success);
        Assert.Contains("sem alterações", validEss.Message, StringComparison.OrdinalIgnoreCase);

        var realNeedsConfirmation = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ApplyCatalogItem, "ESS-01", null, false), normalPreflight, snapshot);
        Assert.False(realNeedsConfirmation.Success);

        var realConfirmed = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ApplyCatalogItem, "ESS-01", null, false, "Essencial"), normalPreflight, snapshot, userConsent: true);
        Assert.True(realConfirmed.Success);

        var healthCheck = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.VerifySystemHealth, null, null, false), normalPreflight, userConsent: true);
        Assert.True(healthCheck.Success);
        Assert.False(BrokerDispatcher.RequiresPerOperationConfirmation(
            new BrokerRequest(BrokerCommandType.VerifySystemHealth, null, null, false)));
        var healthCheckWithPath = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.VerifySystemHealth, @"C:\\Windows", null, false), normalPreflight, userConsent: true);
        Assert.False(healthCheckWithPath.Success);

        var storageTelemetry = new BrokerRequest(BrokerCommandType.ReadStorageTelemetry, null, null, SimulationOnly: false);
        Assert.True(BrokerDispatcher.ValidateAndDispatch(storageTelemetry, preflight: null).Success);
        Assert.False(BrokerDispatcher.RequiresPerOperationConfirmation(storageTelemetry));
        Assert.False(BrokerDispatcher.ValidateAndDispatch(
            storageTelemetry with { TargetId = @"\\.\PhysicalDrive0" }, preflight: null).Success);
        Assert.False(BrokerDispatcher.ValidateAndDispatch(
            storageTelemetry with { SimulationOnly = true }, preflight: null).Success);
        Assert.False(BrokerDispatcher.ValidateAndDispatch(
            storageTelemetry with { ScheduledTaskEnabled = false }, preflight: null).Success);

        Assert.False(BrokerDispatcher.RequiresPerOperationConfirmation(
            new BrokerRequest(BrokerCommandType.ApplyCatalogItem, "ESS-01", null, false, "Essencial")));
        Assert.False(BrokerDispatcher.RequiresPerOperationConfirmation(
            new BrokerRequest(BrokerCommandType.ApplyCatalogItem, "GAM-01", null, false, "Competitivo")));
        Assert.True(BrokerDispatcher.RequiresPerOperationConfirmation(
            new BrokerRequest(BrokerCommandType.ApplyCatalogItem, "EXP-01", null, false, "Competitivo")));
        Assert.False(BrokerDispatcher.RequiresPerOperationConfirmation(
            new BrokerRequest(BrokerCommandType.QuarantineSafePaths, null, null, false)));
        Assert.True(BrokerDispatcher.RequiresPerOperationConfirmation(
            new BrokerRequest(BrokerCommandType.PurgeQuarantine, new string('a', 64), "session-01", false)));
        Assert.True(BrokerDispatcher.RequiresPerOperationConfirmation(
            new BrokerRequest(BrokerCommandType.RepairSystemHealth, null, null, false)));
        Assert.False(BrokerDispatcher.RequiresPerOperationConfirmation(
            new BrokerRequest(BrokerCommandType.RepairSystemHealth, null, null, true)));

        var purgeBlocked = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.PurgeQuarantine, null, null, true), normalPreflight);
        Assert.False(purgeBlocked.Success);

        string validQuarantineId = new('a', 64);
        var purgePreview = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.PurgeQuarantine, validQuarantineId, "session-01", true), normalPreflight);
        Assert.True(purgePreview.Success);
        Assert.Contains("sem alterações", purgePreview.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.PurgeQuarantine, validQuarantineId, "session-01", false),
            normalPreflight, userConsent: true).Success);
    }

    [Fact]
    public void BrokerDispatcher_ValidatesIndividualReversalIds_AndRequiresConfirmation()
    {
        var badOperation = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.RevertOperation, null, "session-20261119", true, OperationId: "../HKLM"),
            preflight: null);
        Assert.False(badOperation.Success);

        var validOperation = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.RevertOperation, null, "session-20261119", true, OperationId: "op-007"),
            preflight: null);
        Assert.True(validOperation.Success);

        var validLegacyOperation = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.RevertOperation, null, "session-20261119", true, OperationId: "legacy-007"),
            preflight: null);
        Assert.True(validLegacyOperation.Success);

        Assert.True(BrokerDispatcher.RequiresPerOperationConfirmation(
            new BrokerRequest(BrokerCommandType.RevertOperation, null, "session-20261119", false, OperationId: "op-007")));
    }

    [Fact]
    public void BrokerDispatcher_ValidatesServiceStartupChangesAndRequiresExplicitConfirmation()
    {
        var normalPreflight = new PreflightReport(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(-1),
            PreflightSeverity.Normal, true, true, true, 0, Array.Empty<string>());
        var safeSimulation = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ManageStartupService, "VendorAgent", null, true,
                StartupServiceStartMode: "Disabled"), normalPreflight);
        Assert.True(safeSimulation.Success);
        Assert.Contains("sem alterações", safeSimulation.Message, StringComparison.OrdinalIgnoreCase);

        Assert.False(BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ManageStartupService, @"C:\Windows\service.exe", null, true,
                StartupServiceStartMode: "Disabled"), normalPreflight).Success);
        Assert.False(BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ManageStartupService, "WinDefend", null, true,
                StartupServiceStartMode: "Disabled"), normalPreflight).Success);
        Assert.False(BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ManageStartupService, "VendorAgent", null, true,
                StartupServiceStartMode: "powershell.exe"), normalPreflight).Success);
        Assert.False(BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ManageStartupService, "VendorAgent", null, true,
                StartupServiceStartMode: "Disabled"), normalPreflight with { Severity = PreflightSeverity.Critical }).Success);

        Assert.True(BrokerDispatcher.RequiresPerOperationConfirmation(
            new BrokerRequest(BrokerCommandType.ManageStartupService, "VendorAgent", null, false,
                StartupServiceStartMode: "Disabled")));
        Assert.True(BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ManageStartupService, "VendorAgent", null, false,
                StartupServiceStartMode: "Disabled"), normalPreflight, userConsent: true).Success);
    }

    [Fact]
    public void BrokerDispatcher_ValidatesScheduledTaskChangesAndRequiresExplicitConfirmation()
    {
        var normalPreflight = new PreflightReport(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(-1),
            PreflightSeverity.Normal, true, true, true, 0, Array.Empty<string>());
        var safeSimulation = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ManageScheduledTask, @"\Vendor\Updater", null, true,
                ScheduledTaskEnabled: false), normalPreflight);
        Assert.True(safeSimulation.Success);
        Assert.Contains("sem alterações", safeSimulation.Message, StringComparison.OrdinalIgnoreCase);

        Assert.False(BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ManageScheduledTask, @"\..\Startup", null, true,
                ScheduledTaskEnabled: false), normalPreflight).Success);
        Assert.False(BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ManageScheduledTask, @"\Vendor\Updater", null, true,
                StartupServiceStartMode: "Disabled"), normalPreflight).Success);
        Assert.False(BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ManageScheduledTask, @"\Vendor\Updater", null, true), normalPreflight).Success);
        Assert.False(BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ManageScheduledTask, @"\Vendor\Updater", null, true,
                ScheduledTaskEnabled: false), normalPreflight with { Severity = PreflightSeverity.Critical }).Success);

        Assert.True(BrokerDispatcher.RequiresPerOperationConfirmation(
            new BrokerRequest(BrokerCommandType.ManageScheduledTask, @"\Vendor\Updater", null, false,
                ScheduledTaskEnabled: false)));
        Assert.True(BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ManageScheduledTask, @"\Vendor\Updater", null, false,
                ScheduledTaskEnabled: false), normalPreflight, userConsent: true).Success);
    }

    [Fact]
    public void CatalogActionReadiness_SeparatesReadyAlreadyImplementedAndBlockedItems()
    {
        CatalogItem implementedItem = CatalogRepository.Items.Single(item => item.Id == "ESS-01");
        CatalogItem unavailableItem = CatalogRepository.Items.Single(item => item.Id == "GAM-03") with { Id = "TEST-UNAVAILABLE" };

        var ready = new CatalogEvaluation(implementedItem, true, null, true, "Desativado");
        var alreadyAtTarget = new CatalogEvaluation(implementedItem, true, null, false, "Ativado");
        var notImplemented = new CatalogEvaluation(unavailableItem, true, null, true, "Desativado");
        var incompatible = new CatalogEvaluation(unavailableItem, false, "Não compatível com este hardware.", true, "Desconhecido");

        Assert.Equal(CatalogActionReadiness.ReadyForTest, BrokerDispatcher.GetCatalogActionReadiness(ready));
        Assert.Equal(CatalogActionReadiness.AlreadyAtTarget, BrokerDispatcher.GetCatalogActionReadiness(alreadyAtTarget));
        Assert.Equal(CatalogActionReadiness.NotImplementedInThisBuild, BrokerDispatcher.GetCatalogActionReadiness(notImplemented));
        Assert.Equal(CatalogActionReadiness.IncompatibleWithThisPc, BrokerDispatcher.GetCatalogActionReadiness(incompatible));
    }

    [Fact]
    public void CatalogReadiness_DoesNotOfferHagsOrMpoActionsAlreadyAtTarget()
    {
        SystemSnapshot snapshot = CreateSampleSnapshot() with
        {
            HagsRegValue = 1,
            MpoOverlayTestMode = 5
        };

        var evaluations = CatalogRepository.Evaluate(snapshot).ToDictionary(x => x.Item.Id);
        CatalogEvaluation hagsOff = evaluations["GAM-02"];
        CatalogEvaluation hagsOn = evaluations["GAM-01"];
        CatalogEvaluation mpoDisabled = evaluations["EXP-05"];

        Assert.False(hagsOff.Needed);
        Assert.Equal(CatalogActionReadiness.AlreadyAtTarget, BrokerDispatcher.GetCatalogActionReadiness(hagsOff));
        Assert.True(hagsOn.Needed);
        Assert.Equal(CatalogActionReadiness.ReadyForTest, BrokerDispatcher.GetCatalogActionReadiness(hagsOn));
        Assert.False(mpoDisabled.Needed);
        Assert.Equal(CatalogActionReadiness.AlreadyAtTarget, BrokerDispatcher.GetCatalogActionReadiness(mpoDisabled));

        CatalogEvaluation mpoDefault = CatalogRepository.Evaluate(CreateSampleSnapshot() with { MpoOverlayTestMode = null })
            .Single(x => x.Item.Id == "EXP-05");
        Assert.True(mpoDefault.Needed);
        Assert.Equal(CatalogActionReadiness.ReadyForTest, BrokerDispatcher.GetCatalogActionReadiness(mpoDefault));
    }

    [Fact]
    public void CatalogStateKnowledge_UsesConcreteSnapshotReadingsInsteadOfAnAllowlist()
    {
        SystemSnapshot baseline = CreateSampleSnapshot();
        SystemSnapshot measured = baseline with
        {
            UsbSelectiveSuspendAcIndex = 0,
            MmcssSystemResponsiveness = 10,
            FastStartupEnabled = 0,
            MpoOverlayTestMode = 5,
            DriverUpdatePolicyValue = 1,
            NcsiActiveProbing = 1,
            NetworkAdapters = [baseline.NetworkAdapters[0] with
            {
                EeeEnabled = false,
                RscEnabled = true,
                InterruptModerationSupported = true,
                InterruptModeration = "Enabled",
                Mtu = 1500,
                TcpAutoTuning = "normal"
            }]
        };

        IReadOnlyDictionary<string, CatalogEvaluation> evaluations = CatalogRepository.Evaluate(measured)
            .ToDictionary(evaluation => evaluation.Item.Id);

        Assert.True(evaluations["USB-01"].StateKnown);
        Assert.True(evaluations["EXP-02"].StateKnown);
        Assert.True(evaluations["EXP-04"].StateKnown);
        Assert.True(evaluations["EXP-05"].StateKnown);
        Assert.True(evaluations["PRI-05"].StateKnown);
        Assert.True(evaluations["NET-01"].StateKnown);
        Assert.True(evaluations["NET-03"].StateKnown);
        Assert.True(evaluations["NET-04"].StateKnown);
        Assert.True(evaluations["NET-05"].StateKnown);
        Assert.True(evaluations["NET-06"].StateKnown);
        Assert.True(evaluations["NET-07"].StateKnown);
        Assert.False(evaluations["GAM-03"].StateKnown);
        Assert.False(evaluations["GAM-04"].StateKnown);

        IReadOnlyDictionary<string, CatalogEvaluation> unmeasured = CatalogRepository.Evaluate(baseline)
            .ToDictionary(evaluation => evaluation.Item.Id);
        Assert.False(unmeasured["USB-01"].StateKnown);
        Assert.False(unmeasured["EXP-02"].StateKnown);
        Assert.False(unmeasured["EXP-04"].StateKnown);
        Assert.False(unmeasured["EXP-05"].StateKnown);
        Assert.False(unmeasured["PRI-05"].StateKnown);
        Assert.False(unmeasured["NET-05"].StateKnown);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Indeterminado")]
    [InlineData("desconhecido")]
    public void CatalogReadiness_BlocksTcpAutoTuningWhenStateIsUnknown(string? level)
    {
        SystemSnapshot baseline = CreateSampleSnapshot();
        SystemSnapshot snapshot = baseline with
        {
            NetworkAdapters = [baseline.NetworkAdapters[0] with { TcpAutoTuning = level }]
        };

        CatalogEvaluation tcp = CatalogRepository.Evaluate(snapshot).Single(x => x.Item.Id == "NET-03");

        Assert.False(tcp.Applies);
        Assert.Contains("desativados por política de segurança", tcp.ReasonIfNot, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CatalogActionReadiness.IncompatibleWithThisPc, BrokerDispatcher.GetCatalogActionReadiness(tcp));
    }

    [Fact]
    public void CatalogReadiness_KeepsTcpAutoTuningBlockedEvenWhenItsStateIsRecognized()
    {
        SystemSnapshot baseline = CreateSampleSnapshot();
        SystemSnapshot snapshot = baseline with
        {
            NetworkAdapters = [baseline.NetworkAdapters[0] with { TcpAutoTuning = "disabled" }]
        };

        CatalogEvaluation tcp = CatalogRepository.Evaluate(snapshot).Single(x => x.Item.Id == "NET-03");

        Assert.False(tcp.Applies);
        Assert.True(tcp.Needed);
        Assert.Contains("desativados por política de segurança", tcp.ReasonIfNot, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CatalogActionReadiness.IncompatibleWithThisPc, BrokerDispatcher.GetCatalogActionReadiness(tcp));
    }

    [Fact]
    public void BrokerDispatcher_RequiresAValidSessionForIndividualOperationInventory()
    {
        var invalidSession = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ListSessionOperations, null, "../sessions", true),
            preflight: null);
        Assert.False(invalidSession.Success);

        var validSession = BrokerDispatcher.ValidateAndDispatch(
            new BrokerRequest(BrokerCommandType.ListSessionOperations, null, "session-20261119", true),
            preflight: null);
        Assert.True(validSession.Success);
    }

    [Fact]
    public void RegistryRollbackDecision_RestoresOnlyWhenCurrentValueMatchesRecordedResult()
    {
        var before = new RegistryBeforeState(true, "0", "DWord");
        var applied = new RegistryBeforeState(true, "1", "DWord");
        var changedLater = new RegistryBeforeState(true, "2", "DWord");

        Assert.Equal(RegistryRollbackDecision.AlreadyRestored,
            RegistrySnapshotService.DecideRollback(before, before, applied));
        Assert.Equal(RegistryRollbackDecision.RestorePreviousValue,
            RegistrySnapshotService.DecideRollback(applied, before, applied));
        Assert.Equal(RegistryRollbackDecision.Conflict,
            RegistrySnapshotService.DecideRollback(changedLater, before, applied));
    }

    [Fact]
    public void HmacJournalWriter_DetectsTampering_AndCrashOrphanIntents()
    {
        string tempDir = CreateWritableTestDirectory("ThalitaTestJ");
        Directory.CreateDirectory(tempDir);
        try
        {
            string jPath = Path.Combine(tempDir, "session.jsonl");
            byte[] key = RandomNumberGenerator.GetBytes(32);

            using (var writer = new HmacJournalWriter(jPath, "s-01", key, 3))
            {
                writer.AppendHeader("Gamer", "TEST-PC", "MG1", "S-1-5", "tester", "26100");
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "intent", ["op"] = "op1", ["tweak"] = "ESS-01" });
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "done", ["op"] = "op1" });
                writer.AppendRaw(new Dictionary<string, object?> { ["type"] = "intent", ["op"] = "op2", ["tweak"] = "ESS-02" });
            }

            var ok = JournalVerifier.VerifyFile(jPath, key);
            Assert.True(ok.Valid);
            Assert.Equal("Gamer", ok.Profile);
            Assert.Single(ok.OrphanIntents);
            Assert.Equal("op2", ok.OrphanIntents[0].Op);

            string tampered = File.ReadAllText(jPath, Encoding.UTF8).Replace("Gamer", "Competitivo");
            var fail = JournalVerifier.VerifyContent(tampered, key);
            Assert.False(fail.Valid);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task WalQuarantineManager_ValidatesSha256_AndRejectsTraversal()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = CreateWritableTestDirectory("ThalitaTestQ");
        string sysRoot = Path.Combine(tempDir, "sys");
        string safeDir = Path.Combine(tempDir, "safe");
        Directory.CreateDirectory(sysRoot);
        Directory.CreateDirectory(safeDir);
        try
        {
            var wal = new WalQuarantineManager(sysRoot, safeDir);
            Assert.False(wal.IsAllowedSourcePath(Path.Combine(safeDir, "..", "Windows", "System32")));

            string sample = Path.Combine(safeDir, "cache.tmp");
            await File.WriteAllTextAsync(sample, "temporary bytes 3.0", ct);
            string origSha = await WalQuarantineManager.ComputeFileSha256Async(sample, ct);

            var (moved, skipped, mfPath) = await wal.QuarantineFilesAsync("sess-1", "Temp", safeDir, new[] { sample }, ct);
            Assert.Equal(1, moved);
            Assert.Equal(0, skipped);
            Assert.False(File.Exists(sample));

            var (restored, failures) = await wal.RestoreFromManifestAsync(mfPath, ct);
            Assert.Equal(1, restored);
            Assert.Equal(0, failures);
            Assert.True(File.Exists(sample));
            Assert.Equal(origSha, await WalQuarantineManager.ComputeFileSha256Async(sample, ct));
            Assert.True(await wal.VerifyRestoredFromManifestAsync(mfPath, ct));

            string conflict = Path.Combine(safeDir, "conflict.tmp");
            await File.WriteAllTextAsync(conflict, "original quarantined content", ct);
            var (movedConflict, _, conflictManifest) = await wal.QuarantineFilesAsync("sess-2", "Temp", safeDir, new[] { conflict }, ct);
            Assert.Equal(1, movedConflict);
            await File.WriteAllTextAsync(conflict, "new user content", ct);
            var (conflictRestored, conflictFailures) = await wal.RestoreFromManifestAsync(conflictManifest, ct);
            Assert.Equal(0, conflictRestored);
            Assert.True(conflictFailures > 0);
            Assert.Equal("new user content", await File.ReadAllTextAsync(conflict, ct));
            Assert.False(await wal.VerifyRestoredFromManifestAsync(conflictManifest, ct));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task WalQuarantineManager_RestoresPendingCrashStateAndCanRetrySafely()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = CreateWritableTestDirectory("ThalitaWalRecovery");
        string sysRoot = Path.Combine(tempDir, "sys");
        string safeDir = Path.Combine(tempDir, "safe");
        Directory.CreateDirectory(sysRoot);
        Directory.CreateDirectory(safeDir);
        try
        {
            var wal = new WalQuarantineManager(sysRoot, safeDir);
            string sample = Path.Combine(safeDir, "pending-crash.tmp");
            await File.WriteAllTextAsync(sample, "recover after a simulated interruption", ct);

            int callbackCount = 0;
            var (moved, skipped, manifestPath) = await wal.QuarantineFilesAsync(
                "sess-pending", "Temp", safeDir, new[] { sample }, ct,
                async (manifest, callbackCt) =>
                {
                    callbackCount++;
                    Assert.True(File.Exists(sample), "The recovery intent must be written before moving the source file.");
                    callbackCt.ThrowIfCancellationRequested();
                    Assert.True(new FileInfo(manifest).Length > 0, "The pending recovery record must be flushed before the Broker journals its intent.");
                    await Task.CompletedTask;
                });

            Assert.Equal(1, callbackCount);
            Assert.Equal(1, moved);
            Assert.Equal(0, skipped);
            Assert.False(File.Exists(sample));

            // Simulate a crash after the move but before the WAL's committed marker is written.
            string manifestContent = await File.ReadAllTextAsync(manifestPath, ct);
            string pendingOnly = manifestContent.Replace("\"State\":\"committed\"", "\"State\":\"pending\"", StringComparison.Ordinal);
            Assert.Contains("\"State\":\"pending\"", pendingOnly);
            await File.WriteAllTextAsync(manifestPath, pendingOnly, ct);

            var (restored, failures) = await wal.RestoreFromManifestAsync(manifestPath, ct);
            Assert.Equal(1, restored);
            Assert.Equal(0, failures);
            Assert.True(await wal.VerifyRestoredFromManifestAsync(manifestPath, ct));
            Assert.Equal("recover after a simulated interruption", await File.ReadAllTextAsync(sample, ct));

            // Simulate loss of the final WAL state update after the source file was restored.
            string originalPendingRecord = (await File.ReadAllLinesAsync(manifestPath, ct))[0];
            await File.WriteAllTextAsync(manifestPath, originalPendingRecord + "\r\n", ct);
            var (retriedRestore, retryFailures) = await wal.RestoreFromManifestAsync(manifestPath, ct);
            Assert.Equal(0, retriedRestore);
            Assert.Equal(0, retryFailures);
            Assert.True(await wal.VerifyRestoredFromManifestAsync(manifestPath, ct));

            // A failed journal callback cannot be allowed to move the file without a session intent.
            string callbackFailureFile = Path.Combine(safeDir, "journal-failure.tmp");
            await File.WriteAllTextAsync(callbackFailureFile, "do not move without the recovery journal", ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() => wal.QuarantineFilesAsync(
                "sess-journal-failure", "Temp", safeDir, new[] { callbackFailureFile }, ct,
                (_, _) => Task.FromException(new InvalidOperationException("simulated journal failure"))));
            Assert.True(File.Exists(callbackFailureFile));
            string failedCallbackManifest = Path.Combine(sysRoot, "quarantine", "sess-journal-failure", "Temp", "manifest.jsonl");
            var (callbackRecovered, callbackFailures) = await wal.RestoreFromManifestAsync(failedCallbackManifest, ct);
            Assert.Equal(0, callbackRecovered);
            Assert.Equal(0, callbackFailures);
            Assert.True(await wal.VerifyRestoredFromManifestAsync(failedCallbackManifest, ct));

            string emptyManifest = (await wal.QuarantineFilesAsync(
                "sess-empty", "Temp", safeDir, Array.Empty<string>(), ct)).ManifestPath;
            Assert.True(await wal.VerifyRestoredFromManifestAsync(emptyManifest, ct));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task WalQuarantineManager_PermanentPurgeIsNotReportedAsRestored()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = CreateWritableTestDirectory("ThalitaPurgeRestore");
        string sysRoot = Path.Combine(tempDir, "sys");
        string safeDir = Path.Combine(tempDir, "safe");
        Directory.CreateDirectory(sysRoot);
        Directory.CreateDirectory(safeDir);
        try
        {
            var wal = new WalQuarantineManager(sysRoot, safeDir);
            string source = Path.Combine(safeDir, "permanent-purge.tmp");
            await File.WriteAllTextAsync(source, "explicitly purged test data", ct);
            string manifest = (await wal.QuarantineFilesAsync(
                "sess-purge-recovery", "Temp", safeDir, new[] { source }, ct)).ManifestPath;
            QuarantineFileSummary item = Assert.Single(await wal.GetInventoryAsync(ct));

            var purge = await wal.PurgeQuarantinedFileAsync(item.ItemId, item.SessionId, ct);
            Assert.True(purge.Success, purge.Message);
            Assert.False(File.Exists(source));

            var (restored, failures) = await wal.RestoreFromManifestAsync(manifest, ct);
            Assert.Equal(0, restored);
            Assert.Equal(0, failures);
            Assert.True(await wal.VerifyRestoredFromManifestAsync(manifest, ct));
            Assert.False(File.Exists(source), "A permanent purge must never be described as a successful restoration.");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task WalQuarantineManager_MalformedManifestFailsClosedWithoutCrashingInventory()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = CreateWritableTestDirectory("ThalitaWalMalformed");
        string sysRoot = Path.Combine(tempDir, "sys");
        string safeDir = Path.Combine(tempDir, "safe");
        Directory.CreateDirectory(sysRoot);
        Directory.CreateDirectory(safeDir);
        try
        {
            var wal = new WalQuarantineManager(sysRoot, safeDir);
            string source = Path.Combine(safeDir, "malformed-state.tmp");
            await File.WriteAllTextAsync(source, "safe test content", ct);
            string manifest = (await wal.QuarantineFilesAsync(
                "sess-malformed", "Temp", safeDir, new[] { source }, ct)).ManifestPath;

            string original = await File.ReadAllTextAsync(manifest, ct);
            Assert.Contains("\"State\":\"committed\"", original);
            await File.WriteAllTextAsync(manifest,
                original.Replace("\"State\":\"committed\"", "\"State\":null", StringComparison.Ordinal), ct);

            QuarantineFileSummary item = Assert.Single(await wal.GetInventoryAsync(ct));
            Assert.False(item.IntegrityVerified);
            var (restored, failures) = await wal.RestoreFromManifestAsync(manifest, ct);
            Assert.Equal(0, restored);
            Assert.Equal(1, failures);
            Assert.False(await wal.VerifyRestoredFromManifestAsync(manifest, ct));

            await File.WriteAllTextAsync(manifest, "{\"State\":\"committed\"}\r\n", ct);
            await Assert.ThrowsAsync<InvalidDataException>(() => wal.GetInventoryAsync(ct));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task WalQuarantineManager_ListsAndPurgesOnlyOneVerifiedItem()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = CreateWritableTestDirectory("ThalitaPurge");
        string sysRoot = Path.Combine(tempDir, "sys");
        string safeDir = Path.Combine(tempDir, "safe");
        Directory.CreateDirectory(sysRoot);
        Directory.CreateDirectory(safeDir);
        try
        {
            var wal = new WalQuarantineManager(sysRoot, safeDir);
            string first = Path.Combine(safeDir, "same-name.tmp");
            string second = Path.Combine(safeDir, "same-name-2.tmp");
            await File.WriteAllTextAsync(first, "approved data one", ct);
            await File.WriteAllTextAsync(second, "approved data two", ct);
            Assert.Equal(1, (await wal.QuarantineFilesAsync("sess-purge", "Temp", safeDir, new[] { first }, ct)).MovedCount);
            Assert.Equal(1, (await wal.QuarantineFilesAsync("sess-purge", "Temp", safeDir, new[] { second }, ct)).MovedCount);

            IReadOnlyList<QuarantineFileSummary> items = await wal.GetInventoryAsync(ct);
            Assert.Equal(2, items.Count);
            Assert.All(items, item => Assert.True(item.IntegrityVerified));
            Assert.Equal(2, items.Select(x => x.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count());

            QuarantineFileSummary selected = items[0];
            var purge = await wal.PurgeQuarantinedFileAsync(selected.ItemId, selected.SessionId, ct);
            Assert.True(purge.Success, purge.Message);
            string selectedFile = Path.Combine(sysRoot, "quarantine", selected.SessionId, "Temp", "files", selected.FileName);
            Assert.False(File.Exists(selectedFile));

            IReadOnlyList<QuarantineFileSummary> after = await wal.GetInventoryAsync(ct);
            Assert.Single(after);
            Assert.True(after[0].IntegrityVerified);

            string remainingFile = Path.Combine(sysRoot, "quarantine", after[0].SessionId, "Temp", "files", after[0].FileName);
            await File.WriteAllTextAsync(remainingFile, "changed after quarantine", ct);
            IReadOnlyList<QuarantineFileSummary> tampered = await wal.GetInventoryAsync(ct);
            Assert.Single(tampered);
            Assert.False(tampered[0].IntegrityVerified);
            var blockedPurge = await wal.PurgeQuarantinedFileAsync(tampered[0].ItemId, tampered[0].SessionId, ct);
            Assert.False(blockedPurge.Success);
            Assert.True(File.Exists(remainingFile));

            await File.AppendAllTextAsync(Path.Combine(sysRoot, "quarantine", after[0].SessionId, "Temp", "manifest.jsonl"), "invalid manifest line\r\n", ct);
            await Assert.ThrowsAsync<InvalidDataException>(() => wal.GetInventoryAsync(ct));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void PresentMonEngine_BlocksMismatchedApi_EnforcesMinimumSample_AndComputesCi95()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Application,ProcessID,msBetweenPresents,msGPUBusy");
        for (int i = 0; i < 60; i++)
            sb.AppendLine($"game.exe,1000,{(i % 2 == 0 ? "8.0" : "8.2")},5.1");

        var parsed = PresentMonCsvParser.Parse(sb.ToString(), "run1.csv");
        Assert.Equal(60, parsed.FrameCount);
        Assert.Equal("game.exe", parsed.ProcessName);
        Assert.InRange(parsed.AvgFps, 120.0, 126.0);

        var condA = new RunCondition("game.exe", "DX11", "Map1", "1440p", "566.36", true, true);
        var condB = new RunCondition("game.exe", "DX12", "Map1", "1440p", "566.36", true, true);
        var blocked = StatisticalComparator.Compare(new[] { parsed }, new[] { parsed }, condA, condB);
        Assert.True(blocked.Blocked);
        Assert.Equal("Comparação bloqueada", blocked.OverallVerdict);

        var lowSample = StatisticalComparator.Compare(new[] { parsed, parsed }, new[] { parsed, parsed }, condA, condA);
        Assert.Equal("Amostra insuficiente (N < 5)", lowSample.OverallVerdict);

        var runsA = Enumerable.Range(0, 5).Select(i => parsed with { SourceSha256 = $"baseline-{i}" }).ToList();
        var faster = parsed with { AvgFps = 140.0, OnePercentLowFps = 130.0, PointOnePercentLowFps = 130.0, P95FrameMs = 7.4, P99FrameMs = 7.5, StutterPct = 0.0 };
        var runsB = Enumerable.Range(0, 5).Select(i => faster with { SourceSha256 = $"candidate-{i}" }).ToList();
        var gainReport = StatisticalComparator.Compare(runsA, runsB, condA, condA);
        Assert.Equal("Ganho comprovado", gainReport.OverallVerdict);

        var missingMetadata = StatisticalComparator.Compare(runsA, runsB, null, null);
        Assert.True(missingMetadata.Blocked);
        var manuallyConfirmed = StatisticalComparator.Compare(runsA, runsB, null, null, manualConditionConfirmation: true);
        Assert.False(manuallyConfirmed.Blocked);
        Assert.Contains(manuallyConfirmed.Warnings, warning => warning.Contains("confirma", StringComparison.OrdinalIgnoreCase));

        var processMismatch = StatisticalComparator.Compare(
            runsA,
            Enumerable.Range(0, 5).Select(i => faster with { ProcessName = "other.exe", SourceSha256 = $"other-{i}" }).ToArray(),
            condA, condA);
        Assert.True(processMismatch.Blocked);

        var repeatedCsv = Enumerable.Repeat(parsed, 5).ToArray();
        var duplicateSamples = StatisticalComparator.Compare(repeatedCsv, runsB, condA, condA);
        Assert.True(duplicateSamples.Blocked);
    }

    [Fact]
    public void LocalActivityHistoryStore_PersistsIntegrityAndSupportsExplicitClear()
    {
        string tempDir = CreateWritableTestDirectory("ThalitaTestHistory");
        Directory.CreateDirectory(tempDir);
        string historyPath = Path.Combine(tempDir, "activity-history.json");
        try
        {
            LocalActivityHistoryStore.Append(new LocalActivityEntry(DateTimeOffset.UtcNow, "Test", "atividade um"), historyPath);
            LocalActivityHistoryStore.Append(new LocalActivityEntry(DateTimeOffset.UtcNow, "Teste", "atividade dois"), historyPath);
            var loaded = LocalActivityHistoryStore.Load(historyPath);
            Assert.True(loaded.IntegrityValid);
            Assert.Equal(2, loaded.Entries.Count);

            string tampered = File.ReadAllText(historyPath).Replace("atividade dois", "conteúdo alterado", StringComparison.Ordinal);
            File.WriteAllText(historyPath, tampered);
            Assert.False(LocalActivityHistoryStore.Load(historyPath).IntegrityValid);

            LocalActivityHistoryStore.Clear(historyPath);
            var cleared = LocalActivityHistoryStore.Load(historyPath);
            Assert.True(cleared.IntegrityValid);
            Assert.Empty(cleared.Entries);
            LocalActivityHistoryStore.Append(new LocalActivityEntry(DateTimeOffset.UtcNow, "Novo", "após apagar"), historyPath);
            Assert.Single(LocalActivityHistoryStore.Load(historyPath).Entries);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LocalActivityHistoryStore_ConcurrentAppendsKeepEveryEntryAndIntegrity()
    {
        string tempDir = CreateWritableTestDirectory("ThalitaTestHistoryConcurrent");
        Directory.CreateDirectory(tempDir);
        string historyPath = Path.Combine(tempDir, "activity-history.json");
        try
        {
            Parallel.For(0, 64, index =>
                LocalActivityHistoryStore.Append(new LocalActivityEntry(
                    DateTimeOffset.UtcNow, "Concorrência", $"atividade-{index}"), historyPath));

            var loaded = LocalActivityHistoryStore.Load(historyPath);
            Assert.True(loaded.IntegrityValid, loaded.Error);
            Assert.Equal(64, loaded.Entries.Count);
            Assert.Equal(64, loaded.Entries.Select(entry => entry.Message).Distinct(StringComparer.Ordinal).Count());
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LocalActivityHistoryStore_FileLockedByAnotherProcessIsReportedAsTransientIo()
    {
        string tempDir = CreateWritableTestDirectory("ThalitaTestHistoryLocked");
        Directory.CreateDirectory(tempDir);
        string historyPath = Path.Combine(tempDir, "activity-history.json");
        try
        {
            LocalActivityHistoryStore.Append(new LocalActivityEntry(DateTimeOffset.UtcNow, "Teste", "registro preservado"), historyPath);
            using (var lockedFile = new FileStream(historyPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var load = LocalActivityHistoryStore.Load(historyPath);
                Assert.False(load.IntegrityValid);
                Assert.True(load.IsTransientIoFailure);
                Assert.Throws<IOException>(() => LocalActivityHistoryStore.Append(
                    new LocalActivityEntry(DateTimeOffset.UtcNow, "Teste", "arquivo temporariamente bloqueado"), historyPath));
            }

            var recovered = LocalActivityHistoryStore.Load(historyPath);
            Assert.True(recovered.IntegrityValid, recovered.Error);
            var preserved = Assert.Single(recovered.Entries);
            Assert.Equal("registro preservado", preserved.Message);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void TermsGate_And_IntegritySkip_PreserveHardSafetyBlocks()
    {
        Assert.Equal(15, TermsRepository.Sections.Count);
        Assert.True(TermsRepository.NeedsReacceptance(null));
        Assert.False(TermsRepository.CanExecuteProtectedOperation(
            new TermsAcceptanceRecord(true, "2.0.0", DateTimeOffset.UtcNow, "PC")));
        Assert.True(TermsRepository.CanExecuteProtectedOperation(
            new TermsAcceptanceRecord(true, TermsRepository.CurrentVersion, DateTimeOffset.UtcNow, "PC")));

        Assert.Throws<InvalidOperationException>(() => WizardEngine.BuildSkippedIntegrityState(riskAcknowledged: false));
        var skipped = WizardEngine.BuildSkippedIntegrityState(riskAcknowledged: true);
        Assert.Equal(IntegrityGateStatus.SkippedWithRisk, skipped.Status);
        Assert.True(skipped.HardSafetyBlocksPreserved);

        var unknownFreeSpace = WizardEngine.BuildIntegrityVerificationState(
            null, true, PreflightSeverity.Normal, "Verificação concluída", "Verificação concluída");
        Assert.Equal(IntegrityGateStatus.VerifiedAttention, unknownFreeSpace.Status);
    }

    [Fact]
    public void IntegrityGate_DoesNotTreatElevationRequiredOrUnknownOutputAsHealthy()
    {
        string elevationRequired = WindowsCollectors.ClassifyIntegrityCommandResult("DISM", 740, "A operação requer elevação.");
        Assert.Contains("Autorização administrativa necessária", elevationRequired, StringComparison.OrdinalIgnoreCase);

        var elevationGate = WizardEngine.BuildIntegrityVerificationState(
            true, true, PreflightSeverity.Normal, elevationRequired, elevationRequired);
        Assert.Equal(IntegrityGateStatus.VerifiedAttention, elevationGate.Status);
        Assert.DoesNotContain("Windows íntegro e seguro", elevationGate.Summary, StringComparison.OrdinalIgnoreCase);

        string unrecognized = WindowsCollectors.ClassifyIntegrityCommandResult("SFC", 0, "Operação concluída.");
        Assert.StartsWith("Inconclusivo:", unrecognized, StringComparison.OrdinalIgnoreCase);
        var unknownGate = WizardEngine.BuildIntegrityVerificationState(
            true, true, PreflightSeverity.Normal,
            "Verificado sem alterações: nenhum problema relatado.", unrecognized);
        Assert.Equal(IntegrityGateStatus.VerifiedAttention, unknownGate.Status);
    }

    [Theory]
    [InlineData("DISM", "No component store corruption detected.")]
    [InlineData("DISM", "Não foi detectada corrupção no repositório de componentes.")]
    [InlineData("DISM", "Não foi detectado nenhum dano no repositório de componentes.")]
    [InlineData("SFC", "Windows Resource Protection did not find any integrity violations.")]
    [InlineData("SFC", "A Proteção de Recursos do Windows não encontrou violações de integridade.")]
    [InlineData("SFC", "A Proteção de Recursos do Windows não encontrou nenhuma violação de integridade.")]
    public void IntegrityClassifier_RecognizesDocumentedCleanResults(string tool, string output)
    {
        string result = WindowsCollectors.ClassifyIntegrityCommandResult(tool, 0, output);
        Assert.StartsWith("Verificado sem alterações:", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void IntegrityClassifier_ReturnsInconclusiveWhenSfcAndNewCbsEvidenceDisagree()
    {
        string result = WindowsCollectors.ClassifyIntegrityCommandResult(
            "SFC", 0,
            "Windows Resource Protection did not find any integrity violations.",
            cbsLogEvidence: "2026-11-22 12:00:00, Info CSI [SR] Cannot repair member file ");

        Assert.StartsWith("Inconclusivo:", result, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sinais divergem", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void IntegrityClassifier_DoesNotUseUnrelatedCbsEvidenceToOverrideRecognizedSfcResult()
    {
        string result = WindowsCollectors.ClassifyIntegrityCommandResult(
            "SFC", 0,
            "Windows Resource Protection did not find any integrity violations.",
            cbsLogEvidence: "2026-11-22 12:00:00, Info CSI Verification complete.");

        Assert.StartsWith("Verificado sem alterações:", result, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("DISM", "Progress: 100%", "No component store corruption detected.")]
    [InlineData("SFC", "Verificação: 100%", "A Proteção de Recursos do Windows não encontrou nenhuma violação de integridade.")]
    public void IntegrityClassifier_CombinesProgressOnStdoutWithResultOnStderr(string tool, string standardOutput, string standardError)
    {
        string result = WindowsCollectors.ClassifyIntegrityCommandResult(
            tool, 0, standardOutput, standardError: standardError);

        Assert.StartsWith("Verificado sem alterações:", result, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("DISM", "O repositório de componentes informou que corrupção foi detectada.")]
    [InlineData("SFC", "A Proteção de Recursos do Windows encontrou arquivos corrompidos.")]
    public void IntegrityClassifierRecognizesLocalizedProblemResultsWithoutClaimingRepair(string tool, string output)
    {
        string result = WindowsCollectors.ClassifyIntegrityCommandResult(tool, 0, output);

        Assert.StartsWith("Problema detectado:", result, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("nenhum reparo foi executado", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void IntegrityClassifier_ReportsDetectedProblemsAndTimeoutsWithoutRepairClaims()
    {
        string dismIssue = WindowsCollectors.ClassifyIntegrityCommandResult("DISM", 0, "The component store is repairable.");
        string sfcIssue = WindowsCollectors.ClassifyIntegrityCommandResult("SFC", 0, "Windows Resource Protection found integrity violations.");
        string timedOut = WindowsCollectors.ClassifyIntegrityCommandResult("SFC", null, string.Empty, timedOut: true);

        Assert.StartsWith("Problema detectado:", dismIssue, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("Problema detectado:", sfcIssue, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("Inconclusivo:", timedOut, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("nenhum reparo foi executado", dismIssue, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("nenhum reparo foi executado", sfcIssue, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SequentialWizard_NetworkProfiles_And_AiSpecialist_RespectHardwareBounds()
    {
        var laptop = CreateSampleSnapshot(isLaptop: true);
        var laptopSteps = WizardEngine.BuildSequentialSteps(laptop, WizardGoal.GamingCompetitivo);
        var usbStep = laptopSteps.First(s => s.Evaluation.Item.Id == "USB-01");
        Assert.False(usbStep.CanApply);
        var net01Step = laptopSteps.First(s => s.Evaluation.Item.Id == "NET-01");
        Assert.False(net01Step.CanApply);

        foreach (IntelligenceEngine.NetworkContextProfile profile in Enum.GetValues<IntelligenceEngine.NetworkContextProfile>())
        {
            var card = IntelligenceEngine.AnalyzeNetworkEnvironment(laptop, profile);
            Assert.NotEmpty(card.Recommendations);
        }

        var ai = IntelligenceEngine.ConsultHardwareSpecialist(laptop, "Vale desligar USB?", "USB-01");
        Assert.Single(ai.CommandBreakdowns);
        Assert.Contains("Não se aplica", ai.CommandBreakdowns[0].CompatibilityWithThisPc, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("não executa", ai.SafetyBoundaryNotice, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UsbCatalogReflectsKnownActivePlanStateAndKeepsUnknownExplicit()
    {
        SystemSnapshot snapshot = CreateSampleSnapshot();

        CatalogEvaluation alreadyOff = CatalogRepository.Evaluate(snapshot with { UsbSelectiveSuspendAcIndex = 0 })
            .Single(evaluation => evaluation.Item.Id == "USB-01");
        Assert.False(alreadyOff.Needed);
        Assert.Contains("já desligada", alreadyOff.CurrentStateText, StringComparison.OrdinalIgnoreCase);

        CatalogEvaluation on = CatalogRepository.Evaluate(snapshot with { UsbSelectiveSuspendAcIndex = 1 })
            .Single(evaluation => evaluation.Item.Id == "USB-01");
        Assert.True(on.Needed);
        Assert.Contains("ligada", on.CurrentStateText, StringComparison.OrdinalIgnoreCase);

        CatalogEvaluation unknown = CatalogRepository.Evaluate(snapshot with { UsbSelectiveSuspendAcIndex = null })
            .Single(evaluation => evaluation.Item.Id == "USB-01");
        Assert.True(unknown.Needed);
        Assert.Contains("indisponível", unknown.CurrentStateText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OptimizationPrerequisitesUseThePresentGpuAndAvailablePowerPlan()
    {
        var snapshot = CreateSampleSnapshot() with { Gpus = [], HighPerformancePowerPlanAvailable = false };
        var unavailable = CatalogRepository.Evaluate(snapshot).ToDictionary(item => item.Item.Id);
        Assert.False(unavailable["EXM-A2-AMD-FRT"].Applies);
        Assert.False(unavailable["EXM-A2-NV-PREFER-SYSTEM-MEM"].Applies);
        Assert.False(unavailable["EXM-A2-POWER-APPLY"].Applies);

        var amdGpu = new GpuInfo("Radeon RX", "AMD", "", "", true, "", "", "", ConfidenceLevel.Indeterminado, "");
        var available = CatalogRepository.Evaluate(snapshot with { Gpus = [amdGpu], HighPerformancePowerPlanAvailable = true })
            .ToDictionary(item => item.Item.Id);
        Assert.True(available["EXM-A2-AMD-FRT"].Applies);
        Assert.False(available["EXM-A2-NV-PREFER-SYSTEM-MEM"].Applies);
        Assert.True(available["EXM-A2-POWER-APPLY"].Applies);
    }

    [Fact]
    public void LocalConsultantUsesRealSensorStorageAndPresentMonEvidence()
    {
        SystemSnapshot source = CreateSampleSnapshot();
        StorageDiskInfo disk = source.Disks[0] with { TemperatureC = 43, WindowsFailurePredicted = true };
        SystemSnapshot snapshot = source with
        {
            Disks = [disk],
            StorageReliability = [new StorageReliabilityInfo("0", 43, 75, 100, 12, 0, 0, 0, 0, 0, 0, 0, 0, 0)]
        };
        DateTimeOffset capturedAt = DateTimeOffset.UtcNow;
        var sensors = new HardwareSensorSnapshot(capturedAt, true, "Leitura de sensor concluída.",
        [
            new HardwareSensorReading("cpu-temp", "CPU", "Cpu", "CPU Package", "Temperature", 67, 35, 82, "°C", capturedAt, "Teste"),
            new HardwareSensorReading("gpu-clock", "GPU", "GpuNvidia", "Core", "Clock", 1800, 300, 2500, "MHz", capturedAt, "Teste")
        ]);

        var storageReport = IntelligenceEngine.ConsultHardwareSpecialist(snapshot,
            "Meu disco está saudável e qual a temperatura?", sensorSnapshot: sensors);
        var storageFinding = Assert.Single(storageReport.HardwareFindings, finding => finding.Title == "Armazenamento");
        Assert.Contains("43 °C", storageFinding.Observation);
        Assert.Contains("previsão de falha sinalizada", storageFinding.Observation);

        var temperatureReport = IntelligenceEngine.ConsultHardwareSpecialist(snapshot,
            "Como verifico temperaturas e clocks?", sensorSnapshot: sensors);
        var temperatureFinding = Assert.Single(temperatureReport.HardwareFindings, finding => finding.Title == "Temperatura");
        Assert.Contains("CPU Package: 67 °C", temperatureFinding.Observation);

        var run = new FrameRunStats("game.csv", 240, 30, 60, 16.67, 17, 18, 25, 45, 30, 0.5, 15,
            capturedAt, "game.exe", AvgCpuBusyMs: 3, AvgCpuWaitMs: 1);
        BottleneckAssessment assessment = BottleneckAnalyzer.AnalyzePresentMon(run);
        var performanceEvidence = new ConsultationPerformanceEvidence(capturedAt, "game.exe", assessment.Classification,
            assessment.Confidence, assessment.Evidence, assessment.Recommendation, assessment.Limitation);
        var bottleneckReport = IntelligenceEngine.ConsultHardwareSpecialist(snapshot,
            "Meu PC tem algum gargalo?", recentPerformanceEvidence: performanceEvidence);
        Assert.Contains(bottleneckReport.HardwareFindings, finding => finding.Title.StartsWith("Gargalo · captura PresentMon", StringComparison.Ordinal));
        Assert.Contains(bottleneckReport.HardwareFindings, finding => finding.Title == "Rede");
    }

    [Fact]
    public void LocalConsultantOmitsInvalidCpuZeroAndStorageTemperatureThresholds()
    {
        SystemSnapshot snapshot = CreateSampleSnapshot();
        DateTimeOffset capturedAt = DateTimeOffset.UtcNow;
        HardwareSensorReading[] rawReadings =
        [
            new("cpu-load", "AMD Ryzen", "Cpu", "CPU Total", "Load", 18, null, null, "%", capturedAt, "Teste"),
            new("cpu-temp", "AMD Ryzen", "Cpu", "Core (Tctl/Tdie)", "Temperature", 0, null, null, "°C", capturedAt, "Teste"),
            new("ssd-warning", "Ember SSD GD-402", "Storage", "Warning Temperature", "Temperature", 70, null, null, "°C", capturedAt, "Teste"),
            new("ssd-critical", "Ember SSD GD-402", "Storage", "Critical Temperature", "Temperature", 75, null, null, "°C", capturedAt, "Teste"),
            new("gpu-temp", "NVIDIA GeForce RTX 3050", "GpuNvidia", "GPU Core", "Temperature", 49, null, null, "°C", capturedAt, "Teste")
        ];
        HardwareSensorQualityEvaluation quality = HardwareSensorQualityPolicy.Evaluate(rawReadings);
        var sensors = new HardwareSensorSnapshot(capturedAt, true, "Amostra de teste", quality.Readings);

        IntelligenceEngine.AiConsultationReport report = IntelligenceEngine.ConsultHardwareSpecialist(
            snapshot, "Como verifico temperaturas e clocks?", sensorSnapshot: sensors);
        IntelligenceEngine.AiHardwareFinding finding = Assert.Single(report.HardwareFindings, item => item.Title == "Temperatura");

        Assert.Contains("GPU Core: 49 °C", finding.Observation);
        Assert.DoesNotContain("0 °C", finding.Observation);
        Assert.DoesNotContain("Warning Temperature", finding.Observation);
        Assert.DoesNotContain("Critical Temperature", finding.Observation);
    }

    [Fact]
    public void LocalConsultantAnswersCommonStartupAndSensorAvailabilityQuestions()
    {
        SystemSnapshot source = CreateSampleSnapshot();
        HardwareSensorSnapshot unavailableSensors = new(DateTimeOffset.UtcNow, false,
            "Alguns componentes recusaram a leitura; próxima amostra tentará novamente.", Array.Empty<HardwareSensorReading>());

        var sensorReport = IntelligenceEngine.ConsultHardwareSpecialist(source,
            "Por que um sensor não aparece?", sensorSnapshot: unavailableSensors);
        Assert.Contains(sensorReport.HardwareFindings, finding => finding.Title == "Leituras de sensores" &&
            finding.Observation.Contains("próxima amostra tentará novamente", StringComparison.OrdinalIgnoreCase));

        var startupReport = IntelligenceEngine.ConsultHardwareSpecialist(source, "Meu PC demora para iniciar, o que posso verificar?");
        Assert.Contains(startupReport.HardwareFindings, finding => finding.Title == "Inicialização do Windows");
    }

    [Fact]
    public void LocalConsultantKeepsTargetedCpuGpuTestQuestionsOnTopic()
    {
        SystemSnapshot snapshot = CreateSampleSnapshot();

        IntelligenceEngine.AiConsultationReport report = IntelligenceEngine.ConsultHardwareSpecialist(
            snapshot, "Como testo CPU e placa de vídeo?");

        Assert.Empty(report.CommandBreakdowns);
        Assert.Contains(report.HardwareFindings, finding => finding.Title == "Processador");
        Assert.Contains(report.HardwareFindings, finding => finding.Title == "Placa de vídeo");
        Assert.DoesNotContain(report.HardwareFindings, finding => finding.Title is "Rede" or "Memória RAM" or "Armazenamento");
        Assert.DoesNotContain(report.RecommendedNextSteps, step => step.Contains("Interrupt Moderation", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void NetworkIntelligence_AnalyzesBufferbloat_Rss_And_InterruptModeration_ByHardware()
    {
        var desktop = CreateSampleSnapshot(isLaptop: false);
        var comp = IntelligenceEngine.AnalyzeNetworkIntelligence(desktop, IntelligenceEngine.NetworkUseFocus.JogosCompetitivos);
        Assert.Equal("Desktop Ethernet", comp.HardwareClass);
        Assert.Contains(comp.Suggestions, s => s.Id == "NI-INTMOD" && s.ActiveVerdict == "Opcional (Teste A/B)");

        var laptop = CreateSampleSnapshot(isLaptop: true);
        var laptopReport = IntelligenceEngine.AnalyzeNetworkIntelligence(laptop, IntelligenceEngine.NetworkUseFocus.JogosCompetitivos);
        Assert.Contains(laptopReport.Suggestions, s => s.Id == "NI-INTMOD" && s.ActiveVerdict == "Incompatível neste hardware");
    }

    [Fact]
    public void Intelligence_ReportsUnknownNetworkAndRefreshRateInsteadOfInventingDefaults()
    {
        var snapshot = CreateSampleSnapshot();
        var unknownMeasurements = snapshot with
        {
            Monitors = new[] { snapshot.Monitors[0] with { ActiveHz = null } },
            Security = snapshot.Security with { HvciRunning = null, HvciLocked = null },
            NetworkAdapters = new[]
            {
                snapshot.NetworkAdapters[0] with
                {
                    GatewayAvgMs = null,
                    GatewayJitterMs = null,
                    PublicPingMs = null,
                    PacketLossPct = null
                }
            }
        };

        var network = IntelligenceEngine.AnalyzeNetworkEnvironment(
            unknownMeasurements,
            IntelligenceEngine.NetworkContextProfile.DiagnosticoProblema);
        Assert.Contains("desconhecido", network.Diagnosis, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("estável", network.Diagnosis, StringComparison.OrdinalIgnoreCase);

        var networkInsight = IntelligenceEngine.AnalyzeArchitecture(unknownMeasurements)
            .Single(i => i.Subsystem == "Rede");
        Assert.Contains("desconhecido", networkInsight.BottleneckAnalysis, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0% de perda", networkInsight.BottleneckAnalysis, StringComparison.OrdinalIgnoreCase);

        var networkReport = IntelligenceEngine.AnalyzeNetworkIntelligence(
            unknownMeasurements, IntelligenceEngine.NetworkUseFocus.JogosCompetitivos);
        Assert.Contains("desconhecida", networkReport.LatencyIsolationSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("LAN limpa", networkReport.LatencyIsolationSummary, StringComparison.OrdinalIgnoreCase);
        var networkItems = CatalogRepository.Evaluate(unknownMeasurements).ToDictionary(x => x.Item.Id);
        Assert.Equal("autotuninglevel=Indeterminado", networkItems["NET-03"].CurrentStateText);
        Assert.Equal("MTU=Indeterminada", networkItems["NET-04"].CurrentStateText);
        var unknownHvci = CatalogRepository.Evaluate(unknownMeasurements).Single(x => x.Item.Id == "EXP-01");
        Assert.False(unknownHvci.Applies);
        Assert.Contains("indisponível", unknownHvci.ReasonIfNot, StringComparison.OrdinalIgnoreCase);

        var displayInsight = IntelligenceEngine.AnalyzeArchitecture(unknownMeasurements)
            .Single(i => i.Subsystem == "Display & VRR");
        Assert.Contains("não está disponível", displayInsight.BottleneckAnalysis, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("144", displayInsight.Recommendation);

        var vrrPlan = IntelligenceEngine.BuildGoalProfilePlan(unknownMeasurements, GoalProfile.CompetitiveVrr);
        Assert.Contains("não foi detectada", vrrPlan.Objective, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Confirme a frequência ativa", vrrPlan.FrameCapAdvice, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("141 FPS", vrrPlan.FrameCapAdvice, StringComparison.OrdinalIgnoreCase);
    }
}
