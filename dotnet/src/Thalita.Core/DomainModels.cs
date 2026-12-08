using System.Numerics;

namespace Thalita.Core;

public enum OperationalMode
{
    Diagnostico,
    Simulacao,
    AplicacaoReal,
    Reversao,
    Benchmark
}

public enum EvidenceGrade { A, B, C, D, E, NaoAplicavel }
public enum RiskLevel { Baixo, Medio, Alto, Critico, Experimental }
public enum ConfidenceLevel { Alta, Media, Baixa, Indeterminado }
public enum PreflightSeverity { Normal, Attention, Critical, Threat }
public enum DataProvenance { Declarado, Detectado, Inferido, Medido, NaoDisponivel }

public sealed record WindowsInfo(
    string Caption,
    int Build,
    string DisplayVersion,
    string EditionKind,
    string OsArch,
    bool IsWin11,
    bool PolicySupported,
    bool ConsumerPolicySupported,
    bool ManagedDomainOrEntra,
    string SupportState
);

public sealed record CpuInfo(
    string Name,
    string Vendor,
    string Arch,
    string MicroArch,
    int Cores,
    int Threads,
    long L3CacheKB,
    int MaxClockMHz,
    bool IsX3D,
    bool IsDualCcdX3D,
    bool IsIntelHybrid,
    ConfidenceLevel HybridConfidence,
    bool Amd3DVCacheServiceRunning
)
{
    /// <summary>WMI L2 cache capacity in KB; null means the provider did not report it.</summary>
    public int? L2CacheKB { get; init; }
    /// <summary>Frequency reported by WMI at inventory time, not continuous telemetry.</summary>
    public int? CurrentClockMHz { get; init; }
}

public sealed record MemoryDimm(
    string Slot,
    double CapacityGB,
    string MemoryType,
    int RatedMTs,
    int ConfiguredMTs,
    string Manufacturer,
    string PartNumber
);

public sealed record GpuInfo(
    string Name,
    string Vendor,
    string DeviceId,
    string SubsystemId,
    bool IsDiscrete,
    string DriverVersion,
    string WddmVersion,
    string RebarState,
    ConfidenceLevel RebarConfidence,
    string HagsState)
{
    /// <summary>DXGI adapter capacity, not current VRAM usage. Null means unavailable.</summary>
    public ulong? DedicatedVideoMemoryBytes { get; init; }
    public ulong? DedicatedSystemMemoryBytes { get; init; }
    public ulong? SharedSystemMemoryBytes { get; init; }
    public uint? AdapterRevision { get; init; }
    public string? DxgiDescription { get; init; }
    public string DxgiStatus { get; init; } = "Indisponível";
    /// <summary>Highest Direct3D 12 feature level accepted by the Windows runtime for this adapter; null means unavailable.</summary>
    public string? Direct3D12FeatureLevel { get; init; }
    public string Direct3D12Status { get; init; } = "Indisponível";
    /// <summary>Windows WMI signature status for one exact PnP device ID; null means unavailable or ambiguous.</summary>
    public bool? DriverIsSigned { get; init; }
    public string? DriverSigner { get; init; }
}

public sealed record StorageDiskInfo(
    string Id,
    string Model,
    string BusType,
    string MediaType,
    string HealthStatus,
    double SizeGB,
    string Firmware,
    double? TemperatureC,
    bool IsSystemDisk
)
{
    /// <summary>False when the provider did not report a reliable capacity value.</summary>
    public bool SizeAvailable { get; init; }

      /// <summary>Explains why the read-only Windows temperature query did not return a current value.</summary>
      public string? TemperatureReadStatus { get; init; }

    /// <summary>PhysicalDrive number only when mapped unambiguously through the Windows storage provider.</summary>
    public int? PhysicalDriveNumber { get; init; }

    /// <summary>Windows SMART failure prediction for this read; false does not prove that the disk is healthy.</summary>
    public bool? WindowsFailurePredicted { get; init; }
}

/// <summary>A current, source-labeled storage temperature sample; missing values remain unavailable.</summary>
public sealed record StorageTemperatureSample(
    string DeviceId,
    double? TemperatureC,
    string Source,
    string Status,
    DateTimeOffset CapturedAtUtc);

/// <summary>Reliability counters supplied by the Windows storage provider; null means unavailable.</summary>
public sealed record StorageReliabilityInfo(
    string DeviceId,
    int? TemperatureC,
    int? TemperatureMaxC,
    ulong? PowerOnHours,
    int? WearPercent,
    ulong? ReadErrorsTotal,
    ulong? ReadErrorsCorrected,
    ulong? ReadErrorsUncorrected,
    ulong? WriteErrorsTotal,
    ulong? WriteErrorsCorrected,
    ulong? WriteErrorsUncorrected,
    ulong? ReadLatencyMaxMs,
    ulong? WriteLatencyMaxMs,
    ulong? FlushLatencyMaxMs
)
{
    /// <summary>Read-only device counters; null means the storage provider did not report them.</summary>
    public uint? StartStopCycleCount { get; init; }
    public uint? StartStopCycleCountMax { get; init; }
    public uint? LoadUnloadCycleCount { get; init; }
    public uint? LoadUnloadCycleCountMax { get; init; }
    public string? ManufactureDate { get; init; }
}

[Flags]
public enum NvmeCriticalWarningBits : byte
{
    None = 0,
    AvailableSpareBelowThreshold = 1 << 0,
    TemperatureOutsideThreshold = 1 << 1,
    ReliabilityDegraded = 1 << 2,
    ReadOnlyMedia = 1 << 3,
    VolatileMemoryBackupFailed = 1 << 4
}

/// <summary>NVMe SMART/Health log values; absent fields remain null and are never treated as healthy.</summary>
public sealed record NvmeSmartHealthInfo(
    string DeviceId,
    DateTimeOffset CapturedAtUtc,
    NvmeCriticalWarningBits CriticalWarningBits,
    int? TemperatureC,
    byte? AvailableSparePercent,
    byte? AvailableSpareThresholdPercent,
    byte? PercentageUsed,
    BigInteger? PowerOnHours,
    BigInteger? MediaErrors,
    BigInteger? ErrorInfoLogEntryCount);

/// <summary>One ATA SMART attribute exactly as reported by the device; raw encoding may be vendor-specific.</summary>
public sealed record AtaSmartAttribute(byte Id, byte CurrentValue, byte WorstValue, ulong RawValue, byte? Threshold);

/// <summary>ATA SMART data and optional device-supplied thresholds. Null threshold state means unavailable.</summary>
public sealed record AtaSmartHealthInfo(
    string DeviceId,
    DateTimeOffset CapturedAtUtc,
    IReadOnlyList<AtaSmartAttribute> Attributes,
    bool? ThresholdExceeded);

/// <summary>A Windows logical volume. PhysicalDiskIds is populated only when the storage provider can correlate it.</summary>
public sealed record SystemVolumeInfo(
    string DeviceId,
    string Label,
    string FileSystem,
    int DriveType,
    string Kind,
    ulong? TotalBytes,
    ulong? FreeBytes,
    bool IsSystemVolume,
    string? ProviderName,
    IReadOnlyList<string> PhysicalDiskIds
);

public sealed record MonitorInfo(
    string Manufacturer,
    string Name,
    string Serial,
    string Resolution,
    int? ActiveHz,
    string ConnectionType,
    string VrrDeclared,
    string VrrActive,
    string HdrState,
    bool EdidAvailable
);

public sealed record NetworkSummary(
    string AdapterName,
    string Kind,
    string LinkSpeed,
    string DriverVersion,
    bool? RssEnabled,
    double? GatewayAvgMs,
    double? GatewayJitterMs,
    double? PublicPingMs,
    double? PacketLossPct,
    bool? EeeEnabled = null,
    bool? RscEnabled = null,
    string? InterruptModeration = null,
    int? Mtu = null,
    string? TcpAutoTuning = null,
    string? ActiveDnsServers = null,
    string? OffloadsSummary = null,
    string? RxTxBuffers = null,
    double? LoadedGatewayMs = null,
    double? LoadedPublicPingMs = null,
    double? BufferbloatDeltaMs = null,
    int? RssMaxQueues = null,
    bool? InterruptModerationSupported = null
);

public sealed record PeripheralDevice(
    string DeviceClass,
    string FriendlyName,
    string Status,
    string HardwareId,
    bool IsPhantom
);

public sealed record StartupEntry(
    string Id,
    string Name,
    string Publisher,
    string Scope,
    bool Enabled,
    bool CriticalProtected
)
{
    public const string RegistryRunSource = "RegistryRun";
    public const string UserStartupFolderSource = "UserStartupFolder";
    public const string CommonStartupFolderSource = "CommonStartupFolder";
    public const string WindowsServiceSource = "WindowsService";
    public const string ScheduledTaskSource = "ScheduledTask";

    /// <summary>Raw command or registry data, available only for the current user's Run entries.</summary>
    public string? Command { get; init; }
    /// <summary>Exact registry value name used for safe compare-before-change operations.</summary>
    public string? RegistryValueName { get; init; }
    /// <summary>Original registry value type. Only REG_SZ and REG_EXPAND_SZ can be managed.</summary>
    public string? RegistryValueKind { get; init; }
    /// <summary>Identifies which reversible startup store owns this entry.</summary>
    public string SourceType { get; init; } = RegistryRunSource;
    /// <summary>Local path for a startup-folder item; never included in exported reports.</summary>
    public string? FilePath { get; init; }
    /// <summary>SHA-256 of the exact startup-folder file content observed by the inventory.</summary>
    public string? ContentSha256 { get; init; }
    /// <summary>Service name from the Service Control Manager; never a command or path.</summary>
    public string? ServiceName { get; init; }
    /// <summary>Observed service startup mode, separate from its current running state.</summary>
    public string? ServiceStartMode { get; init; }
    public bool? ServiceIsRunning { get; init; }
    public string? ServiceManagementNote { get; init; }
    public string? TaskPath { get; init; }
    public string? TaskExecutablePath { get; init; }
    public string? TaskAuthor { get; init; }
    public string? TaskIdentitySha256 { get; init; }
    /// <summary>Whether the current implementation supports safe management of this entry.</summary>
    public bool CanManage { get; init; } = true;
}

public sealed record SecuritySnapshot(
    bool? HvciRunning,
    bool? HvciLocked,
    string SecureBootState,
    string TpmState,
    bool DefenderAvailable,
    bool DefenderActive,
    string DefenderMode,
    bool RealTimeProtection,
    int ActiveThreatsCount,
    int FailedRemediationCount
);

public sealed record SystemSnapshot(
    DateTimeOffset CapturedAtUtc,
    bool IsLaptop,
    bool IsVm,
    string MachineModel,
    string Motherboard,
    string BiosVersion,
    double RamTotalGB,
    IReadOnlyList<MemoryDimm> Dimms,
    WindowsInfo Windows,
    CpuInfo Cpu,
    IReadOnlyList<GpuInfo> Gpus,
    IReadOnlyList<StorageDiskInfo> Disks,
    double? SystemDriveFreeGB,
    int? TrimNtfsDisabled,
    string ActivePowerPlanGuid,
    string ActivePowerPlanName,
    bool ActivePowerPlanIsStock,
    bool? GameModeEnabled,
    bool? GameDvrBackgroundEnabled,
    int? HagsRegValue,
    SecuritySnapshot Security,
    IReadOnlyList<MonitorInfo> Monitors,
    IReadOnlyList<NetworkSummary> NetworkAdapters,
    IReadOnlyList<PeripheralDevice> Peripherals,
    IReadOnlyList<StartupEntry> StartupEntries
)
{
    public IReadOnlyList<StorageReliabilityInfo> StorageReliability { get; init; } = Array.Empty<StorageReliabilityInfo>();
    public IReadOnlyList<NvmeSmartHealthInfo> NvmeHealth { get; init; } = Array.Empty<NvmeSmartHealthInfo>();
    public IReadOnlyList<AtaSmartHealthInfo> AtaSmartHealth { get; init; } = Array.Empty<AtaSmartHealthInfo>();
    public IReadOnlyList<SystemVolumeInfo> Volumes { get; init; } = Array.Empty<SystemVolumeInfo>();
    /// <summary>Describes which storage health sources returned data for this snapshot.</summary>
    public string StorageReadStatus { get; init; } = "Esta cópia do inventário não contém o diagnóstico da coleta de saúde.";
    public IReadOnlyList<StartupEntry> StartupServices { get; init; } = Array.Empty<StartupEntry>();
    public IReadOnlyList<StartupEntry> StartupScheduledTasks { get; init; } = Array.Empty<StartupEntry>();
    /// <summary>AC USB selective-suspend index from the active power scheme; 0=off, 1=on, null=unavailable.</summary>
    public int? UsbSelectiveSuspendAcIndex { get; init; }

    // Policy values are nullable so “not configured” remains distinct from an explicit value.
    public int? WidgetsPolicyValue { get; init; }
    public int? DeliveryOptimizationPolicyValue { get; init; }
    public int? DriverUpdatePolicyValue { get; init; }
    public int? NcsiActiveProbing { get; init; }
    public int? MmcssSystemResponsiveness { get; init; }
    public int? FastStartupEnabled { get; init; }
    public int? MpoOverlayTestMode { get; init; }
    public bool? HighPerformancePowerPlanAvailable { get; init; }
    public string? MouseAccelerationSetting { get; init; }
    public int? TransparencyEnabled { get; init; }
}

public sealed record CatalogItem(
    string Id,
    string Name,
    string Category,
    string Objective,
    string TargetSystemPath,
    string CompatibleHardware,
    string CompatibleWindows,
    string ApplyMethod,
    string RollbackMethod,
    string Dependencies,
    RiskLevel Risk,
    EvidenceGrade FuncEvidence,
    EvidenceGrade GainEvidence,
    string ExpectedBenefit,
    string SideEffects,
    bool RequiresReboot,
    bool RequiresBenchmark,
    string? PlainSummary = null,
    string? CommandPreview = null
);

public sealed record CatalogEvaluation(
    CatalogItem Item,
    bool Applies,
    string? ReasonIfNot,
    bool Needed,
    string CurrentStateText
)
{
    /// <summary>True only when this snapshot contains a concrete, interpretable reading for the item's current state.</summary>
    public bool StateKnown { get; init; }
}

public sealed record BlockedTweak(
    string Id,
    string Name,
    string ReasonBlocked,
    RiskLevel Risk,
    EvidenceGrade Evidence,
    string ExceptionCondition
);

public sealed record LegacyRepair(
    string Id,
    string Name,
    bool HasAssistedRepair,
    string Note
);

public sealed record PreflightReport(
    DateTimeOffset TimestampUtc,
    DateTimeOffset LastBootUtc,
    PreflightSeverity Severity,
    bool DefenderAvailable,
    bool DefenderActive,
    bool RealTimeEnabled,
    int ActiveThreatsCount,
    IReadOnlyList<string> Diagnostics
);

public sealed record TermsSection(
    string Id,
    string Title,
    string Summary
);

public sealed record TermsAcceptanceRecord(
    bool Accepted,
    string Version,
    DateTimeOffset TimestampUtc,
    string MachineName
)
{
    /// <summary>SHA-256 of the exact terms text + version at acceptance time; mismatch => reacceptance.</summary>
    public string? TermsHash { get; init; }
    /// <summary>Schema version of the record format.</summary>
    public int SchemaVersion { get; init; } = 1;
    /// <summary>Which user accepted (machine-level recording still records who accepted).</summary>
    public string? UserName { get; init; }
}

public enum IntegrityGateStatus
{
    Pending,
    VerifiedNormal,
    VerifiedAttention,
    VerifiedCritical,
    SkippedWithRisk,
    Cancelled
}

public sealed record IntegrityGateState(
    IntegrityGateStatus Status,
    DateTimeOffset? TimestampUtc,
    string Summary,
    bool RiskAcknowledged,
    bool HardSafetyBlocksPreserved
);

public enum WizardGoal
{
    GamingCompetitivo,
    BaixaLatencia,
    Equilibrado,
    ProdutividadeEstavel,
    LimpezaSeguro
}

public enum WizardStepDecision
{
    Pending,
    Applied,
    Simulated,
    Declined,
    Skipped,
    Blocked
}

public sealed record SequentialWizardStep(
    int StepNumber,
    int TotalSteps,
    CatalogEvaluation Evaluation,
    string PlainTitle,
    string WhyRecommended,
    string ExpectedBenefit,
    string RisksAndSideEffects,
    string CompatibilityText,
    string EvidenceSummary,
    string TechnicalCommand,
    string RollbackCommand,
    bool RequiresReboot,
    bool CanApply
);

public sealed class SessionModeLock
{
    private readonly object _gate = new();
    public OperationalMode CurrentMode { get; private set; } = OperationalMode.Simulacao;
    public bool TransactionInProgress { get; private set; }

    public void SetMode(OperationalMode mode)
    {
        lock (_gate)
        {
            if (TransactionInProgress)
                throw new InvalidOperationException("Não é possível alterar o modo operacional durante uma transação ativa.");
            CurrentMode = mode;
        }
    }

    public OperationalMode BeginTransactionSnapshot()
    {
        lock (_gate)
        {
            if (TransactionInProgress)
                throw new InvalidOperationException("Outra transação já está em andamento.");
            TransactionInProgress = true;
            return CurrentMode;
        }
    }

    public void EndTransaction()
    {
        lock (_gate)
        {
            TransactionInProgress = false;
        }
    }
}
