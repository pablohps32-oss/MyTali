using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Thalita.Core;
using Thalita.SecurityCore;

namespace Thalita.WindowsIntegration;

public sealed record CleanupCategoryReport(
    string Category,
    string Path,
    int FileCount,
    long TotalBytes,
    string WasteClassification,
    IReadOnlyList<string> SampleFiles
);

public sealed record HealthCheckSummary(
    bool DimsScanAttempted,
    string DimsStatus,
    bool SfcVerifyAttempted,
    string SfcStatus,
    double? SystemDriveFreeGB,
    bool? FreeSpaceOk,
    bool ServicesHealthy = true,
    string ServicesSummary = "Serviços essenciais ativos",
    bool PendingRebootDetected = false,
    string SecurityCenterStatus = "Normal"
);

public sealed record WindowsStorageInventory(
    IReadOnlyList<StorageDiskInfo> Disks,
    IReadOnlyList<StorageReliabilityInfo> Reliability,
    IReadOnlyList<SystemVolumeInfo> Volumes,
    double? SystemDriveFreeGb)
{
    public IReadOnlyList<NvmeSmartHealthInfo> NvmeHealth { get; init; } = Array.Empty<NvmeSmartHealthInfo>();
    public IReadOnlyList<AtaSmartHealthInfo> AtaSmartHealth { get; init; } = Array.Empty<AtaSmartHealthInfo>();
    public IReadOnlyList<StorageTemperatureSample> CurrentTemperatures { get; init; } = Array.Empty<StorageTemperatureSample>();
    public string ReadStatus { get; init; } = "A coleta de saúde não informou o resultado dos provedores.";
}

public sealed record WindowsStorageReliabilityReadResult(
    IReadOnlyDictionary<string, StorageReliabilityInfo> Counters,
    string Status);

public static class WindowsCollectors
{
    /// <summary>Reads the dynamic Windows storage reliability provider for live temperature updates.</summary>
    public static WindowsStorageReliabilityReadResult ReadCurrentStorageReliabilityCounters()
    {
        var counters = new Dictionary<string, StorageReliabilityInfo>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows())
            return new WindowsStorageReliabilityReadResult(counters, "A leitura de armazenamento ao vivo requer Windows.");

        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(
                "SELECT DeviceId, Temperature FROM MSFT_StorageReliabilityCounter"));
            foreach (ManagementObject mo in searcher.Get())
            {
                string? deviceId = mo["DeviceId"]?.ToString();
                if (string.IsNullOrWhiteSpace(deviceId)) continue;
                counters[deviceId] = new StorageReliabilityInfo(
                    deviceId, ReadInt(mo, "Temperature"), null, null, null,
                    null, null, null, null, null, null, null, null, null);
            }

            return counters.Count > 0
                ? new WindowsStorageReliabilityReadResult(counters, "Temperatura atual consultada ao provedor de confiabilidade do Windows.")
                : new WindowsStorageReliabilityReadResult(counters, "O provedor de confiabilidade do Windows não retornou temperatura nesta amostra.");
        }
        catch (ManagementException ex)
        {
            return new WindowsStorageReliabilityReadResult(counters,
                DescribeStorageReliabilityQueryFailure(ex.ErrorCode));
        }
        catch (UnauthorizedAccessException)
        {
            return new WindowsStorageReliabilityReadResult(counters,
                "O Windows negou acesso de leitura ao provedor de confiabilidade de armazenamento.");
        }
        catch (Exception ex)
        {
            return new WindowsStorageReliabilityReadResult(counters,
                $"A consulta ao provedor de confiabilidade do Windows falhou ({ex.GetType().Name}).");
        }
    }

    public static string DescribeStorageReliabilityQueryFailure(ManagementStatus errorCode)
    {
        string explanation = errorCode.ToString() switch
        {
            "AccessDenied" => "O Windows negou a consulta de leitura.",
            "InvalidNamespace" => "O namespace do provedor de armazenamento não está disponível.",
            "InvalidClass" => "O provedor não publicou a classe de confiabilidade neste computador.",
            "InvalidQuery" or "InvalidQueryType" or "InvalidParameter" => "O provedor recusou a consulta solicitada.",
            "ProviderNotFound" or "ProviderLoadFailure" or "InvalidProviderRegistration" => "O provedor de armazenamento não pôde ser carregado pelo Windows.",
            "ProviderFailure" or "InitializationFailure" or "NotAvailable" => "O controlador ou driver não conseguiu fornecer os contadores nesta amostra.",
            _ => "O Windows não concluiu a consulta ao provedor."
        };

        return $"A consulta ao provedor de confiabilidade do Windows falhou ({errorCode}). {explanation}";
    }

    public static SystemSnapshot CollectFullSnapshot(PreflightReport? preflight = null, bool includeScheduledStartupTasks = false)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Coleta real WMI/CIM requer Windows 11.");

        // A segurança do Defender é consultada uma única vez e reutilizada no snapshot.
        preflight ??= RunPreflightCheck();

        var win = CollectWindowsInfo();
        var (machineModel, isLaptop, isVm, ramTotalGb) = CollectComputerSystem();
        var (mobo, bios) = CollectBoardAndBios();
        var cpu = CollectCpuInfo();
        var dimms = CollectMemoryDimms();
        var gpus = CollectGpus();
        var storage = CollectStorageInventory();
        var disks = storage.Disks;
        double? freeGb = storage.SystemDriveFreeGb;
        int? trimDisabled = QueryTrimDisabled();
        var (planGuid, planName, isStockPlan) = QueryActivePowerPlan();
        bool? gameMode = ReadRegDword(@"HKCU\Software\Microsoft\GameBar", "AutoGameModeEnabled") switch
        {
            1 => true,
            0 => false,
            _ => null
        };
        bool? gameDvr = ReadRegDword(@"HKCU\Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled") switch
        {
            1 => true,
            0 => false,
            _ => null
        };
        int? hags = ReadRegDword(@"HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode");
        var security = CollectSecuritySnapshot(preflight);
        var monitors = CollectMonitors();
        var nets = CollectNetworkAdapters();
        var peripherals = CollectPeripherals();
        var startups = CollectStartupEntries();

        return new SystemSnapshot(
            DateTimeOffset.UtcNow,
            isLaptop,
            isVm,
            machineModel,
            mobo,
            bios,
            ramTotalGb,
            dimms,
            win,
            cpu,
            gpus,
            disks,
            freeGb,
            trimDisabled,
            planGuid,
            planName,
            isStockPlan,
            gameMode,
            gameDvr,
            hags,
            security,
            monitors,
            nets,
            peripherals,
            startups
        )
        {
            StorageReliability = storage.Reliability,
            NvmeHealth = storage.NvmeHealth,
            AtaSmartHealth = storage.AtaSmartHealth,
            Volumes = storage.Volumes,
            StorageReadStatus = storage.ReadStatus,
            UsbSelectiveSuspendAcIndex = WindowsPowerPlanStateReader.TryReadUsbSelectiveSuspendAcIndex(),
            StartupServices = WindowsServiceStartupManager.ReadEntries(),
            StartupScheduledTasks = includeScheduledStartupTasks
                ? ScheduledTaskStartupManager.ReadEntries()
                : Array.Empty<StartupEntry>(),
            WidgetsPolicyValue = ReadRegDword(
                @"HKLM\SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests"),
            DeliveryOptimizationPolicyValue = ReadRegDword(
                @"HKLM\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode"),
            DriverUpdatePolicyValue = ReadRegDword(
                @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "ExcludeWUDriversInQualityUpdate"),
            NcsiActiveProbing = ReadRegDword(
                @"HKLM\SYSTEM\CurrentControlSet\Services\NlaSvc\Parameters\Internet", "EnableActiveProbing"),
            MmcssSystemResponsiveness = ReadRegDword(
                @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness"),
            FastStartupEnabled = ReadRegDword(
                @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled"),
            MpoOverlayTestMode = ReadRegDword(
                @"HKLM\SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode"),
            HighPerformancePowerPlanAvailable = QueryHighPerformancePowerPlan(),
            MouseAccelerationSetting = ReadRegString(@"HKCU\Control Panel\Mouse", "MouseSpeed"),
            TransparencyEnabled = ReadRegDword(
                @"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency")
        };
    }

    private static WindowsInfo CollectWindowsInfo()
    {
        string caption = "Windows";
        int build = Environment.OSVersion.Version.Build;
        string arch = RuntimeInformation.OSArchitecture.ToString();

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Caption, BuildNumber, OSArchitecture FROM Win32_OperatingSystem");
            foreach (ManagementObject mo in searcher.Get())
            {
                caption = mo["Caption"]?.ToString() ?? caption;
                if (int.TryParse(mo["BuildNumber"]?.ToString(), out int b)) build = b;
                arch = mo["OSArchitecture"]?.ToString() ?? arch;
                break;
            }
        }
        catch { }

        string displayVersion = ReadRegString(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion") ?? "-";
        string editionId = ReadRegString(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID") ?? "Unknown";
        bool isHome = editionId.Contains("Home", StringComparison.OrdinalIgnoreCase);
        bool isWin11 = build >= 22000;
        bool policySupported = !isHome;

        bool managed = false;
        try
        {
            using var cs = new ManagementObjectSearcher("SELECT PartOfDomain FROM Win32_ComputerSystem");
            foreach (ManagementObject mo in cs.Get())
            {
                managed = Convert.ToBoolean(mo["PartOfDomain"] ?? false);
                break;
            }
        }
        catch { }

        string support = build switch
        {
            >= 26100 => "Windows 11 24H2/25H2 — Suporte ativo",
            >= 22631 => "Windows 11 23H2 — Suporte ativo",
            >= 22621 => "Windows 11 22H2 — Fim de ciclo em edições consumidor; recomenda-se atualização",
            >= 22000 => "Windows 11 21H2 — Sem suporte",
            _ => "Sistema anterior ao Windows 11"
        };

        return new WindowsInfo(caption, build, displayVersion, editionId, arch, isWin11, policySupported, policySupported, managed, support);
    }

    private static (string Model, bool IsLaptop, bool IsVm, double RamGb) CollectComputerSystem()
    {
        string model = "PC Windows 11";
        bool isVm = false;
        double ramGb = 0;
        bool isLaptop = false;

        try
        {
            using var cs = new ManagementObjectSearcher("SELECT Manufacturer, Model, TotalPhysicalMemory FROM Win32_ComputerSystem");
            foreach (ManagementObject mo in cs.Get())
            {
                string mfg = mo["Manufacturer"]?.ToString() ?? "";
                string mdl = mo["Model"]?.ToString() ?? "";
                model = $"{mfg} {mdl}".Trim();
                isVm = model.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                    || model.Contains("VMware", StringComparison.OrdinalIgnoreCase)
                    || model.Contains("QEMU", StringComparison.OrdinalIgnoreCase)
                    || model.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase);
                if (ulong.TryParse(mo["TotalPhysicalMemory"]?.ToString(), out ulong bytes))
                    ramGb = Math.Round(bytes / (1024.0 * 1024.0 * 1024.0), 1);
                break;
            }

            using var enc = new ManagementObjectSearcher("SELECT ChassisTypes FROM Win32_SystemEnclosure");
            foreach (ManagementObject mo in enc.Get())
            {
                if (mo["ChassisTypes"] is ushort[] types)
                    isLaptop = types.Any(t => t is 8 or 9 or 10 or 11 or 12 or 14 or 18 or 21 or 30 or 31 or 32);
                break;
            }
        }
        catch { }

        return (model, isLaptop, isVm, ramGb);
    }

    private static (string Mobo, string Bios) CollectBoardAndBios()
    {
        string mobo = "Placa-mãe não informada";
        string bios = "BIOS não informada";
        try
        {
            using var bb = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard");
            foreach (ManagementObject mo in bb.Get())
            {
                mobo = $"{mo["Manufacturer"]} {mo["Product"]}".Trim();
                break;
            }
            using var bs = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS");
            foreach (ManagementObject mo in bs.Get())
            {
                bios = $"{mo["SMBIOSBIOSVersion"]}".Trim();
                break;
            }
        }
        catch { }
        return (mobo, bios);
    }

    private static CpuInfo CollectCpuInfo()
    {
        string name = "CPU Desconhecida";
        string vendor = "Unknown";
        int cores = Environment.ProcessorCount;
        int threads = Environment.ProcessorCount;
        long l3Kb = 0;
        int? l2Kb = null;
        int? currentClock = null;
        int maxClock = 0;
        string arch = RuntimeInformation.OSArchitecture.ToString();

        try
        {
            using var ps = new ManagementObjectSearcher("SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, L2CacheSize, L3CacheSize, CurrentClockSpeed, MaxClockSpeed FROM Win32_Processor");
            foreach (ManagementObject mo in ps.Get())
            {
                name = mo["Name"]?.ToString()?.Trim() ?? name;
                string mfg = mo["Manufacturer"]?.ToString() ?? "";
                vendor = mfg.Contains("AMD", StringComparison.OrdinalIgnoreCase) ? "AMD"
                    : mfg.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? "Intel"
                    : mfg.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase) ? "Qualcomm"
                    : mfg;
                cores = Convert.ToInt32(mo["NumberOfCores"] ?? cores);
                threads = Convert.ToInt32(mo["NumberOfLogicalProcessors"] ?? threads);
                int reportedL2 = Convert.ToInt32(mo["L2CacheSize"] ?? 0);
                if (reportedL2 > 0) l2Kb = reportedL2;
                l3Kb = Convert.ToInt64(mo["L3CacheSize"] ?? 0);
                int reportedCurrentClock = Convert.ToInt32(mo["CurrentClockSpeed"] ?? 0);
                if (reportedCurrentClock > 0) currentClock = reportedCurrentClock;
                maxClock = Convert.ToInt32(mo["MaxClockSpeed"] ?? 0);
                break;
            }
        }
        catch { }

        bool isX3d = name.Contains("X3D", StringComparison.OrdinalIgnoreCase);
        bool isDualCcdX3d = isX3d && cores >= 12;
        bool isIntelHybrid = vendor == "Intel" && (name.Contains("12th") || name.Contains("13th") || name.Contains("14th") || name.Contains("Core Ultra") || name.Contains("i5-12") || name.Contains("i7-12") || name.Contains("i9-12") || name.Contains("i5-13") || name.Contains("i7-13") || name.Contains("i9-13") || name.Contains("i5-14") || name.Contains("i7-14") || name.Contains("i9-14"));
        bool amd3dSvc = IsServiceRunning("amd3dvcacheSvc");

        string micro = vendor == "AMD" ? "Zen (Ryzen)"
            : vendor == "Intel" ? (isIntelHybrid ? "Hybrid P+E" : "x86-64")
            : arch;

        return new CpuInfo(name, vendor, arch, micro, cores, threads, l3Kb, maxClock, isX3d, isDualCcdX3d, isIntelHybrid,
            isIntelHybrid ? ConfidenceLevel.Alta : ConfidenceLevel.Media, amd3dSvc)
        {
            L2CacheKB = l2Kb,
            CurrentClockMHz = currentClock
        };
    }

    private static IReadOnlyList<MemoryDimm> CollectMemoryDimms()
    {
        var list = new List<MemoryDimm>();
        try
        {
            using var ms = new ManagementObjectSearcher("SELECT DeviceLocator, Capacity, SMBIOSMemoryType, Speed, ConfiguredClockSpeed, Manufacturer, PartNumber FROM Win32_PhysicalMemory");
            foreach (ManagementObject mo in ms.Get())
            {
                double capGb = ulong.TryParse(mo["Capacity"]?.ToString(), out ulong b) ? Math.Round(b / (1024.0 * 1024.0 * 1024.0), 1) : 0;
                int smType = Convert.ToInt32(mo["SMBIOSMemoryType"] ?? 0);
                string memType = smType switch { 26 => "DDR4", 34 => "DDR5", _ => $"SMBIOS:{smType}" };
                int rated = Convert.ToInt32(mo["Speed"] ?? 0);
                int cfg = Convert.ToInt32(mo["ConfiguredClockSpeed"] ?? rated);
                list.Add(new MemoryDimm(
                    mo["DeviceLocator"]?.ToString() ?? "-",
                    capGb,
                    memType,
                    rated,
                    cfg,
                    mo["Manufacturer"]?.ToString()?.Trim() ?? "-",
                    mo["PartNumber"]?.ToString()?.Trim() ?? "-"
                ));
            }
        }
        catch { }
        return list;
    }

    private static IReadOnlyList<GpuInfo> CollectGpus()
    {
        var list = new List<GpuInfo>();
        DxgiAdapterInventoryReadResult dxgiRead = DxgiAdapterInventory.CollectWithStatus();
        IReadOnlyList<DxgiAdapterMemoryInfo> dxgiAdapters = dxgiRead.Adapters;
        IReadOnlyDictionary<string, GpuDriverSignatureInfo> driverSignatures = CollectGpuDriverSignatures();
        int? hagsVal = ReadRegDword(@"HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode");
        string hagsText = hagsVal == 2 ? "Ligado (2)" : hagsVal == 1 ? "Desligado (1)" : "Padrão do sistema";

        try
        {
            using var gs = new ManagementObjectSearcher("SELECT Name, AdapterCompatibility, PNPDeviceID, DriverVersion FROM Win32_VideoController");
            foreach (ManagementObject mo in gs.Get())
            {
                string name = mo["Name"]?.ToString() ?? "Adaptador de Vídeo";
                string pnp = mo["PNPDeviceID"]?.ToString() ?? "";
                string drv = mo["DriverVersion"]?.ToString() ?? "-";
                string vendor = pnp.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase) ? "NVIDIA"
                    : pnp.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase) ? "AMD"
                    : pnp.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase) ? "Intel"
                    : mo["AdapterCompatibility"]?.ToString() ?? "Unknown";

                bool isDiscrete = (vendor == "NVIDIA" && !name.Contains("Basic", StringComparison.OrdinalIgnoreCase))
                    || (vendor == "AMD" && name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase))
                    || (vendor == "Intel" && name.Contains("Arc", StringComparison.OrdinalIgnoreCase));

                DxgiAdapterMemoryInfo? dxgi = DxgiAdapterInventory.MatchByPnpDeviceId(pnp, dxgiAdapters);
                driverSignatures.TryGetValue(pnp, out GpuDriverSignatureInfo? signature);
                list.Add(new GpuInfo(
                    name, vendor, pnp, pnp, isDiscrete, drv, "Indisponível",
                    "Indisponível", ConfidenceLevel.Indeterminado, hagsText)
                {
                    DedicatedVideoMemoryBytes = dxgi?.DedicatedVideoMemoryBytes,
                    DedicatedSystemMemoryBytes = dxgi?.DedicatedSystemMemoryBytes,
                    SharedSystemMemoryBytes = dxgi?.SharedSystemMemoryBytes,
                    Direct3D12FeatureLevel = dxgi?.Direct3D12FeatureLevel,
                    Direct3D12Status = dxgi?.Direct3D12Status ?? "Indisponível: associação DXGI sem correspondência única.",
                    AdapterRevision = dxgi?.Revision,
                    DxgiDescription = dxgi?.Description,
                    DxgiStatus = dxgi is null && dxgiAdapters.Count > 0
                        ? "Identidade PnP não correspondeu a um adaptador DXGI único."
                        : dxgiRead.Status,
                    DriverIsSigned = signature?.IsSigned,
                    DriverSigner = signature?.Signer
                });
            }
        }
        catch { }
        return list;
    }

    private static IReadOnlyDictionary<string, GpuDriverSignatureInfo> CollectGpuDriverSignatures()
    {
        var candidates = new Dictionary<string, List<GpuDriverSignatureInfo>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT DeviceID, DeviceClass, IsSigned, Signer FROM Win32_PnPSignedDriver");
            foreach (ManagementObject mo in searcher.Get())
            {
                if (!string.Equals(mo["DeviceClass"]?.ToString(), "DISPLAY", StringComparison.OrdinalIgnoreCase)) continue;
                string? deviceId = ReadShortText(mo, "DeviceID", 512);
                if (string.IsNullOrWhiteSpace(deviceId)) continue;
                if (!candidates.TryGetValue(deviceId, out List<GpuDriverSignatureInfo>? matches))
                    candidates[deviceId] = matches = new List<GpuDriverSignatureInfo>();
                matches.Add(new GpuDriverSignatureInfo(ReadBoolean(mo, "IsSigned"), ReadShortText(mo, "Signer", 256)));
            }
        }
        catch { }

        // Multiple rows for one adapter are ambiguous; do not choose an arbitrary signer.
        return candidates.Where(pair => pair.Value.Count == 1)
            .ToDictionary(pair => pair.Key, pair => pair.Value[0], StringComparer.OrdinalIgnoreCase);
    }

    private sealed record GpuDriverSignatureInfo(bool? IsSigned, string? Signer);

    public static WindowsStorageInventory CollectStorageInventory(bool includeFullSmartData = true)
    {
        var sourceIssues = new List<string>();
        var reliability = new Dictionary<string, StorageReliabilityInfo>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            using var counters = new ManagementObjectSearcher(scope, new ObjectQuery(
                "SELECT DeviceId, Temperature, TemperatureMax, ReadErrorsTotal, ReadErrorsCorrected, ReadErrorsUncorrected, WriteErrorsTotal, WriteErrorsCorrected, WriteErrorsUncorrected, Wear, PowerOnHours, ReadLatencyMax, WriteLatencyMax, FlushLatencyMax, ManufactureDate, StartStopCycleCount, StartStopCycleCountMax, LoadUnloadCycleCount, LoadUnloadCycleCountMax FROM MSFT_StorageReliabilityCounter"));
            foreach (ManagementObject mo in counters.Get())
            {
                string? deviceId = mo["DeviceId"]?.ToString();
                if (string.IsNullOrWhiteSpace(deviceId)) continue;
                reliability[deviceId] = new StorageReliabilityInfo(
                    deviceId,
                    ReadInt(mo, "Temperature"), ReadInt(mo, "TemperatureMax"), ReadUInt64(mo, "PowerOnHours"), ReadInt(mo, "Wear"),
                    ReadUInt64(mo, "ReadErrorsTotal"), ReadUInt64(mo, "ReadErrorsCorrected"), ReadUInt64(mo, "ReadErrorsUncorrected"),
                    ReadUInt64(mo, "WriteErrorsTotal"), ReadUInt64(mo, "WriteErrorsCorrected"), ReadUInt64(mo, "WriteErrorsUncorrected"),
                    ReadUInt64(mo, "ReadLatencyMax"), ReadUInt64(mo, "WriteLatencyMax"), ReadUInt64(mo, "FlushLatencyMax"))
                {
                    ManufactureDate = ReadShortText(mo, "ManufactureDate", 64),
                    StartStopCycleCount = ReadUInt32(mo, "StartStopCycleCount"),
                    StartStopCycleCountMax = ReadUInt32(mo, "StartStopCycleCountMax"),
                    LoadUnloadCycleCount = ReadUInt32(mo, "LoadUnloadCycleCount"),
                    LoadUnloadCycleCountMax = ReadUInt32(mo, "LoadUnloadCycleCountMax")
                };
            }
        }
        catch (Exception ex) { sourceIssues.Add($"Os contadores de confiabilidade do Windows falharam ({ex.GetType().Name})."); }

        var rawDisks = new List<(string Id, string UniqueId, StorageDiskInfo Info)>();
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            using var ms = new ManagementObjectSearcher(scope, new ObjectQuery(
                "SELECT DeviceId, UniqueId, FriendlyName, BusType, MediaType, HealthStatus, Size, FirmwareVersion FROM MSFT_PhysicalDisk"));
            foreach (ManagementObject mo in ms.Get())
            {
                string deviceId = mo["DeviceId"]?.ToString() ?? "Indisponível";
                int? busCode = ReadInt(mo, "BusType");
                int? mediaCode = ReadInt(mo, "MediaType");
                int? healthCode = ReadInt(mo, "HealthStatus");
                string bus = busCode switch { 17 => "NVMe", 11 => "SATA", 3 => "ATA", 7 => "USB", 0 => "Indisponível", null => "Indisponível", _ => "Outro" };
                string media = mediaCode switch { 4 => "SSD", 3 => "HDD", 5 => "SCM", _ => "Indisponível" };
                string health = healthCode switch { 0 => "Healthy", 1 => "Warning", 2 => "Unhealthy", 5 => "Indisponível", _ => "Indisponível" };
                ulong? sizeBytes = ReadUInt64(mo, "Size");
                double sizeGb = sizeBytes is ulong bytes && bytes > 0 ? Math.Round(bytes / 1_000_000_000d, 1) : 0;
                string? uniqueId = mo["UniqueId"]?.ToString();
                int? temperature = reliability.TryGetValue(deviceId, out StorageReliabilityInfo? counter) ? counter.TemperatureC : null;
                var disk = new StorageDiskInfo(deviceId, mo["FriendlyName"]?.ToString() ?? "Disco", bus, media, health, sizeGb,
                      mo["FirmwareVersion"]?.ToString() ?? "Indisponível", temperature, false)
                {
                    SizeAvailable = sizeBytes is ulong capacityBytes && capacityBytes > 0
                };
                rawDisks.Add((deviceId, uniqueId ?? string.Empty, disk));
            }
        }
        catch (Exception ex) { sourceIssues.Add($"A consulta de discos físicos do Windows falhou ({ex.GetType().Name})."); }

        // MSFT_Disk and MSFT_PhysicalDisk are linked only by the provider's documented UniqueId.
        // This avoids assuming that the boot/system disk is always DeviceId 0.
        var physicalIdsByUniqueId = rawDisks
            .Where(x => !string.IsNullOrWhiteSpace(x.UniqueId))
            .GroupBy(x => x.UniqueId, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().Id, StringComparer.OrdinalIgnoreCase);
        var diskNumberToPhysicalId = new Dictionary<int, string>();
        var ambiguousDiskNumbers = new HashSet<int>();
        var systemPhysicalIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            using var ms = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT Number, UniqueId, IsSystem FROM MSFT_Disk"));
            foreach (ManagementObject mo in ms.Get())
            {
                int? number = ReadInt(mo, "Number");
                string? uniqueId = mo["UniqueId"]?.ToString();
                if (number is null || string.IsNullOrWhiteSpace(uniqueId) || !physicalIdsByUniqueId.TryGetValue(uniqueId, out string? physicalId))
                    continue;
                if (ambiguousDiskNumbers.Contains(number.Value))
                    continue;
                if (!diskNumberToPhysicalId.TryAdd(number.Value, physicalId))
                {
                    diskNumberToPhysicalId.Remove(number.Value);
                    ambiguousDiskNumbers.Add(number.Value); // ambiguous provider mapping: leave unavailable
                }
                if (ReadBoolean(mo, "IsSystem") == true)
                    systemPhysicalIds.Add(physicalId);
            }
        }
        catch (Exception ex) { sourceIssues.Add($"O vínculo entre disco físico e unidade não pôde ser consultado ({ex.GetType().Name})."); }

        var numbersByPhysicalId = diskNumberToPhysicalId
            .GroupBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Key, StringComparer.OrdinalIgnoreCase);
        var disks = rawDisks.Select(x => x.Info with
        {
            IsSystemDisk = systemPhysicalIds.Contains(x.Id),
            PhysicalDriveNumber = numbersByPhysicalId.TryGetValue(x.Id, out int physicalDriveNumber)
                ? physicalDriveNumber
                : null
        }).ToArray();
        var volumes = CollectVolumes(diskNumberToPhysicalId, sourceIssues);
        string systemDrive = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "C:";
        double? systemFreeGb = volumes.FirstOrDefault(v => v.DeviceId.Equals(systemDrive, StringComparison.OrdinalIgnoreCase))?.FreeBytes is ulong free
            ? Math.Round(free / 1_000_000_000d, 1)
            : null;
        var nvmeHealth = new List<NvmeSmartHealthInfo>();
        var ataSmartHealth = new List<AtaSmartHealthInfo>();
        var deviceTelemetry = new Dictionary<string, WindowsStorageDeviceTelemetry>(StringComparer.OrdinalIgnoreCase);
        foreach ((string physicalId, int physicalDriveNumber) in numbersByPhysicalId)
            deviceTelemetry[physicalId] = WindowsStorageDeviceTelemetryReader.Read(physicalDriveNumber);

        foreach (StorageDiskInfo disk in disks.Where(d => d.BusType.Equals("NVMe", StringComparison.OrdinalIgnoreCase)))
        {
            // Never guess a PhysicalDrive number from DeviceId; use only an unambiguous MSFT_Disk UniqueId mapping.
            if (numbersByPhysicalId.TryGetValue(disk.Id, out int physicalDriveNumber) &&
                NvmeHealthLogReader.Read(physicalDriveNumber, disk.Id) is NvmeSmartHealthInfo health)
                nvmeHealth.Add(health);
        }

        foreach (StorageDiskInfo disk in disks.Where(d =>
                     d.BusType.Equals("SATA", StringComparison.OrdinalIgnoreCase) ||
                     d.BusType.Equals("ATA", StringComparison.OrdinalIgnoreCase)))
        {
            // Associate only through the storage provider's unambiguous UniqueId mapping.
            if (includeFullSmartData && numbersByPhysicalId.TryGetValue(disk.Id, out int physicalDriveNumber) &&
                AtaSmartDataReader.Read(physicalDriveNumber, disk.Id) is AtaSmartHealthInfo health)
                ataSmartHealth.Add(health);
        }

        var ataTemperatureReads = new Dictionary<string, AtaSmartTemperatureReadResult>(StringComparer.OrdinalIgnoreCase);
        if (!includeFullSmartData)
        {
            foreach (StorageDiskInfo disk in disks.Where(d =>
                         d.BusType.Equals("SATA", StringComparison.OrdinalIgnoreCase) ||
                         d.BusType.Equals("ATA", StringComparison.OrdinalIgnoreCase)))
            {
                bool alreadyAvailable =
                    deviceTelemetry.TryGetValue(disk.Id, out WindowsStorageDeviceTelemetry? telemetry) && telemetry.TemperatureC is not null ||
                    reliability.TryGetValue(disk.Id, out StorageReliabilityInfo? counter) && counter.TemperatureC is not null;
                if (!alreadyAvailable && numbersByPhysicalId.TryGetValue(disk.Id, out int physicalDriveNumber))
                    ataTemperatureReads[disk.Id] = AtaSmartDataReader.ReadTemperature(physicalDriveNumber, disk.Model);
            }
        }

        DateTimeOffset temperatureCapturedAtUtc = DateTimeOffset.UtcNow;
        StorageTemperatureSample[] currentTemperatures = disks.Take(64).Select(disk =>
        {
            deviceTelemetry.TryGetValue(disk.Id, out WindowsStorageDeviceTelemetry? telemetry);
            reliability.TryGetValue(disk.Id, out StorageReliabilityInfo? reliabilityCounter);
            NvmeSmartHealthInfo? nvme = nvmeHealth.FirstOrDefault(x => x.DeviceId.Equals(disk.Id, StringComparison.OrdinalIgnoreCase));
            AtaSmartHealthInfo? ata = ataSmartHealth.FirstOrDefault(x => x.DeviceId.Equals(disk.Id, StringComparison.OrdinalIgnoreCase));
            double? ataTemperature = ataTemperatureReads.TryGetValue(disk.Id, out AtaSmartTemperatureReadResult? ataRead)
                ? ataRead.TemperatureC
                : ata is not null
                    ? AtaSmartDataParser.TryGetWesternDigitalTemperatureC(disk.Model, ata.Attributes)
                    : null;
            StorageTemperatureReading selected = StorageTemperaturePolicy.SelectCurrent(
                ("Windows Storage IOCTL", telemetry?.TemperatureC),
                ("MSFT_StorageReliabilityCounter", reliabilityCounter?.TemperatureC),
                ("SMART/Health NVMe atual", nvme?.TemperatureC),
                ("SMART ATA atual", ataTemperature));

            string status = selected.TemperatureC is not null
                ? $"Temperatura atual lida por {selected.Source}."
                : BuildStorageTemperatureUnavailableStatus(disk, telemetry, reliabilityCounter, nvme, ata, ataRead);
            return new StorageTemperatureSample(disk.Id, selected.TemperatureC, selected.Source, status, temperatureCapturedAtUtc);
        }).ToArray();
        var currentTemperaturesById = currentTemperatures.ToDictionary(sample => sample.DeviceId, StringComparer.OrdinalIgnoreCase);

        var disksWithTelemetry = disks.Select(disk =>
        {
            deviceTelemetry.TryGetValue(disk.Id, out WindowsStorageDeviceTelemetry? telemetry);
            currentTemperaturesById.TryGetValue(disk.Id, out StorageTemperatureSample? temperature);
            return disk with
            {
                TemperatureC = temperature?.TemperatureC,
                TemperatureReadStatus = telemetry?.TemperatureReadStatus ??
                    "O Windows não forneceu uma associação física inequívoca para consultar a temperatura deste disco.",
                WindowsFailurePredicted = telemetry?.FailurePredicted
            };
        }).ToArray();

        if (disksWithTelemetry.Length == 0)
            sourceIssues.Add("O Windows não informou nenhum disco físico nesta coleta; nenhum estado de saúde foi presumido.");
        else
        {
            int healthCount = disksWithTelemetry.Count(disk => !disk.HealthStatus.Equals("Indisponível", StringComparison.OrdinalIgnoreCase));
            int reliabilityCount = disksWithTelemetry.Count(disk => reliability.ContainsKey(disk.Id));
            int temperatureCount = disksWithTelemetry.Count(disk => disk.TemperatureC.HasValue);
            int nvmeCount = disksWithTelemetry.Count(disk => disk.BusType.Equals("NVMe", StringComparison.OrdinalIgnoreCase));
            int ataCount = disksWithTelemetry.Count(disk => disk.BusType.Equals("SATA", StringComparison.OrdinalIgnoreCase) || disk.BusType.Equals("ATA", StringComparison.OrdinalIgnoreCase));
            sourceIssues.Insert(0, $"Dados nesta coleta: saúde do Windows {healthCount}/{disksWithTelemetry.Length}; contadores de confiabilidade {reliabilityCount}/{disksWithTelemetry.Length}; temperatura {temperatureCount}/{disksWithTelemetry.Length}; log SMART/Health NVMe {nvmeHealth.Count}/{nvmeCount}; SMART ATA {ataSmartHealth.Count}/{ataCount}.");
            if (reliabilityCount == 0)
                sourceIssues.Add("O Windows não forneceu contadores SMART/reliabilidade; suporte varia conforme o controlador e o driver.");
            if (temperatureCount == 0)
                sourceIssues.Add("Nenhuma fonte compatível forneceu temperatura nesta leitura; o campo permanece indisponível.");
            if (nvmeCount > 0 && nvmeHealth.Count == 0)
                sourceIssues.Add("O log SMART/Health NVMe não pôde ser lido; o controlador, o driver ou as permissões podem limitar esse acesso.");
            if (ataCount > 0 && ataSmartHealth.Count == 0)
                sourceIssues.Add("SMART ATA não pôde ser lido nesta coleta; ponte USB, controlador, driver, SMART desativado ou permissão podem limitar o acesso.");
        }

        return new WindowsStorageInventory(disksWithTelemetry, reliability.Values.ToArray(), volumes, systemFreeGb)
        {
            NvmeHealth = nvmeHealth,
            AtaSmartHealth = ataSmartHealth,
            CurrentTemperatures = currentTemperatures,
            ReadStatus = string.Join(Environment.NewLine, sourceIssues.Distinct(StringComparer.Ordinal))
        };
    }

    private static string BuildStorageTemperatureUnavailableStatus(
        StorageDiskInfo disk,
        WindowsStorageDeviceTelemetry? telemetry,
        StorageReliabilityInfo? reliability,
        NvmeSmartHealthInfo? nvme,
        AtaSmartHealthInfo? ata,
        AtaSmartTemperatureReadResult? ataRead)
    {
        if (disk.PhysicalDriveNumber is null)
            return "O Windows não confirmou a associação deste disco a um PhysicalDrive; nenhuma temperatura foi presumida.";

        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(telemetry?.TemperatureReadStatus)) details.Add(telemetry.TemperatureReadStatus);
        if (reliability?.TemperatureC is null) details.Add("O provedor de confiabilidade não informou temperatura atual.");
        if (disk.BusType.Equals("NVMe", StringComparison.OrdinalIgnoreCase) && nvme?.TemperatureC is null)
            details.Add("O log SMART/Health NVMe não informou temperatura atual.");
        if ((disk.BusType.Equals("SATA", StringComparison.OrdinalIgnoreCase) || disk.BusType.Equals("ATA", StringComparison.OrdinalIgnoreCase)) &&
            ataRead?.TemperatureC is null && ata is null)
            details.Add(ataRead?.Status ?? "SMART ATA não forneceu uma amostra de temperatura atual.");
        else if (ata is not null && AtaSmartDataParser.TryGetWesternDigitalTemperatureC(disk.Model, ata.Attributes) is null)
            details.Add("O layout de temperatura SMART ATA não é validado para este modelo.");

        return details.Count > 0
            ? string.Join(" ", details.Distinct(StringComparer.Ordinal))
            : "Nenhuma fonte compatível forneceu temperatura atual nesta amostra.";
    }

    private static IReadOnlyList<SystemVolumeInfo> CollectVolumes(
        IReadOnlyDictionary<int, string> diskNumberToPhysicalId,
        ICollection<string> sourceIssues)
    {
        var associatedDiskNumbers = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var associations = new ManagementObjectSearcher("SELECT Antecedent, Dependent FROM Win32_LogicalDiskToPartition");
            foreach (ManagementObject association in associations.Get())
            {
                string antecedent = association["Antecedent"]?.ToString() ?? string.Empty;
                string dependent = association["Dependent"]?.ToString() ?? string.Empty;
                Match diskMatch = Regex.Match(antecedent, @"Disk\s+#(?<disk>\d+)\s*,\s*Partition\s+#\d+", RegexOptions.IgnoreCase);
                Match volumeMatch = Regex.Match(dependent, @"DeviceID\s*=\s*""(?<volume>[^""]+)""", RegexOptions.IgnoreCase);
                if (!diskMatch.Success || !volumeMatch.Success || !int.TryParse(diskMatch.Groups["disk"].Value, out int diskNumber))
                    continue;
                string volumeId = volumeMatch.Groups["volume"].Value;
                if (!associatedDiskNumbers.TryGetValue(volumeId, out HashSet<int>? numbers))
                    associatedDiskNumbers[volumeId] = numbers = new HashSet<int>();
                numbers.Add(diskNumber);
            }
        }
        catch (Exception ex)
        {
            sourceIssues.Add($"A associação WMI entre volumes e discos físicos falhou ({ex.GetType().Name}).");
        }

        string systemDrive = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "C:";
        var volumes = new List<SystemVolumeInfo>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT DeviceID, VolumeName, FileSystem, DriveType, Size, FreeSpace, ProviderName FROM Win32_LogicalDisk");
            foreach (ManagementObject mo in searcher.Get())
            {
                string deviceId = mo["DeviceID"]?.ToString() ?? "Indisponível";
                int driveType = ReadInt(mo, "DriveType") ?? 0;
                string kind = driveType switch
                {
                    2 => "Removível",
                    3 => "Local",
                    4 => "Rede",
                    5 => "Óptica",
                    6 => "RAM disk",
                    _ => "Indisponível"
                };
                ulong? total = ReadUInt64(mo, "Size");
                ulong? free = ReadUInt64(mo, "FreeSpace");
                string[] diskIds = associatedDiskNumbers.TryGetValue(deviceId, out HashSet<int>? numbers)
                    ? numbers.Order().Where(diskNumberToPhysicalId.ContainsKey).Select(n => diskNumberToPhysicalId[n]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                    : Array.Empty<string>();
                volumes.Add(new SystemVolumeInfo(
                    deviceId,
                    mo["VolumeName"]?.ToString() ?? string.Empty,
                    mo["FileSystem"]?.ToString() ?? "Indisponível",
                    driveType,
                    kind,
                    total,
                    free,
                    deviceId.Equals(systemDrive, StringComparison.OrdinalIgnoreCase),
                    mo["ProviderName"]?.ToString(),
                    diskIds));
            }
        }
        catch (Exception ex)
        {
            sourceIssues.Add($"A consulta WMI de volumes falhou ({ex.GetType().Name}).");
        }

        if (volumes.Count == 0)
        {
            try
            {
                foreach (DriveInfo drive in DriveInfo.GetDrives())
                {
                    string deviceId = drive.Name.TrimEnd('\\');
                    if (string.IsNullOrWhiteSpace(deviceId)) continue;

                    int driveType = 0;
                    try { driveType = (int)drive.DriveType; } catch { }
                    bool ready = false;
                    try { ready = drive.IsReady; } catch { }

                    string label = string.Empty;
                    string fileSystem = "Indisponível";
                    ulong? total = null;
                    ulong? free = null;
                    if (ready)
                    {
                        try { label = drive.VolumeLabel; } catch { }
                        try { fileSystem = drive.DriveFormat; } catch { }
                        try { if (drive.TotalSize >= 0) total = (ulong)drive.TotalSize; } catch { }
                        try { if (drive.AvailableFreeSpace >= 0) free = (ulong)drive.AvailableFreeSpace; } catch { }
                    }

                    string kind = driveType switch
                    {
                        2 => "Removível",
                        3 => "Local",
                        4 => "Rede",
                        5 => "Óptica",
                        6 => "RAM disk",
                        _ => "Indisponível"
                    };
                    volumes.Add(new SystemVolumeInfo(
                        deviceId,
                        label,
                        fileSystem,
                        driveType,
                        kind,
                        total,
                        free,
                        deviceId.Equals(systemDrive, StringComparison.OrdinalIgnoreCase),
                        null,
                        Array.Empty<string>()));
                }

                if (volumes.Count > 0)
                    sourceIssues.Add("Volumes lógicos lidos por DriveInfo; a associação com discos físicos não foi confirmada nesta fonte.");
            }
            catch (Exception ex)
            {
                sourceIssues.Add($"A enumeração de unidades DriveInfo falhou ({ex.GetType().Name}).");
            }
        }
        return volumes.OrderBy(v => v.Kind == "Local" ? 0 : v.Kind == "Removível" ? 1 : v.Kind == "Rede" ? 2 : 3)
            .ThenBy(v => v.DeviceId, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static ulong? ReadUInt64(ManagementObject mo, string property) =>
        ulong.TryParse(mo[property]?.ToString(), out ulong value) ? value : null;

    private static uint? ReadUInt32(ManagementObject mo, string property) =>
        uint.TryParse(mo[property]?.ToString(), out uint value) ? value : null;

    private static string? ReadShortText(ManagementObject mo, string property, int maxLength)
    {
        string? value = mo[property]?.ToString()?.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Length <= maxLength ? value : value[..maxLength];
    }

    private static int? ReadInt(ManagementObject mo, string property) =>
        int.TryParse(mo[property]?.ToString(), out int value) ? value : null;

    private static bool? ReadBoolean(ManagementObject mo, string property)
    {
        object? value = mo[property];
        if (value is null) return null;
        try { return Convert.ToBoolean(value); }
        catch { return null; }
    }

    private static SecuritySnapshot CollectSecuritySnapshot(PreflightReport preflight)
    {
        int? hvciEnabled = ReadRegDword(@"HKLM\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled");
        int? hvciLocked = ReadRegDword(@"HKLM\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Locked");
        bool? hvciRunning = hvciEnabled.HasValue ? hvciEnabled.Value == 1 : null;
        bool? isLocked = hvciLocked.HasValue ? hvciLocked.Value == 1 : null;

        string secureBoot = "Indeterminado";
        try
        {
            int? sb = ReadRegDword(@"HKLM\SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled");
            if (sb == 1) secureBoot = "Ativado";
            else if (sb == 0) secureBoot = "Desativado";
        }
        catch { }

        return new SecuritySnapshot(
            hvciRunning,
            isLocked,
            secureBoot,
            "Consultar tpm.msc",
            preflight.DefenderAvailable,
            preflight.DefenderActive,
            preflight.DefenderActive ? "Normal / Ativo" : "Passivo / Indisponível",
            preflight.RealTimeEnabled,
            preflight.ActiveThreatsCount,
            0
        );
    }

    public static PreflightReport RunPreflightCheck()
    {
        var diags = new List<string>();
        bool defenderAvailable = false;
        bool defenderActive = false;
        bool realTime = false;
        int activeThreats = 0;
        var severity = PreflightSeverity.Normal;

        try
        {
            // Explicitly query Windows Defender WMI provider (root\Microsoft\Windows\Defender) — NEVER silence failures!
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Defender");
            using var statusSearcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT AMServiceEnabled, AntivirusEnabled, RealTimeProtectionEnabled, AMRunningMode FROM MSFT_MpComputerStatus"));
            foreach (ManagementObject mo in statusSearcher.Get())
            {
                defenderAvailable = true;
                bool svc = Convert.ToBoolean(mo["AMServiceEnabled"] ?? false);
                bool av = Convert.ToBoolean(mo["AntivirusEnabled"] ?? false);
                realTime = Convert.ToBoolean(mo["RealTimeProtectionEnabled"] ?? false);
                string mode = mo["AMRunningMode"]?.ToString() ?? "";
                defenderActive = svc && av && (string.IsNullOrEmpty(mode) || mode.Equals("Normal", StringComparison.OrdinalIgnoreCase));
                break;
            }

            using var threatSearcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT ThreatName, IsActive FROM MSFT_MpThreat WHERE IsActive = TRUE"));
            foreach (ManagementObject mo in threatSearcher.Get())
            {
                activeThreats++;
                diags.Add($"Ameaça ativa detectada: {mo["ThreatName"]}");
            }
        }
        catch (Exception ex)
        {
            // Bug #6 Fix: never catch silently; fail closed to Attention
            defenderAvailable = false;
            severity = PreflightSeverity.Attention;
            diags.Add($"Falha ao consultar Microsoft Defender ({ex.Message}). Estado marcado como Indeterminado/Atenção.");
        }

        if (activeThreats > 0)
            severity = PreflightSeverity.Threat;
        else if (!defenderAvailable || !realTime)
            severity = PreflightSeverity.Attention;

        double? freeGb = GetSystemDriveFreeGb();
        if (freeGb is < 10.0)
        {
            severity = PreflightSeverity.Critical;
            diags.Add($"Espaço crítico na unidade do sistema ({freeGb:0.0} GB livre; mínimo recomendado 10 GB).");
        }
        else if (!freeGb.HasValue)
        {
            if (severity == PreflightSeverity.Normal) severity = PreflightSeverity.Attention;
            diags.Add("Não foi possível consultar o espaço livre da unidade do Windows; este requisito permanece desconhecido.");
        }

        DateTimeOffset lastBoot = DateTimeOffset.UtcNow.AddMilliseconds(-Environment.TickCount64);
        return new PreflightReport(DateTimeOffset.UtcNow, lastBoot, severity, defenderAvailable, defenderActive, realTime, activeThreats, diags);
    }

    public static async Task<string> RequestDefenderQuickScanAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("A verificação rápida requer o Microsoft Defender no Windows.");

        var before = await Task.Run(RunPreflightCheck, cancellationToken);
        if (!before.DefenderAvailable || !before.DefenderActive || !before.RealTimeEnabled)
            throw new InvalidOperationException("O Microsoft Defender não está ativo e com proteção em tempo real. Nenhuma verificação foi solicitada.");

        cancellationToken.ThrowIfCancellationRequested();
        uint returnValue = await Task.Run(RequestDefenderQuickScanViaWmi, CancellationToken.None);
        if (!DefenderQuickScanContract.IsAccepted(returnValue))
            throw new InvalidOperationException($"O método WMI do Microsoft Defender recusou a solicitação (código {returnValue}).");

        return "O Microsoft Defender aceitou a solicitação de verificação rápida. O aplicativo não confirma a conclusão nem o resultado; confira Segurança do Windows > Proteção contra vírus e ameaças.";
    }

    private static uint RequestDefenderQuickScanViaWmi()
    {
        var scope = new ManagementScope(DefenderQuickScanContract.NamespacePath);
        scope.Connect();
        using var scanClass = new ManagementClass(scope, new ManagementPath(DefenderQuickScanContract.ClassName), null);
        using ManagementBaseObject input = scanClass.GetMethodParameters(DefenderQuickScanContract.MethodName)
            ?? throw new InvalidOperationException("A classe WMI do Microsoft Defender não forneceu os parâmetros de Start.");
        input["ScanType"] = DefenderQuickScanContract.QuickScanType;
        input["ScanPath"] = DefenderQuickScanContract.QuickScanPath;

        var options = new InvokeMethodOptions { Timeout = TimeSpan.FromMinutes(2) };
        using ManagementBaseObject? output = scanClass.InvokeMethod(DefenderQuickScanContract.MethodName, input, options);
        if (output?["ReturnValue"] is not object rawStatus)
            throw new InvalidOperationException("O Microsoft Defender não retornou o código do método WMI. A solicitação pode ter sido aceita; confira a Segurança do Windows antes de repetir.");

        return Convert.ToUInt32(rawStatus, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static IReadOnlyList<MonitorInfo> CollectMonitors()
        => WindowsMonitorCollector.Collect();

    private static IReadOnlyList<NetworkSummary> CollectNetworkAdapters()
    {
        var list = new List<NetworkSummary>();
        string? tcpAutoTuning = QueryTcpAutoTuningLevel();

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                string kind = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Ethernet";
                string speed = $"{nic.Speed / 1_000_000.0:0} Mbps";
                var ipProps = nic.GetIPProperties();
                string dnsServers = ipProps.DnsAddresses.Count > 0
                    ? string.Join(", ", ipProps.DnsAddresses.Take(3).Select(a => a.ToString()))
                    : "DHCP / Automático";
                int? mtu = null;
                try { mtu = ipProps.GetIPv4Properties()?.Mtu; } catch { }

                var adv = QueryNetAdapterAdvancedProps(nic.Description);

                double? gwAvg = null;
                double? gwJitter = null;
                double? lossPct = null;

                var gw = ipProps.GatewayAddresses.FirstOrDefault()?.Address;
                if (gw is not null)
                {
                    var rtts = new List<long>();
                    int lost = 0;
                    using var ping = new Ping();
                    for (int i = 0; i < 6; i++)
                    {
                        try
                        {
                            var reply = ping.Send(gw, 750);
                            if (reply.Status == IPStatus.Success) rtts.Add(reply.RoundtripTime);
                            else lost++;
                        }
                        catch { lost++; }
                    }

                    if (rtts.Count > 0)
                    {
                        gwAvg = Math.Round(rtts.Average(), 2);
                        double mean = rtts.Average();
                        gwJitter = Math.Round(Math.Sqrt(rtts.Average(r => Math.Pow(r - mean, 2))), 2);
                    }
                    lossPct = Math.Round((lost * 100.0) / 6.0, 1);
                }

                list.Add(new NetworkSummary(
                    nic.Description,
                    kind,
                    speed,
                    adv.DriverVersion ?? "-",
                    adv.RssEnabled,
                    gwAvg,
                    gwJitter,
                    null,
                    lossPct,
                    adv.EeeEnabled,
                    adv.RscEnabled,
                    adv.InterruptModeration,
                    mtu,
                    tcpAutoTuning,
                    dnsServers,
                    adv.OffloadsSummary,
                    adv.RxTxBuffers,
                    null,
                    null,
                    null,
                    null,
                    adv.InterruptModeration is not null));
            }
        }
        catch { }
        return list;
    }

    private static (string? DriverVersion, bool? RssEnabled, bool? EeeEnabled, bool? RscEnabled, string? InterruptModeration, string? OffloadsSummary, string? RxTxBuffers)
        QueryNetAdapterAdvancedProps(string adapterDescription)
    {
        bool? rss = null;
        bool? eee = null;
        bool? rsc = null;
        string? intMod = null;
        string? drv = null;
        try
        {
            var scope = new ManagementScope(@"\\.\root\StandardCimv2");
            using var adapterSearcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT InterfaceDescription, DriverVersion FROM MSFT_NetAdapter"));
            foreach (ManagementObject mo in adapterSearcher.Get())
            {
                if (string.Equals(mo["InterfaceDescription"]?.ToString(), adapterDescription, StringComparison.OrdinalIgnoreCase))
                {
                    drv = mo["DriverVersion"]?.ToString();
                    break;
                }
            }

            using var advSearcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT InterfaceDescription, RegistryKeyword, DisplayValue FROM MSFT_NetAdapterAdvancedPropertySettingData"));
            foreach (ManagementObject mo in advSearcher.Get())
            {
                if (!string.Equals(mo["InterfaceDescription"]?.ToString(), adapterDescription, StringComparison.OrdinalIgnoreCase))
                    continue;
                string kw = mo["RegistryKeyword"]?.ToString() ?? "";
                string dv = mo["DisplayValue"]?.ToString() ?? "";
                if (kw.Equals("*EEE", StringComparison.OrdinalIgnoreCase))
                    eee = dv.Contains("Enable", StringComparison.OrdinalIgnoreCase) || dv == "1";
                else if (kw.Equals("*RSS", StringComparison.OrdinalIgnoreCase))
                    rss = dv.Contains("Enable", StringComparison.OrdinalIgnoreCase) || dv == "1";
                else if (kw.Contains("Rsc", StringComparison.OrdinalIgnoreCase))
                    rsc = dv.Contains("Enable", StringComparison.OrdinalIgnoreCase) || dv == "1";
                else if (kw.Equals("*InterruptModeration", StringComparison.OrdinalIgnoreCase))
                    intMod = dv;
            }
        }
        catch { }
        return (drv, rss, eee, rsc, intMod, "Consultar Get-NetAdapterChecksumOffload / LSO", "Consultar propriedades avançadas da NIC");
    }

    private static string? QueryTcpAutoTuningLevel()
    {
        try
        {
            string raw = RunProcessSummary("netsh.exe", "interface tcp show global", 4000);
            if (!raw.StartsWith("Código 0:", StringComparison.OrdinalIgnoreCase)) return null;
            if (raw.Contains("disabled", StringComparison.OrdinalIgnoreCase)) return "disabled";
            if (raw.Contains("highlyrestricted", StringComparison.OrdinalIgnoreCase)) return "highlyrestricted";
            if (raw.Contains("restricted", StringComparison.OrdinalIgnoreCase)) return "restricted";
            if (raw.Contains("experimental", StringComparison.OrdinalIgnoreCase)) return "experimental";
            if (raw.Contains("normal", StringComparison.OrdinalIgnoreCase)) return "normal";
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyList<PeripheralDevice> CollectPeripherals()
    {
        var list = new List<PeripheralDevice>();
        try
        {
            using var pnp = new ManagementObjectSearcher("SELECT PNPClass, Name, Status, DeviceID FROM Win32_PnPEntity WHERE PNPClass='Mouse' OR PNPClass='Keyboard' OR PNPClass='HIDClass' OR PNPClass='Ports'");
            foreach (ManagementObject mo in pnp.Get())
            {
                string status = mo["Status"]?.ToString() ?? "Unknown";
                list.Add(new PeripheralDevice(
                    mo["PNPClass"]?.ToString() ?? "HID",
                    mo["Name"]?.ToString() ?? "Dispositivo",
                    status,
                    mo["DeviceID"]?.ToString() ?? "-",
                    !status.Equals("OK", StringComparison.OrdinalIgnoreCase)
                ));
                if (list.Count >= 40) break;
            }
        }
        catch { }
        return list;
    }

    public static IReadOnlyList<StartupEntry> CollectStartupEntries()
    {
        if (!OperatingSystem.IsWindows()) return Array.Empty<StartupEntry>();
        try { return new StartupEntryManager().ReadEntries(); }
        catch { return Array.Empty<StartupEntry>(); }
    }

    public static IReadOnlyList<CleanupCategoryReport> ScanSafeCleanupTargets(WalQuarantineManager wal)
    {
        var targets = new[]
        {
            ("Windows Temp", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp")),
            ("Temp do Usuário", Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)),
            ("Relatórios de Erro Windows (WER)", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "WER"))
        };

        var reports = new List<CleanupCategoryReport>();
        foreach (var (name, path) in targets)
        {
            if (!Directory.Exists(path) || !wal.IsAllowedSourcePath(path)) continue;
            try
            {
                var files = Directory.EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly).Take(500).ToList();
                long totalBytes = files.Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
                string waste = totalBytes > 500_000_000 ? "Alto desperdício (Quarentena recomendada)"
                    : totalBytes > 50_000_000 ? "Moderado" : "Baixo";
                reports.Add(new CleanupCategoryReport(name, path, files.Count, totalBytes, waste, files.Take(20).ToList()));
            }
            catch { }
        }
        return reports;
    }

    public static HealthCheckSummary RunReadOnlyIntegrityCheck(PreflightReport? knownPreflight = null)
    {
        double? freeGb = GetSystemDriveFreeGb();
        string dismStatus = RunIntegrityCheck("DISM.exe", "/Online /Cleanup-Image /CheckHealth", 120_000);
        string sfcStatus = RunIntegrityCheck("sfc.exe", "/verifyonly", 600_000);

        var criticalServices = new[] { "RpcSs", "Winmgmt", "EventLog", "PlugPlay", "WinDefend" };
        var stopped = criticalServices.Where(s => !IsServiceRunning(s)).ToList();
        bool servicesOk = stopped.Count == 0;
        string servicesSummary = servicesOk
            ? "Serviços essenciais em execução (RpcSs, Winmgmt, EventLog, PlugPlay, WinDefend)"
            : $"Atenção: serviço(s) não ativo(s): {string.Join(", ", stopped)}";

        bool pendingReboot = CheckPendingReboot();
        string secCenterStatus = QuerySecurityCenterStatus(knownPreflight ?? RunPreflightCheck());

        return new HealthCheckSummary(
            true,
            dismStatus,
            true,
            sfcStatus,
            freeGb,
            freeGb.HasValue ? freeGb.Value >= 10.0 : null,
            servicesOk,
            servicesSummary,
            pendingReboot,
            secCenterStatus);
    }

    private static bool CheckPendingReboot()
    {
        try
        {
            using var cbs = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending", false);
            if (cbs is not null) return true;
            using var wu = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Windows Update\Auto Update\RebootRequired", false);
            if (wu is not null) return true;
            using var sm = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager", false);
            if (sm?.GetValue("PendingFileRenameOperations") is string[] arr && arr.Length > 0) return true;
        }
        catch { }
        return false;
    }

    private static string QuerySecurityCenterStatus(PreflightReport preflight)
    {
        try
        {
            if (preflight.ActiveThreatsCount > 0) return "Ameaça detectada";

            var scope = new ManagementScope(@"\\.\root\SecurityCenter2");
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT displayName, productState FROM AntiVirusProduct"));
            int count = 0;
            bool anyEnabled = false;
            foreach (ManagementObject mo in searcher.Get())
            {
                count++;
                uint state = Convert.ToUInt32(mo["productState"] ?? 0);
                // Byte 1 == 0x10 indicates AV enabled
                if (((state >> 12) & 0xF) == 1) anyEnabled = true;
            }
            if (count == 0) return preflight.DefenderAvailable ? (preflight.DefenderActive ? "Normal" : "Atenção") : "Não foi possível verificar";
            if (!anyEnabled) return "Crítico";
            return preflight.Severity == PreflightSeverity.Attention ? "Atenção" : "Normal";
        }
        catch
        {
            return "Não foi possível verificar";
        }
    }

    private static string RunProcessSummary(string fileName, string args, int timeoutMs)
    {
        ProcessCapture capture = CaptureProcess(fileName, args, timeoutMs);
        if (capture.TimedOut) return $"Tempo limite após {timeoutMs} ms; resultado não confirmado.";
        if (capture.ExitCode is null)
            return $"Indisponível: {capture.Error ?? "não foi possível obter o resultado do processo"}";

        string output = PreferOutput(capture.StandardOutput, capture.StandardError);
        string lastLine = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? string.Empty;
        return $"Código {capture.ExitCode}: {lastLine}";
    }

    private static string RunIntegrityCheck(string fileName, string args, int timeoutMs)
    {
        string tool = Path.GetFileNameWithoutExtension(fileName);
        string cbsLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Logs", "CBS", "CBS.log");
        long cbsLengthBefore = tool.Equals("SFC", StringComparison.OrdinalIgnoreCase) ? GetFileLengthOrZero(cbsLog) : 0;
        ProcessCapture capture = CaptureProcess(fileName, args, timeoutMs);
        string cbsEvidence = tool.Equals("SFC", StringComparison.OrdinalIgnoreCase)
            ? ReadAppendedCbsLogSegment(cbsLog, cbsLengthBefore)
            : string.Empty;
        return ClassifyIntegrityCommandResult(
            Path.GetFileNameWithoutExtension(fileName), capture.ExitCode, capture.StandardOutput,
            capture.TimedOut, capture.Error, capture.StandardError, cbsEvidence);
    }

    public static string ClassifyIntegrityCommandResult(
        string commandName,
        int? exitCode,
        string output,
        bool timedOut = false,
        string? startError = null,
        string? standardError = null,
        string? cbsLogEvidence = null)
    {
        string tool = commandName.Equals("DISM", StringComparison.OrdinalIgnoreCase) ? "DISM" : "SFC";
        if (timedOut) return $"Inconclusivo: {tool} excedeu o tempo limite; nenhum resultado de integridade foi confirmado.";
        if (!string.IsNullOrWhiteSpace(startError)) return $"Inconclusivo: não foi possível iniciar {tool} ({startError}).";
        if (exitCode == 740) return $"Autorização administrativa necessária (código 740); {tool} não avaliou a integridade do Windows.";
        if (exitCode is null) return $"Inconclusivo: não foi possível obter o código de saída de {tool}.";
        if (exitCode != 0) return $"Falha ao executar {tool} (código {exitCode}); o estado de integridade não foi confirmado.";

        string combinedOutput = string.Join(' ', new[] { output, standardError }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        string text = string.Join(' ', (combinedOutput ?? string.Empty)
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            .Trim()
            .ToLowerInvariant();
        string comparableText = RemoveDiacritics(text);

        bool sfcOutputSaysClean = comparableText.Contains("did not find", StringComparison.Ordinal) &&
            (comparableText.Contains("integrity violation", StringComparison.Ordinal) || comparableText.Contains("corrupt file", StringComparison.Ordinal)) ||
            (comparableText.Contains("nao encontrou", StringComparison.Ordinal) || comparableText.Contains("nao localizou", StringComparison.Ordinal)) &&
            (comparableText.Contains("integridade", StringComparison.Ordinal) || comparableText.Contains("viol", StringComparison.Ordinal) ||
             comparableText.Contains("corromp", StringComparison.Ordinal));
        if (tool == "SFC" && sfcOutputSaysClean && HasUnresolvedSfcEvidence(cbsLogEvidence))
            return "Inconclusivo: a saída do SFC indicou ausência de violações, mas o trecho novo do CBS.log contém falha de reparo; os sinais divergem.";

        if (tool == "DISM")
        {
            bool componentStoreMentioned = comparableText.Contains("component", StringComparison.Ordinal) &&
                (comparableText.Contains("store", StringComparison.Ordinal) || comparableText.Contains("repositorio", StringComparison.Ordinal));
            bool explicitlyClean = text.Contains("no component store corruption detected", StringComparison.Ordinal) ||
                (componentStoreMentioned &&
                 (comparableText.Contains("no corruption", StringComparison.Ordinal) ||
                  comparableText.Contains("no damage", StringComparison.Ordinal) ||
                  ((comparableText.Contains("nao", StringComparison.Ordinal) || comparableText.Contains("nenhum", StringComparison.Ordinal)) &&
                   (comparableText.Contains("corrup", StringComparison.Ordinal) || comparableText.Contains("dano", StringComparison.Ordinal)))));
            if (explicitlyClean)
                return "Verificado sem alterações: o DISM não relatou corrupção no repositório de componentes.";

            if (text.Contains("component store is repairable", StringComparison.Ordinal) ||
                text.Contains("corruption was detected", StringComparison.Ordinal) ||
                (componentStoreMentioned && comparableText.Contains("repar", StringComparison.Ordinal)) ||
                (comparableText.Contains("corruption was detected", StringComparison.Ordinal)) ||
                (comparableText.Contains("corrup", StringComparison.Ordinal) && comparableText.Contains("detect", StringComparison.Ordinal) &&
                 !comparableText.Contains("nao", StringComparison.Ordinal) && !comparableText.Contains("nenhum", StringComparison.Ordinal)))
                return "Problema detectado: o DISM relatou corrupção no repositório de componentes; nenhum reparo foi executado.";
        }
        else
        {
            if (text.Contains("did not find any integrity violations", StringComparison.Ordinal) ||
                (comparableText.Contains("did not find", StringComparison.Ordinal) &&
                 (comparableText.Contains("integrity violation", StringComparison.Ordinal) || comparableText.Contains("corrupt file", StringComparison.Ordinal))) ||
                ((comparableText.Contains("nao encontrou", StringComparison.Ordinal) || comparableText.Contains("nao localizou", StringComparison.Ordinal)) &&
                 (comparableText.Contains("integridade", StringComparison.Ordinal) || comparableText.Contains("viol", StringComparison.Ordinal) ||
                  comparableText.Contains("corromp", StringComparison.Ordinal))))
                return "Verificado sem alterações: o SFC não relatou violações de integridade.";

            bool foundProblem = comparableText.Contains("found corrupt file", StringComparison.Ordinal) ||
                comparableText.Contains("found integrity violation", StringComparison.Ordinal) ||
                ((comparableText.Contains("found", StringComparison.Ordinal) || comparableText.Contains("encontrou", StringComparison.Ordinal) ||
                  comparableText.Contains("localizou", StringComparison.Ordinal)) &&
                 (comparableText.Contains("integrity violation", StringComparison.Ordinal) || comparableText.Contains("viol", StringComparison.Ordinal) ||
                  comparableText.Contains("integridade", StringComparison.Ordinal) || comparableText.Contains("arquivo corromp", StringComparison.Ordinal) ||
                  comparableText.Contains("corromp", StringComparison.Ordinal) || comparableText.Contains("corrupt file", StringComparison.Ordinal)) &&
                 !comparableText.Contains("did not find", StringComparison.Ordinal) && !comparableText.Contains("nao encontrou", StringComparison.Ordinal) &&
                 !comparableText.Contains("nao localizou", StringComparison.Ordinal));
            if (foundProblem)
                return "Problema detectado: o SFC relatou violações de integridade; nenhum reparo foi executado.";
        }

        return $"Inconclusivo: {tool} terminou, mas a resposta não pôde ser interpretada com segurança. Consulte o log do Windows.";
    }

    private static bool HasUnresolvedSfcEvidence(string? cbsLogEvidence)
    {
        if (string.IsNullOrWhiteSpace(cbsLogEvidence)) return false;
        string evidence = RemoveDiacritics(cbsLogEvidence).ToLowerInvariant();
        return evidence.Contains("cannot repair member", StringComparison.Ordinal) ||
            evidence.Contains("cannot repair", StringComparison.Ordinal) ||
            evidence.Contains("failed to repair", StringComparison.Ordinal) ||
            evidence.Contains("repair failed", StringComparison.Ordinal);
    }

    private static long GetFileLengthOrZero(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch { return 0; }
    }

    private static string ReadAppendedCbsLogSegment(string path, long previousLength)
    {
        const int maximumBytes = 2 * 1024 * 1024;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long start = stream.Length >= previousLength ? previousLength : Math.Max(0, stream.Length - maximumBytes);
            long available = stream.Length - start;
            if (available <= 0) return string.Empty;
            stream.Position = start;
            int count = (int)Math.Min(available, maximumBytes);
            byte[] bytes = new byte[count];
            int read = 0;
            while (read < count)
            {
                int next = stream.Read(bytes, read, count - read);
                if (next == 0) break;
                read += next;
            }
            return Encoding.UTF8.GetString(bytes, 0, read);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string RemoveDiacritics(string value)
    {
        string decomposed = value.Normalize(NormalizationForm.FormD);
        var result = new StringBuilder(decomposed.Length);
        foreach (char character in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                result.Append(character);
        return result.ToString().Normalize(NormalizationForm.FormC);
    }

    private sealed record ProcessCapture(
        int? ExitCode,
        string StandardOutput,
        string StandardError,
        bool TimedOut,
        string? Error);

    private static ProcessCapture CaptureProcess(string fileName, string args, int timeoutMs)
    {
        try
        {
            string executablePath = Path.IsPathRooted(fileName)
                ? fileName
                : Path.Combine(Environment.SystemDirectory, fileName);
            var psi = new ProcessStartInfo(executablePath, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Environment.SystemDirectory
            };
            using var proc = Process.Start(psi);
            if (proc is null) return new ProcessCapture(null, string.Empty, string.Empty, false, "Windows não iniciou o processo");

            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); }
                catch { }
                bool processStopped = proc.WaitForExit(3_000);
                bool outputDrained = Task.WaitAll(new Task[] { stdoutTask, stderrTask }, TimeSpan.FromSeconds(3));
                string timeoutError = processStopped
                    ? "O comando excedeu o tempo limite e foi encerrado."
                    : "O comando excedeu o tempo limite e o Windows não confirmou seu encerramento.";
                return new ProcessCapture(
                    null,
                    outputDrained && stdoutTask.Status == TaskStatus.RanToCompletion ? stdoutTask.Result : string.Empty,
                    outputDrained && stderrTask.Status == TaskStatus.RanToCompletion ? stderrTask.Result : string.Empty,
                    true,
                    timeoutError);
            }

            bool completed = Task.WaitAll(new Task[] { stdoutTask, stderrTask }, TimeSpan.FromSeconds(3));
            if (!completed)
                return new ProcessCapture(null, string.Empty, string.Empty, true, "A saída do comando não foi concluída no prazo esperado.");

            return new ProcessCapture(proc.ExitCode, stdoutTask.Result, stderrTask.Result, false, null);
        }
        catch (Exception ex)
        {
            return new ProcessCapture(null, string.Empty, string.Empty, false, ex.GetType().Name);
        }
    }

    private static string PreferOutput(string standardOutput, string standardError) =>
        string.IsNullOrWhiteSpace(standardOutput) ? standardError : standardOutput;

    private static double? GetSystemDriveFreeGb()
    {
        try
        {
            string sysDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var di = new DriveInfo(sysDrive);
            return Math.Round(di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1);
        }
        catch { return null; }
    }

    private static int? QueryTrimDisabled()
    {
        var capture = CaptureProcess(Path.Combine(Environment.SystemDirectory, "fsutil.exe"), "behavior query DisableDeleteNotify", 4000);
        return capture.ExitCode == 0 && !capture.TimedOut ? ParseNtfsTrimState(capture.StandardOutput) : null;
    }

    public static int? ParseNtfsTrimState(string output)
    {
        // Current Windows builds append a localized explanation in parentheses.
        var match = Regex.Match(output, @"^\s*NTFS[ \t]+DisableDeleteNotify[ \t]*=[ \t]*([01])[ \t]*(?:\([^\r\n]*\))?[ \t]*\r?$",
            RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value[0] - '0' : null;
    }

    private static bool? QueryHighPerformancePowerPlan()
    {
        var capture = CaptureProcess(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), "/list", 4000);
        if (capture.ExitCode != 0 || capture.TimedOut || string.IsNullOrWhiteSpace(capture.StandardOutput))
            return null;

        return capture.StandardOutput.Contains("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", StringComparison.OrdinalIgnoreCase);
    }

    private static (string Guid, string Name, bool IsStock) QueryActivePowerPlan()
    {
        string raw = RunProcessSummary("powercfg.exe", "/getactivescheme", 4000);
        if (raw.Contains("381b4222-f694-41f0-9685-ff5bb260df2e", StringComparison.OrdinalIgnoreCase))
            return ("381b4222-f694-41f0-9685-ff5bb260df2e", "Equilibrado (Balanced)", true);
        if (raw.Contains("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", StringComparison.OrdinalIgnoreCase))
            return ("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", "Alto desempenho", true);
        return ("custom-or-unknown", raw, false);
    }

    private static bool IsServiceRunning(string serviceName)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            return sc.Status == ServiceControllerStatus.Running;
        }
        catch { return false; }
    }

    private static int? ReadRegDword(string path, string name)
    {
        return RegistryAccessGuard.ReadDword(() =>
        {
            var (root, sub) = RegistrySnapshotService.ParseHiveAndSubKey(path);
            if (root is null) return null;
            using var key = root.OpenSubKey(sub, writable: false);
            object? val = key?.GetValue(name);
            return val is int i ? i : int.TryParse(val?.ToString(), out int parsed) ? parsed : null;
        });
    }

    private static string? ReadRegString(string path, string name)
    {
        return RegistryAccessGuard.ReadString(() =>
        {
            var (root, sub) = RegistrySnapshotService.ParseHiveAndSubKey(path);
            if (root is null) return null;
            using var key = root.OpenSubKey(sub, writable: false);
            return key?.GetValue(name)?.ToString();
        });
    }
}
