using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Line = System.Windows.Shapes.Line;
using Polyline = System.Windows.Shapes.Polyline;
using Microsoft.Win32;
using Thalita.Broker;
using Thalita.Core;
using Thalita.Intelligence;
using Thalita.KnowledgeBase;
using Thalita.PerformanceLab;
using Thalita.SecurityCore;
using Thalita.WindowsIntegration;

namespace Thalita.UI;

public partial class MainWindow : Window
{
    private static readonly TimeSpan StorageTemperaturePollInterval = TimeSpan.FromSeconds(2);
    private static readonly Regex AbsolutePathPattern = new(
        @"(?i)\b[A-Z]:\\(?:[^\s\""<>|?*]+\\)*[^\s\""<>|?*]*",
        RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(30));
    private readonly SessionModeLock _modeLock = new();
    private readonly BrokerClient _broker = new();
    private readonly WindowsPerformanceMetricsCollector _liveMetricsCollector = new();
    private readonly WindowsPerformanceMetricsCollector _trayMetricsCollector = new();
    private LibreHardwareSensorCollector? _hardwareSensorCollector = new();
    private readonly DispatcherTimer _cpuClockTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _liveMetricsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _trayMetricsTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(3) };
    private bool _trayMetricsBusy;
    private double? _trayCpuPercent;
    private double? _trayMemoryPercent;
    private double? _trayGpuPercent;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ContextMenuStrip? _trayMenu;
    private System.Drawing.Icon? _ownedTrayIcon;
    private bool _exitRequested;
    private readonly string _sysRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "ProjectThalita");
    private SystemSnapshot? _snapshot;
    private bool _snapshotIsCached;
    private string? _snapshotError;
    private PreflightReport? _lastPreflight;
    private HealthCheckSummary? _lastHealthCheck;
    private OperationalKnowledgeData? _kb;
    private TermsAcceptanceRecord? _termsRecord;
    private UserAppSettings _userSettings = new();
    private bool _settingsWriteWarningShown;
    private bool _languagePickerUpdating;
    private IntegrityGateState _integrityGate = new(IntegrityGateStatus.Pending, null, "Verificação pré-otimização pendente.", false, true);

    private string _activeSection = "dashboard";
    private string _optSubTab = "wizard";
    private string _diagSubTab = "health";
    private string _labSubTab = "perflab";
    private IntelligenceEngine.NetworkContextProfile _netProfile = IntelligenceEngine.NetworkContextProfile.JogosCompetitivosCabo;
    private GoalProfile _selectedGoalProfile = GoalProfile.ProdutividadeEstavel;

    // Sequential Optimization Wizard state
    private WizardGoal _wizardGoal = WizardGoal.ProdutividadeEstavel;
    private bool _wizardActive;
    private IReadOnlyList<SequentialWizardStep> _wizardSteps = Array.Empty<SequentialWizardStep>();
    private int _wizardIndex;
    private readonly Dictionary<string, WizardStepDecision> _wizardDecisions = new(StringComparer.OrdinalIgnoreCase);
    private Expander? _activeWizardExpander;

    // Contextual AI Specialist state
    private string _aiQuestion = "O que vale a pena ajustar neste PC?";
    private string? _aiFocusItemId;
    private IntelligenceEngine.AiConsultationReport? _aiReport;
    private string? _aiError;

    private string? _lastSessionId;
    private StackPanel? _sessionOperationsPanel;
    private string _lastActivityCategory = "Nenhuma atividade registrada";
    private DateTimeOffset? _lastActivityAtUtc;
    private string _lastJournalVerificationStatus = "Ainda não verificado nesta sessão";
    private bool _quarantineInventoryChecked;
    private readonly List<FrameRunStats> _baselineRuns = new();
    private readonly List<FrameRunStats> _candidateRuns = new();
    private readonly List<FrameRunStats> _unassignedPerformanceRuns = new();
    private IReadOnlyDictionary<string, HardwareSensorReading> _storageSensorTemperatures =
        new Dictionary<string, HardwareSensorReading>(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<HardwareSensorReading> _storageSensorReadings = Array.Empty<HardwareSensorReading>();
    private string _storageTemperatureStatus = "A leitura independente de sensores ainda não foi iniciada.";
    private bool _storageTemperatureProbeRunning;
    private TextBlock? _storageSensorStatusText;
    private readonly Dictionary<string, TextBlock> _storageTemperatureLabels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _storageLiveTemperatureDetailLabels = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, LiveStorageTemperature> _liveStorageTemperatures =
        new Dictionary<string, LiveStorageTemperature>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TemperatureSampleAccumulator> _storageTemperatureHistory =
        new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _nextStorageTemperatureSampleUtc;
    private ComparisonReport? _lastComparison;
    private readonly List<LocalActivityEntry> _activityHistory = new();
    private string _historySearchQuery = string.Empty;
    private string? _activityHistoryError;
    private bool _activityHistoryWritesDisabled;
    private bool _historyWriteWarningShown;
    private DateTimeOffset _historyNextWriteRetryUtc;
    private bool _manualBenchmarkConditionConfirmed;
    private string? _performanceHistoryError;
    private MemorySnapshot? _memorySnapshot;
    private string? _memorySnapshotError;
    private bool _memorySnapshotLoading;
    private bool _memoryTrimLoading;
    private readonly HashSet<int> _memorySelectedProcessIds = new();
    private bool _networkDiagnosticBusy;
    private bool _windowClosing;
    private CancellationTokenSource? _networkDiagnosticCts;
    private string? _networkDiagnosticAdapterDescription;
    private string? _networkDiagnosticMessage;
    private NetworkDiagnosticReport? _networkDiagnosticReport;
    private NetworkLoadDiagnosticReport? _networkLoadDiagnosticReport;
    private bool _liveMetricsBusy;
    private bool _cpuClockBusy;
    private CpuClockLiveReading? _latestCpuClockReading;
    private LiveSystemMetrics? _latestLiveMetrics;
    private LiveSystemMetrics? _latestTrayMetrics;
    private TextBlock? _liveMetricsValueText;
    private TextBlock? _liveMetricsDetailText;
    private TextBlock? _liveCpuClockDetailText;
    private bool _hardwareSensorsBusy;
    private bool _stabilityTestRunning;
    private CancellationTokenSource? _stabilityTestCts;
    private bool _cpuPathBenchmarkRunning;
    private CancellationTokenSource? _cpuPathBenchmarkCts;
    private TextBlock? _cpuPathBenchmarkStatusText;
    private Button? _cpuPathBenchmarkStartButton;
    private Button? _cpuPathBenchmarkCancelButton;
    private CpuPathTracingResult? _latestCpuPathBenchmark;
    private IReadOnlyList<CpuPathTracingHistoryEntry> _cpuPathBenchmarkHistory = Array.Empty<CpuPathTracingHistoryEntry>();
    private string? _cpuPathBenchmarkHistoryError;
    private string? _presentMonExecutablePath;
    private CancellationTokenSource? _presentMonCaptureCts;
    private bool _presentMonCaptureRunning;
    private bool _presentMonResourceSampling;
    private readonly List<ResourceTelemetrySample> _presentMonResourceSamples = new();
    private ComboBox? _presentMonProcessPicker;
    private ComboBox? _presentMonDurationPicker;
    private TextBox? _presentMonCustomDurationInput;
    private ComboBox? _presentMonGroupPicker;
    private TextBlock? _presentMonCaptureStatusText;
    private Button? _presentMonCancelButton;
    private string? _presentMonCaptureLastStatus;
    private ComboBox? _overlayProcessPicker;
    private CheckBox? _overlayPresentMonEnabledCheckBox;
    private ComboBox? _overlayPositionPicker;
    private Slider? _overlayOpacitySlider;
    private TextBlock? _overlayStatusText;
    private GamePerformanceOverlayWindow? _gameOverlay;
    private TextBlock? _stabilityStatusText;
    private TextBlock? _stabilitySummaryText;
    private Canvas? _stabilityTemperatureCanvas;
    private Canvas? _stabilityCpuLoadCanvas;
    private ComboBox? _stabilityKindPicker;
    private ComboBox? _stabilityThreadsPicker;
    private ComboBox? _stabilityIntensityPicker;
    private ComboBox? _stabilityMemoryPercentPicker;
    private CheckBox? _stabilityLimitedThermalModeCheck;
    private TextBox? _stabilityDurationInput;
    private TextBox? _stabilityTemperatureLimitInput;
    private Button? _stabilityStartButton;
    private Button? _stabilityCancelButton;
    private TextBlock? _diskBenchmarkStatusText;
    private Button? _diskBenchmarkStartButton;
    private Button? _diskBenchmarkCancelButton;
    private CancellationTokenSource? _diskBenchmarkCts;
    private bool _diskBenchmarkRunning;
    private ComboBox? _gpuStressResolutionPicker;
    private ComboBox? _gpuStressMsaaPicker;
    private ComboBox? _gpuStressPresetPicker;
    private TextBox? _gpuStressDurationInput;
    private TextBox? _gpuStressTemperatureLimitInput;
    private Button? _gpuStressStartButton;
    private GpuBurnWindow? _gpuStressWindow;
    private readonly List<StabilityTestSample> _stabilitySamples = new();
    private bool _updatingSensorFilters;
    private HardwareSensorSnapshot? _latestHardwareSensors;
    private ComboBox? _sensorHardwareFilter;
    private ComboBox? _sensorTypeFilter;
    private ComboBox? _sensorGraphPicker;
    private TextBlock? _sensorStatusText;
    private TextBlock? _sensorGraphSummaryText;
    private StackPanel? _sensorReadingsPanel;
    private Canvas? _sensorHistoryCanvas;
    private string? _selectedSensorId;
    private readonly Dictionary<string, Queue<(DateTimeOffset CapturedAtUtc, double Value)>> _sensorHistory = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HardwareSensorReading> _sensorHistoryMetadata = new(StringComparer.Ordinal);
    private bool _simulationToggleTransition;
    private IReadOnlyList<QuarantineFileSummary> _quarantineItems = Array.Empty<QuarantineFileSummary>();
    private readonly List<(Button Button, QuarantineFileSummary Item)> _quarantinePurgeButtons = new();
    private bool _quarantineLoading;
    private string? _quarantineError;

    private sealed record LiveStorageTemperature(double? TemperatureC, string Source, string Status, DateTimeOffset CapturedAtUtc);

    public MainWindow()
    {
        InitializeComponent();
        _userSettings = UserAppSettingsStore.Load(out _);
        ThemeService.ThemeChanged += UpdateThemeToggleButton;
        Closed += (_, _) =>
        {
            ThemeService.ThemeChanged -= UpdateThemeToggleButton;
            _windowClosing = true;
            _networkDiagnosticCts?.Cancel();
            _stabilityTestCts?.Cancel();
            _cpuPathBenchmarkCts?.Cancel();
            _presentMonCaptureCts?.Cancel();
            StopBackgroundMonitoring();
            StopTrayMetricsMonitoring();
            _gameOverlay?.Close();
            _gpuStressWindow?.Close();
            _gameOverlay = null;
            if (_trayIcon is not null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            _ownedTrayIcon?.Dispose();
            _ownedTrayIcon = null;
            _trayMenu?.Dispose();
            _trayMenu = null;
        };
        _cpuClockTimer.Tick += async (_, _) => await RefreshLiveCpuClockAsync();
        _liveMetricsTimer.Tick += async (_, _) => await RefreshLivePerformanceMetricsAsync();
        _trayMetricsTimer.Tick += async (_, _) => await RefreshTrayUsageMetricsAsync();
        InitializeDeviceChangeMonitoring();
        ThemeService.LoadAndApply();
        ApplyUiLanguage();
        InitializeTrayIcon();
        UpdateThemeToggleButton();
        UpdateSimulationToggle(true);
        Loaded += async (_, _) =>
        {
            // Start tray sampling immediately; inventory initialization can take several seconds.
            StartTrayMetricsMonitoring();
            await InitializeDesktopAsync();
            StartBackgroundMonitoring();
        };
    }

    internal static string GetShortProductVersion()
    {
        Version? version = typeof(MainWindow).Assembly.GetName().Version;
        return version is null ? "3.2" : $"{version.Major}.{version.Minor}";
    }

    private void InitializeTrayIcon()
    {
        _trayMenu = new Forms.ContextMenuStrip();
        _trayMenu.Items.Add(T("Abrir My Tali"), null, (_, _) => Dispatcher.BeginInvoke(new Action(ShowFromTray)));
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        _trayMenu.Items.Add(T("Sair"), null, (_, _) => Dispatcher.BeginInvoke(new Action(RequestApplicationExit)));

        System.Drawing.Icon icon = System.Drawing.SystemIcons.Application;
        System.Drawing.Icon? ownedIcon = null;
        try
        {
            string? executable = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(executable))
            {
                ownedIcon = System.Drawing.Icon.ExtractAssociatedIcon(executable);
                icon = ownedIcon ?? icon;
            }
        }
        catch { /* A system icon is a safe fallback when the application icon cannot be loaded. */ }

        _ownedTrayIcon = ownedIcon;

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = icon,
            Text = TrayUsagePresentation.FormatTooltip(null, null, null),
            ContextMenuStrip = _trayMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(ShowFromTray));
    }

    private void ShowFromTray()
    {
        if (_exitRequested) return;
        Show();
        WindowState = WindowState.Normal;
        Activate();
        StartBackgroundMonitoring();
    }

    private void StartTrayMetricsMonitoring()
    {
        if (_windowClosing) return;
        _hardwareSensorCollector ??= new LibreHardwareSensorCollector();
        if (!_trayMetricsTimer.IsEnabled) _trayMetricsTimer.Start();
        _ = RefreshTrayUsageMetricsAsync();
    }

    private async Task RefreshTrayUsageMetricsAsync()
    {
        if (_windowClosing || _trayMetricsBusy || !_trayMetricsTimer.IsEnabled) return;
        _trayMetricsBusy = true;
        try
        {
            LiveSystemMetrics metrics = await Task.Run(_trayMetricsCollector.Read);
            HardwareSensorSnapshot? sensors = _latestHardwareSensors;
            if (!_hardwareSensorsBusy)
            {
                _hardwareSensorsBusy = true;
                try
                {
                    sensors = await Task.Run(() => ReadHardwareSensors());
                    _latestHardwareSensors = sensors;
                    if (_activeSection == "perflab" && _labSubTab == "sensors")
                    {
                        RecordSensorHistory(sensors);
                        UpdateHardwareSensorView();
                    }
                    if (_activeSection == "storage")
                        UpdateStorageSensorReadings(sensors);
                }
                finally
                {
                    _hardwareSensorsBusy = false;
                }
            }

            if (_windowClosing || !_trayMetricsTimer.IsEnabled) return;
            _trayCpuPercent = metrics.CpuBusyPercent;
            _trayMemoryPercent = metrics.PhysicalMemoryUsedPercent;
            _latestTrayMetrics = metrics;
            _trayGpuPercent = sensors is not null && DateTimeOffset.UtcNow - sensors.CapturedAtUtc <= TimeSpan.FromSeconds(10)
                ? TrayUsagePresentation.FindGpuUtilizationPercent(sensors)
                : null;
            UpdateTrayIconTooltip();
            UpdateLiveMetricsCard(metrics);
        }
        catch
        {
            if (!_windowClosing && _trayMetricsTimer.IsEnabled)
            {
                _trayCpuPercent = null;
                _trayMemoryPercent = null;
                _trayGpuPercent = null;
                UpdateTrayIconTooltip();
            }
        }
        finally
        {
            _trayMetricsBusy = false;
        }
    }

    private void StopTrayMetricsMonitoring()
    {
        _trayMetricsTimer.Stop();
        _trayCpuPercent = null;
        _trayMemoryPercent = null;
        _trayGpuPercent = null;
        UpdateTrayIconTooltip();
        if (!_liveMetricsTimer.IsEnabled)
        {
            LibreHardwareSensorCollector? sensorCollector = _hardwareSensorCollector;
            _hardwareSensorCollector = null;
            if (sensorCollector is not null)
                _ = Task.Run(sensorCollector.Dispose);
        }
    }

    private void UpdateTrayIconTooltip()
    {
        string summary = TrayUsagePresentation.FormatUsageSummary(_trayCpuPercent, _trayMemoryPercent, _trayGpuPercent);
        if (_trayIcon is not null)
            _trayIcon.Text = TrayUsagePresentation.FormatTooltip(_trayCpuPercent, _trayMemoryPercent, _trayGpuPercent);
        if (TxtLiveUsageSummary is not null)
            TxtLiveUsageSummary.Text = summary;
    }

    private void UpdateTrayUsageFromLiveData(LiveSystemMetrics? metrics, HardwareSensorSnapshot? sensors)
    {
        if (metrics is not null)
        {
            if (metrics.CpuBusyPercent.HasValue) _trayCpuPercent = metrics.CpuBusyPercent;
            if (metrics.PhysicalMemoryUsedPercent.HasValue) _trayMemoryPercent = metrics.PhysicalMemoryUsedPercent;
            _latestTrayMetrics = metrics;
            UpdateLiveMetricsCard(metrics);
        }

        if (sensors is not null)
            _trayGpuPercent = DateTimeOffset.UtcNow - sensors.CapturedAtUtc <= TimeSpan.FromSeconds(10)
                ? TrayUsagePresentation.FindGpuUtilizationPercent(sensors)
                : null;

        UpdateTrayIconTooltip();
    }

    private void RequestApplicationExit()
    {
        _exitRequested = true;
        Close();
    }

    private void StartBackgroundMonitoring()
    {
        if (_windowClosing || !IsVisible || WindowState == WindowState.Minimized) return;
        _hardwareSensorCollector ??= new LibreHardwareSensorCollector();
        if (!_cpuClockTimer.IsEnabled)
        {
            _cpuClockTimer.Start();
            _ = RefreshLiveCpuClockAsync();
        }
        if (!_liveMetricsTimer.IsEnabled) _liveMetricsTimer.Start();
    }

    private void StopBackgroundMonitoring()
    {
        _cpuClockTimer.Stop();
        _liveMetricsTimer.Stop();
        if (!_trayMetricsTimer.IsEnabled)
        {
            _hardwareSensorCollector?.Dispose();
            _hardwareSensorCollector = null;
        }
    }

    private HardwareSensorSnapshot ReadHardwareSensors(bool retry = false)
    {
        _hardwareSensorCollector ??= new LibreHardwareSensorCollector();
        return retry ? _hardwareSensorCollector.Retry() : _hardwareSensorCollector.Read();
    }

    private async Task InitializeDesktopAsync()
    {
        var savedHistory = LocalActivityHistoryStore.Load();
        if (savedHistory.IntegrityValid) _activityHistory.AddRange(savedHistory.Entries);
        else
        {
            _activityHistoryError = savedHistory.Error ?? "Não foi possível validar o histórico local.";
            _activityHistoryWritesDisabled = !savedHistory.IsTransientIoFailure;
        }
        if (_activityHistory.LastOrDefault() is { } lastActivity)
        {
            _lastActivityCategory = lastActivity.Category;
            _lastActivityAtUtc = lastActivity.TimestampUtc;
        }

        _userSettings = UserAppSettingsStore.Load(out string? settingsWarning);
        ApplyUiLanguage();
        _wizardGoal = _userSettings.SelectedGoal;
        _selectedGoalProfile = GetGoalProfile(_wizardGoal);
        _lastSessionId = _userSettings.LastSessionId;
        if (!string.IsNullOrWhiteSpace(_lastSessionId))
            TxtLastSession.Text = $"Última sessão lembrada: {_lastSessionId} · o Broker ainda verificará o diário antes de reverter";
        UpdateOperationalSummary();
        if (settingsWarning is not null)
            AppendLog($"[Preferências] {settingsWarning}");

        if (BenchmarkHistoryStore.TryLoadRuns(out var savedRuns))
        {
            _baselineRuns.AddRange(savedRuns.Where(x => x.GroupName is not null &&
                (string.Equals(x.GroupName, "Baseline", StringComparison.OrdinalIgnoreCase) || string.Equals(x.GroupName, "Antes", StringComparison.OrdinalIgnoreCase))));
            _candidateRuns.AddRange(savedRuns.Where(x => x.GroupName is not null &&
                (string.Equals(x.GroupName, "Candidato", StringComparison.OrdinalIgnoreCase) || string.Equals(x.GroupName, "Depois", StringComparison.OrdinalIgnoreCase))));
            _unassignedPerformanceRuns.AddRange(savedRuns.Where(x => string.IsNullOrWhiteSpace(x.GroupName)));
        }
        else
        {
            _performanceHistoryError = "O arquivo de medições anteriores não pôde ser lido. Ele foi preservado e não será substituído automaticamente.";
        }

        LoadKnowledgeBaseSafe();
        _termsRecord = TermsRepository.LoadMachineOrUser();
        UpdateTermsButtonBadge();
        _snapshot = SnapshotCache.Load(DateTimeOffset.UtcNow);
        _snapshotIsCached = _snapshot is not null;
        if (_snapshot is not null)
            TxtMachineSummary.Text = $"Snapshot local · {_snapshot.MachineModel}";
        RenderActiveSection();
        await RefreshHardwareAsync();

        if (TermsRepository.NeedsReacceptance(_termsRecord))
            ShowTermsModal();
    }

    private void UpdateTermsButtonBadge()
    {
        bool accepted = TermsRepository.CanExecuteProtectedOperation(_termsRecord);
        BtnTermsStatus.Content = T(accepted ? "Termos Aceitos" : "Aceitar Termos (!)");
        BtnTermsStatus.Foreground = (Brush)FindResource(accepted ? "SuccessBrush" : "WarningBrush");
    }

    private void LoadKnowledgeBaseSafe()
    {
        try
        {
            string kbPath = Path.Combine(AppContext.BaseDirectory, "knowledge-base.json");
            if (File.Exists(kbPath))
            {
                _kb = KnowledgeStore.LoadFromFile(kbPath);
                AppendLog($"[Conhecimento] Base operacional carregada (schema {_kb.SchemaVersion}, {_kb.DriverEvidenceMatrix.Count} linhas de evidência de drivers).");
            }
        }
        catch (Exception ex)
        {
            AppendLog($"[Aviso] Base de conhecimento externa indisponível: {ex.Message}");
        }
    }

    private async Task RefreshHardwareAsync(bool fromDeviceChange = false)
    {
        if (_hardwareRefreshInProgress)
        {
            if (fromDeviceChange) _deviceChangePending = true;
            return;
        }

        _hardwareRefreshInProgress = true;
        if (!fromDeviceChange)
        {
            _deviceChangePending = false;
            _deviceChangeDebounceTimer.Stop();
        }

        TxtLockStatus.Text = "Atualizando inventário em segundo plano…";
        BtnRefreshHw.IsEnabled = false;
        try
        {
            var collected = await Task.Run(() =>
            {
                var preflight = WindowsCollectors.RunPreflightCheck();
                var snapshot = WindowsCollectors.CollectFullSnapshot(preflight, includeScheduledStartupTasks: true);
                return (Snapshot: snapshot, Preflight: preflight);
            });
            _snapshot = collected.Snapshot;
            _snapshotIsCached = false;
            _snapshotError = null;
            _lastPreflight = collected.Preflight;
            try { SnapshotCache.Save(_snapshot); }
            catch (Exception cacheEx) { AppendLog($"[Aviso] Inventário atualizado, mas não foi possível salvar a cópia local: {cacheEx.Message}"); }
            TxtMachineSummary.Text = $"{_snapshot.Cpu.Name} · {_snapshot.Gpus.FirstOrDefault()?.Name ?? "GPU"}";
            AppendLog($"[Diagnóstico] Snapshot coletado ({_snapshot.MachineModel}, RAM {_snapshot.RamTotalGB:0.#} GB, Build {_snapshot.Windows.Build}).");
            RenderActiveSection();
        }
        catch (Exception ex)
        {
            _snapshotError = ex.Message;
            AppendLog($"[Erro] Falha ao coletar snapshot: {ex}");
            TxtMachineSummary.Text = _snapshot is null
                ? "Inventário indisponível"
                : "Snapshot local · atualização falhou";
            RenderActiveSection();
        }
        finally
        {
            _hardwareRefreshInProgress = false;
            BtnRefreshHw.IsEnabled = true;
            TxtLockStatus.Text = "Estado: Pronto | asInvoker (UAC apenas via Broker)";
            if (_deviceChangePending && !_windowClosing)
                _deviceChangeDebounceTimer.Start();
        }
    }

    private void ThemeMode_Click(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        ThemeService.SetPreference(ThemeService.IsDarkTheme ? ThemePreference.Light : ThemePreference.Dark);
        UpdateThemeToggleButton();
        UpdateTermsButtonBadge();
        UpdateSimulationToggle(_modeLock.CurrentMode == OperationalMode.Simulacao);
        RenderActiveSection();
    }

    private void UpdateThemeToggleButton()
    {
        if (!IsInitialized) return;
        BtnThemeToggle.Content = new TextBlock
        {
            Text = ThemeService.IsDarkTheme ? "☾" : "☀",
            FontFamily = new FontFamily("Segoe UI Symbol"),
            FontSize = 18
        };
        string current = T(ThemeService.IsDarkTheme ? "Escuro" : "Claro");
        string next = T(ThemeService.IsDarkTheme ? "Claro" : "Escuro");
        BtnThemeToggle.ToolTip = string.Format(CultureInfo.CurrentCulture, T("Tema {0} ativo · clique para mudar para o tema {1}"), current, next);
        AutomationProperties.SetName(BtnThemeToggle, string.Format(CultureInfo.CurrentCulture, T("Tema {0} ativo · clique para mudar para o tema {1}"), current, next));
    }

    private static string GetThemePreferenceLabel() => ThemeService.Preference switch
    {
        ThemePreference.Dark => "Escuro",
        ThemePreference.Light => "Claro",
        _ => "Automático"
    };

    private void BtnTermsStatus_Click(object sender, RoutedEventArgs e) => ShowTermsModal();

    private void ShowTermsModal()
    {
        ModalContentPanel.Children.Clear();
        ModalContentPanel.Children.Add(new TextBlock
        {
            Text = $"Termos de Aceitação e Segurança — Versão {TermsRepository.CurrentVersion}",
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("AccentPrimary"),
            Margin = new Thickness(0, 0, 0, 6)
        });
        ModalContentPanel.Children.Add(new TextBlock
        {
            Text = "Antes de aplicar otimizações, reparos ou limpeza, leia as diretrizes operacionais e limites de responsabilidade.",
            FontSize = 12.5,
            Foreground = (Brush)FindResource("TextMuted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        foreach (var sec in TermsRepository.Sections)
        {
            var card = new Border
            {
                Background = (Brush)FindResource("BgDeep"),
                BorderBrush = (Brush)FindResource("BorderSubtle"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(18),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 6)
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = $"{sec.Id}. {sec.Title}", FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = (Brush)FindResource("TextPrimary") });
            sp.Children.Add(new TextBlock { Text = sec.Summary, FontSize = 12, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            card.Child = sp;
            ModalContentPanel.Children.Add(card);
        }

        var chkAgree = new CheckBox
        {
            Content = "Li e concordo integralmente com os Termos de Aceitação e limites técnicos do My Tali.",
            Foreground = (Brush)FindResource("TextPrimary"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 10, 0, 12)
        };
        ModalContentPanel.Children.Add(chkAgree);

        var btnRow = new WrapPanel { Orientation = Orientation.Horizontal };
        var btnAccept = new Button { Content = "Aceitar e continuar", Style = (Style)FindResource("PrimaryBtn"), IsEnabled = false, Margin = new Thickness(0, 0, 10, 0) };
        var btnDecline = new Button { Content = "Não aceito (apenas leitura)", Style = (Style)FindResource("SecondaryBtn") };
        var btnClose = new Button { Content = "Fechar (manter escolha)", Style = (Style)FindResource("SecondaryBtn"), Margin = new Thickness(10, 0, 0, 0) };

        chkAgree.Checked += (_, _) => btnAccept.IsEnabled = true;
        chkAgree.Unchecked += (_, _) => btnAccept.IsEnabled = false;

        btnAccept.Click += (_, _) =>
        {
            // C3: register acceptance once per machine; record timestamp, version, terms hash, user/machine.
            // Machine-level preferred; falls back to per-user if %ProgramData% isn't writable. Never reopens if version unchanged.
            _termsRecord = TermsRepository.SaveAcceptanceMachineOrUser(Environment.UserName);
            TermsRepository.SaveToLocalAppData(_termsRecord); // per-user compat copy
            BrokerDispatcher.AuditGovernanceDecision(_sysRoot, "terms-accepted", $"Versão {TermsRepository.CurrentVersion}");
            UpdateTermsButtonBadge();
            ModalOverlay.Visibility = Visibility.Collapsed;
            AppendLog($"[Governança] Termos {TermsRepository.CurrentVersion} aceitos e registrados nesta máquina.");
            RenderActiveSection();
        };

        btnDecline.Click += (_, _) =>
        {
            ModalOverlay.Visibility = Visibility.Collapsed;
            AppendLog("[Governança] Termos recusados: aplicativo permanece em modo leitura (alterações bloqueadas).");
            RenderActiveSection();
        };

        btnClose.Click += (_, _) => ModalOverlay.Visibility = Visibility.Collapsed;

        btnRow.Children.Add(btnAccept);
        btnRow.Children.Add(btnDecline);
        btnRow.Children.Add(btnClose);
        ModalContentPanel.Children.Add(btnRow);
        ModalOverlay.Visibility = Visibility.Visible;
    }

    private void ShowIntegrityGateModal()
    {
        ModalContentPanel.Children.Clear();
        ModalContentPanel.Children.Add(new TextBlock
        {
            Text = "Antes de otimizar, recomendamos verificar a integridade do Windows",
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("AccentPrimary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        });
        ModalContentPanel.Children.Add(new TextBlock
        {
            Text = "A verificação completa consulta o DISM e o SFC, além dos serviços e do espaço livre. O Windows pode pedir autorização administrativa; nenhum reparo será feito.",
            FontSize = 12.5,
            Foreground = (Brush)FindResource("TextMuted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        var resultTxt = new TextBlock
        {
            Text = _integrityGate.Summary,
            FontSize = 12,
            Foreground = (Brush)FindResource("TextPrimary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        };
        ModalContentPanel.Children.Add(resultTxt);

        var chkSkipRisk = new CheckBox
        {
            Content = "Entendo os riscos de otimizar sem checagem prévia (bloqueios rígidos BLK-01..24 e de hardware continuam ativos).",
            Foreground = (Brush)FindResource("TextPrimary"),
            Margin = new Thickness(0, 6, 0, 12)
        };
        ModalContentPanel.Children.Add(chkSkipRisk);

        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        var btnVerify = new Button { Content = "1 · Verificar integridade agora", Style = (Style)FindResource("PrimaryBtn"), Margin = new Thickness(0, 0, 8, 8) };
        var btnSkip = new Button { Content = "2 · Pular por conta e risco", Style = (Style)FindResource("SecondaryBtn"), IsEnabled = false, Margin = new Thickness(0, 0, 8, 8) };
        var btnCancel = new Button { Content = "3 · Cancelar", Style = (Style)FindResource("SecondaryBtn"), Margin = new Thickness(0, 0, 0, 8) };

        chkSkipRisk.Checked += (_, _) => btnSkip.IsEnabled = true;
        chkSkipRisk.Unchecked += (_, _) => btnSkip.IsEnabled = false;

        btnVerify.Click += async (_, _) =>
        {
            btnVerify.IsEnabled = false;
            btnSkip.IsEnabled = false;
            btnCancel.IsEnabled = false;
            SetUiLocked(true, "Verificando integridade e segurança do Windows em segundo plano…");
            resultTxt.Text = "Solicitando a verificação somente leitura ao Broker restrito. Nenhum reparo será executado...";
            try
            {
                BrokerResponse check = await RequestSystemHealthCheckAsync();
                if (!check.Success || check.HealthCheck is null || check.Preflight is null)
                {
                    resultTxt.Text = $"A verificação não foi concluída. Nenhuma alteração foi feita. {check.Message}";
                    AppendLog($"[Integridade] {check.Message}");
                    return;
                }

                _lastHealthCheck = check.HealthCheck;
                _lastPreflight = check.Preflight;
                _integrityGate = WizardEngine.BuildIntegrityVerificationState(
                    check.HealthCheck.FreeSpaceOk,
                    check.HealthCheck.ServicesHealthy,
                    check.Preflight.Severity,
                    check.HealthCheck.DimsStatus,
                    check.HealthCheck.SfcStatus);
                AppendLog($"[Integridade] {_integrityGate.Summary}");
                ModalOverlay.Visibility = Visibility.Collapsed;
                StartSequentialWizardInternal();
            }
            catch (Exception ex)
            {
                resultTxt.Text = "Não foi possível concluir a verificação. Nenhuma alteração foi aplicada. Você pode tentar novamente ou cancelar.";
                AppendLog($"[Erro] Verificação antes do assistente não concluída: {ex}");
            }
            finally
            {
                SetUiLocked(false);
                if (ModalOverlay.Visibility == Visibility.Visible)
                {
                    btnVerify.IsEnabled = true;
                    btnSkip.IsEnabled = chkSkipRisk.IsChecked == true;
                    btnCancel.IsEnabled = true;
                }
            }
        };

        btnSkip.Click += (_, _) =>
        {
            _integrityGate = WizardEngine.BuildSkippedIntegrityState(riskAcknowledged: true);
            BrokerDispatcher.AuditGovernanceDecision(_sysRoot, "integrity-skipped-with-risk", _integrityGate.Summary);
            AppendLog($"[Auditoria] {_integrityGate.Summary}");
            ModalOverlay.Visibility = Visibility.Collapsed;
            StartSequentialWizardInternal();
        };

        btnCancel.Click += (_, _) =>
        {
            _integrityGate = new IntegrityGateState(IntegrityGateStatus.Cancelled, DateTimeOffset.UtcNow, "Assistente cancelado pelo usuário na etapa de integridade.", false, true);
            ModalOverlay.Visibility = Visibility.Collapsed;
            RenderActiveSection();
        };

        actions.Children.Add(btnVerify);
        actions.Children.Add(btnSkip);
        actions.Children.Add(btnCancel);
        ModalContentPanel.Children.Add(actions);
        ModalOverlay.Visibility = Visibility.Visible;
    }

    private async Task<BrokerResponse> RequestSystemHealthCheckAsync()
    {
        BrokerResponse session = await _broker.EnsureElevatedSessionAsync();
        if (!session.Success) return session;

        return await _broker.SendAsync(
            new BrokerRequest(BrokerCommandType.VerifySystemHealth, null, null, SimulationOnly: false),
            allowLaunchUac: false);
    }

    private void StartSequentialWizardInternal()
    {
        if (_snapshot is null) return;
        _selectedGoalProfile = GetGoalProfile(_wizardGoal);
        _wizardSteps = WizardEngine.BuildSequentialSteps(_snapshot, _wizardGoal);
        _wizardIndex = 0;
        _wizardDecisions.Clear();
        _wizardActive = true;
        _activeSection = "optimization";
        _optSubTab = "wizard";
        RenderActiveSection();
    }

    private async void ChkSimulation_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _simulationToggleTransition) return;
        bool sim = ChkSimulation.IsChecked == true;
        try
        {
            if (_modeLock.TransactionInProgress)
                throw new InvalidOperationException("Aguarde a operação atual terminar antes de trocar o modo.");

            if (sim)
            {
                _modeLock.SetMode(OperationalMode.Simulacao);
                UpdateSimulationToggle(true);
                AppendLog("[Modo] Simulação ativada; nenhuma nova alteração será aplicada.");
                RenderActiveSection();
                return;
            }

            if (!TermsRepository.CanExecuteProtectedOperation(_termsRecord))
            {
                SetSimulationToggle(true);
                AppendLog("[Bloqueio] Aceite os Termos de Aceitação antes de autorizar a sessão administrativa.");
                RenderActiveSection();
                ShowTermsModal();
                return;
            }

            ChkSimulation.IsEnabled = false;
            TxtLockStatus.Text = "Solicitando autorização do Windows para a sessão restrita…";
            BrokerResponse result = await _broker.EnsureElevatedSessionAsync();
            if (!result.Success)
            {
                SetSimulationToggle(true);
                TxtLockStatus.Text = result.Message;
                AppendLog($"[Acesso administrativo] {result.Message}");
                RenderActiveSection();
                return;
            }

            _modeLock.SetMode(OperationalMode.AplicacaoReal);
            UpdateSimulationToggle(false);
            TxtLockStatus.Text = "Aplicação real autorizada para esta janela; o Broker restrito será reutilizado.";
            AppendLog($"[Acesso administrativo] {result.Message}");
            RenderActiveSection();
        }
        catch (InvalidOperationException ex)
        {
            SetSimulationToggle(_modeLock.CurrentMode == OperationalMode.Simulacao);
            AppendLog($"[Bloqueio] {ex.Message}");
            RenderActiveSection();
        }
        catch (Exception ex)
        {
            SetSimulationToggle(true);
            TxtLockStatus.Text = "Não foi possível iniciar a sessão administrativa. Nenhuma alteração foi feita.";
            AppendLog($"[Acesso administrativo] Falha ao iniciar o Broker ({ex.GetType().Name}).");
            RenderActiveSection();
        }
        finally
        {
            ChkSimulation.IsEnabled = !_modeLock.TransactionInProgress;
        }
    }

    private void SetSimulationToggle(bool simulation)
    {
        _simulationToggleTransition = true;
        try { ChkSimulation.IsChecked = simulation; }
        finally { _simulationToggleTransition = false; }
        UpdateSimulationToggle(simulation);
    }

    private void UpdateSimulationToggle(bool simulation)
    {
        ChkSimulation.Content = T(simulation ? "Simulação ligada · sem alterações" : "Aplicação real · acesso desta janela");
        ChkSimulation.ToolTip = simulation
            ? T("Simulação: nenhuma alteração será aplicada.")
            : T("Ações reais usam somente comandos autorizados do Broker e pedem confirmação quando necessário.");
        ChkSimulation.Foreground = (Brush)FindResource(simulation ? "SuccessBrush" : "WarningBrush");
        UpdateQuarantinePurgeButtonStates();
        UpdateOperationalSummary();
    }

    private void UpdateOperationalSummary()
    {
        if (!IsInitialized) return;
        bool simulation = _modeLock.CurrentMode == OperationalMode.Simulacao;
        bool brokerActive = _broker.ElevatedSessionActive;
        string brokerStatus = brokerActive
            ? T("autorizado nesta janela")
            : simulation ? T("inativo; simulação não precisa dele") : T("sem resposta");
        TxtOperationalState.Text = $"{T(simulation ? "Simulação" : "Aplicação real")} · Broker {brokerStatus}";
        TxtOperationalState.Foreground = (Brush)FindResource(brokerActive ? (simulation ? "SuccessBrush" : "WarningBrush") : simulation ? "SuccessBrush" : "DangerBrush");
        TxtLastActivitySummary.Text = _lastActivityAtUtc is DateTimeOffset timestamp
            ? $"{T("Última atividade")}: {_lastActivityCategory} · {timestamp.ToLocalTime():dd/MM HH:mm}"
            : T("Última atividade: nenhuma registrada");
    }

    private void PersistUserSettings()
    {
        try
        {
            _userSettings = new UserAppSettings(
                SchemaVersion: 1,
                SelectedGoal: _wizardGoal,
                LastSessionId: _lastSessionId,
                UiLanguageCulture: UiLanguageCatalog.Normalize(_userSettings.UiLanguageCulture));
            UserAppSettingsStore.Save(_userSettings);
            _settingsWriteWarningShown = false;
        }
        catch (Exception ex)
        {
            if (_settingsWriteWarningShown) return;
            _settingsWriteWarningShown = true;
            TxtLockStatus.Text = "As preferências ou a referência da última sessão não puderam ser salvas.";
            AppendLog($"[Preferências] Não foi possível salvar os dados locais ({ex.GetType().Name}). A operação do Windows não foi desfeita por isso.");
        }
    }

    private void UpdateQuarantinePurgeButtonStates()
    {
        bool realMode = _modeLock.CurrentMode == OperationalMode.AplicacaoReal;
        foreach ((Button button, QuarantineFileSummary item) in _quarantinePurgeButtons)
        {
            button.IsEnabled = item.IntegrityVerified && realMode && !_quarantineLoading;
            button.ToolTip = !item.IntegrityVerified
                ? "Bloqueado: o arquivo não passou na verificação de integridade."
                : !realMode
                    ? "Ative Aplicação real para solicitar a confirmação individual do Broker."
                    : "Exclui somente este arquivo após confirmação e nova validação pelo Broker.";
        }
    }

    private void NavButton_Click(object sender, RoutedEventArgs e)
    {
        if (_modeLock.TransactionInProgress) return;
        if (sender is Button btn && btn.Tag is string tag)
        {
            _activeSection = tag;
            RenderActiveSection();
        }
    }

    private void ToggleLogPanel_Click(object sender, RoutedEventArgs e)
    {
        bool showDetails = LogDetailsPanel.Visibility != Visibility.Visible;
        LogDetailsPanel.Visibility = showDetails ? Visibility.Visible : Visibility.Collapsed;
        LogPanelRow.Height = new GridLength(showDetails ? 112 : 44);
        BtnLogToggle.Content = showDetails ? "Ocultar detalhes" : "Ver detalhes do registro";
        if (showDetails && LstConsoleLog.Items.Count > 0)
            LstConsoleLog.ScrollIntoView(LstConsoleLog.Items[0]);
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ModalOverlay.Visibility == Visibility.Visible) return;
        if (_activeSection != "optimization" || _optSubTab != "wizard" || !_wizardActive || _wizardIndex >= _wizardSteps.Count)
            return;

        if (_useCompleteOptimization || _modeLock.TransactionInProgress || Keyboard.FocusedElement is TextBox) return;

        var step = _wizardSteps[_wizardIndex];
        if (e.Key is Key.D1 or Key.NumPad1)
        {
            e.Handled = true;
            await ApplyCurrentWizardStepAsync(step);
        }
        else if (e.Key is Key.D2 or Key.NumPad2)
        {
            e.Handled = true;
            SkipCurrentWizardStep(step);
        }
        else if (e.Key is Key.D3 or Key.NumPad3)
        {
            e.Handled = true;
            if (_activeWizardExpander is not null)
                _activeWizardExpander.IsExpanded = !_activeWizardExpander.IsExpanded;
        }
    }

    private async void BtnRefreshHw_Click(object sender, RoutedEventArgs e) => await RefreshHardwareAsync();

    private async void BtnPreflight_Click(object sender, RoutedEventArgs e)
    {
        SetUiLocked(true, "Verificando segurança e espaço em disco...");
        string status = "Estado: Pronto | asInvoker (UAC apenas via Broker)";
        try
        {
            _lastPreflight = await Task.Run(WindowsCollectors.RunPreflightCheck);
            AppendLog($"[Verificação de segurança] Severidade={_lastPreflight.Severity} | Defender={_lastPreflight.DefenderActive} | Tempo Real={_lastPreflight.RealTimeEnabled} | Ameaças={_lastPreflight.ActiveThreatsCount}");
            RenderActiveSection();
        }
        catch (Exception ex)
        {
            status = "Verificação de segurança não concluída; nenhum dado novo foi confirmado.";
            AppendLog($"[Erro] Verificação de segurança não concluída: {ex}");
        }
        finally
        {
            SetUiLocked(false, status);
        }
    }

    private async Task<bool> ExecuteBrokerOperationAsync(
        BrokerCommandType command, string? targetId = null, string? sessionId = null, string? operationId = null,
        string? serviceStartMode = null, bool? scheduledTaskEnabled = null)
    {
        bool simOnly = _modeLock.CurrentMode == OperationalMode.Simulacao;
        if (_snapshotIsCached || _snapshotError is not null || _snapshot is null || _lastPreflight is null)
        {
            AppendLog("[Bloqueio] Atualize o inventário e execute um pre-flight válido nesta sessão antes de iniciar uma operação protegida.");
            return false;
        }

        if (!simOnly && !TermsRepository.CanExecuteProtectedOperation(_termsRecord))
        {
            AppendLog("[Bloqueio] Aceite os Termos de Aceitação antes de executar operações protegidas.");
            ShowTermsModal();
            return false;
        }

        OperationalMode mode;
        try
        {
            mode = _modeLock.BeginTransactionSnapshot();
        }
        catch (InvalidOperationException ex)
        {
            AppendLog($"[Bloqueio] {ex.Message}");
            return false;
        }

        string busyStatus = command switch
        {
            BrokerCommandType.PurgeQuarantineAll =>
                $"Excluindo definitivamente {_quarantineItems.Count(item => item.IntegrityVerified)} item(ns) confirmados da quarentena. Cada arquivo é conferido antes de apagar; o tempo depende do disco. Mantenha o My Tali aberto.",
            BrokerCommandType.PurgeQuarantine => "Conferindo e excluindo o arquivo selecionado da quarentena. Mantenha o My Tali aberto.",
            BrokerCommandType.QuarantineSafePaths => "Conferindo e movendo os temporários selecionados para a quarentena. Mantenha o My Tali aberto.",
            _ => $"Executando {command} ({targetId ?? sessionId ?? "global"})..."
        };
        SetUiLocked(true, busyStatus);
        DateTimeOffset operationStartedUtc = DateTimeOffset.UtcNow;
        var operationTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        // C5: honest progress next to elapsed time. Indeterminate when not measurable; never invent %.
        var progressTracker = new OperationProgressTracker(command.ToString(), cancellable: true, startedUtc: operationStartedUtc);
        progressTracker.Report("executando");
        if (OperationProgressBar is not null) OperationProgressBar.Visibility = Visibility.Visible;
        operationTimer.Tick += (_, _) =>
        {
            double elapsedSeconds = (DateTimeOffset.UtcNow - operationStartedUtc).TotalSeconds;
            TxtLockStatus.Text = $"{busyStatus} Tempo decorrido: {elapsedSeconds:0} s.";
            OperationProgressSnapshot snap = progressTracker.Snapshot(DateTimeOffset.UtcNow);
            if (TxtOperationProgress is not null) TxtOperationProgress.Text = snap.ProgressText;
            if (OperationProgressBar is not null)
            {
                OperationProgressBar.IsIndeterminate = snap.IsIndeterminate;
                if (snap.Percent is double pct) OperationProgressBar.Value = pct;
            }
        };
        operationTimer.Start();
        string completionStatus = "A operação não foi confirmada. Consulte o histórico.";
        try
        {
            simOnly = mode == OperationalMode.Simulacao;
            string profile = _wizardGoal is WizardGoal.GamingCompetitivo or WizardGoal.BaixaLatencia
                ? "Competitivo"
                : "Essencial";
            string? requestSessionId = command == BrokerCommandType.PurgeQuarantineAll
                ? null
                : sessionId ?? _lastSessionId;
            var req = new BrokerRequest(command, targetId, requestSessionId, simOnly, profile, operationId,
                serviceStartMode, scheduledTaskEnabled);
            BrokerResponse resp = await _broker.SendAsync(req, _lastPreflight, _snapshot);

            if (resp.Success && command == BrokerCommandType.RevertSession)
            {
                _lastSessionId = null;
                TxtLastSession.Text = "Sessão revertida; nenhuma sessão pendente.";
                PersistUserSettings();
            }
            else if (resp.Success && !string.IsNullOrWhiteSpace(resp.SessionId))
            {
                _lastSessionId = resp.SessionId;
                TxtLastSession.Text = $"Última sessão: {_lastSessionId}";
                PersistUserSettings();
            }

            RecordQuarantineResults(resp);
            AppendLog(resp.Success ? $"[OK] {resp.Message}" : $"[RECUSADO] {resp.Message}");
            if (resp.Success)
            {
                string operationLabel = GetOperationActivityLabel(command, targetId);
                _lastActivityCategory = simOnly ? $"Simulação: {operationLabel}" : operationLabel;
                _lastActivityAtUtc = DateTimeOffset.UtcNow;
                UpdateOperationalSummary();
            }
            bool restartRequired = !simOnly && resp.Success && command == BrokerCommandType.ApplyCatalogItem &&
                CatalogRepository.Items.FirstOrDefault(item => item.Id.Equals(targetId, StringComparison.OrdinalIgnoreCase))?.RequiresReboot == true;
            bool serviceStartupPending = !simOnly && resp.Success && command == BrokerCommandType.ManageStartupService;
            bool scheduledTaskPending = !simOnly && resp.Success && command == BrokerCommandType.ManageScheduledTask;
            completionStatus = command == BrokerCommandType.PurgeQuarantineAll
                ? resp.Success
                    ? "Exclusão conjunta concluída; a lista da quarentena foi atualizada."
                    : "A exclusão conjunta foi interrompida ou recusada. Confira o histórico e a lista atualizada antes de tentar de novo."
                : resp.Success
                ? simOnly
                    ? "Simulação validada; nenhuma alteração foi feita no Windows."
                    : serviceStartupPending
                        ? "Inicialização do serviço alterada. A nova configuração vale nas próximas tentativas; reinicie o Windows se quiser garantir que serviços já carregados sejam relidos."
                    : scheduledTaskPending
                        ? "Tarefa agendada atualizada. A mudança vale para execuções futuras; uma execução que já começou não será interrompida."
                    : restartRequired
                        ? "Ajuste aplicado; reinicie o Windows para que a alteração entre em vigor. O diário da sessão mantém a possibilidade de reversão verificada."
                        : "O executor informou conclusão. Confira o estado atualizado e o histórico antes de repetir."
                : "A operação não foi concluída. Consulte o histórico para ver o motivo.";
            if (restartRequired)
            {
                _lastActivityCategory = "Alteração aplicada · reinicialização pendente";
                _lastActivityAtUtc = DateTimeOffset.UtcNow;
                UpdateOperationalSummary();
            }
            if (_broker.ElevatedSessionActive)
                completionStatus += " O acesso do Broker permanece ativo nesta janela; ações de alto impacto ainda pedem confirmação individual.";
            if (!simOnly && command is (BrokerCommandType.QuarantineSafePaths or BrokerCommandType.PurgeQuarantine or BrokerCommandType.PurgeQuarantineAll))
            {
                if (command == BrokerCommandType.PurgeQuarantineAll && resp.QuarantineItems is not null)
                {
                    _quarantineItems = resp.QuarantineItems;
                    _quarantineError = null;
                    _quarantineInventoryChecked = true;
                }
                else
                {
                    await RefreshQuarantineInventoryWithActiveBrokerAsync();
                }
            }
            else if (!simOnly && resp.Success)
                _snapshot = await Task.Run(() => WindowsCollectors.CollectFullSnapshot(includeScheduledStartupTasks: true));
            RenderActiveSection();
            return resp.Success;
        }
        catch (Exception ex)
        {
            AppendLog($"[Erro] {ex.Message}");
            completionStatus = "A operação falhou ou não pôde ser confirmada. Consulte o histórico antes de tentar novamente.";
            return false;
        }
        finally
        {
            operationTimer?.Stop();
            if (OperationProgressBar is not null) { OperationProgressBar.IsIndeterminate = false; OperationProgressBar.Value = 0; OperationProgressBar.Visibility = Visibility.Collapsed; }
            if (TxtOperationProgress is not null) TxtOperationProgress.Text = "";
            _modeLock.EndTransaction();
            SetUiLocked(false, completionStatus);
        }
    }

    private void SetUiLocked(bool locked, string? status = null)
    {
        ChkSimulation.IsEnabled = !locked;
        BtnRefreshHw.IsEnabled = !locked;
        BtnPreflight.IsEnabled = !locked;
        MainNavigationPanel.IsEnabled = !locked;
        WorkspacePanel.IsEnabled = !locked;
        TxtLockStatus.Text = status ?? (locked ? "Transação em andamento (controles travados)" : "Estado: Pronto | asInvoker (UAC apenas via Broker)");
        UpdateOperationalSummary();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_modeLock.TransactionInProgress)
        {
            e.Cancel = true;
            _exitRequested = false;
            AppendLog("[Proteção] Fechamento bloqueado enquanto há transação ativa em curso.");
            return;
        }

        if (_exitRequested) return;

        e.Cancel = true;
        HideToTray("Janela fechada");
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (_windowClosing || _exitRequested || !IsLoaded) return;
        if (WindowState == WindowState.Minimized)
        {
            HideToTray("Janela minimizada");
            return;
        }

        if (IsVisible)
        {
            _nextStorageTemperatureSampleUtc = DateTimeOffset.MinValue;
            StartBackgroundMonitoring();
        }
    }

    private void HideToTray(string reason)
    {
        bool wasVisible = IsVisible;
        Hide();
        StopBackgroundMonitoring();
        StartTrayMetricsMonitoring();
        if (wasVisible)
            AppendLog($"[Aplicativo] {reason}; My Tali permanece na bandeja e mantém um resumo leve de CPU, RAM e GPU.");
    }

    private void AppendLog(string msg)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
        LstConsoleLog.Items.Insert(0, line);
        if (LogDetailsPanel.Visibility == Visibility.Visible)
            LstConsoleLog.ScrollIntoView(LstConsoleLog.Items[0]);

        _lastActivityCategory = GetLogCategory(msg);
        _lastActivityAtUtc = DateTimeOffset.UtcNow;
        UpdateOperationalSummary();

        var entry = new LocalActivityEntry(DateTimeOffset.UtcNow, GetLogCategory(msg), SanitizeHistoryMessage(msg));
        _activityHistory.Add(entry);
        if (_activityHistory.Count > 500) _activityHistory.RemoveAt(0);
        if (!_activityHistoryWritesDisabled &&
            (_activityHistoryError is null || DateTimeOffset.UtcNow >= _historyNextWriteRetryUtc))
        {
            try
            {
                LocalActivityHistoryStore.Append(entry);
                _historyNextWriteRetryUtc = DateTimeOffset.MinValue;
                if (_activityHistoryError is not null)
                {
                    _activityHistoryError = null;
                    _historyWriteWarningShown = false;
                    if (TxtLockStatus.Text.StartsWith("Histórico local indisponível", StringComparison.Ordinal))
                        TxtLockStatus.Text = "Estado: Pronto | asInvoker (UAC apenas via Broker)";
                }
            }
            catch (Exception ex)
            {
                if (ex is InvalidDataException) _activityHistoryWritesDisabled = true;
                else _historyNextWriteRetryUtc = DateTimeOffset.UtcNow.AddSeconds(5);
                _activityHistoryError = $"O histórico desta sessão permanece na memória, mas não foi salvo localmente ({ex.GetType().Name}, 0x{ex.HResult:X8}).";
                if (!_historyWriteWarningShown)
                {
                    _historyWriteWarningShown = true;
                    TxtLockStatus.Text = "Histórico local indisponível; os registros desta sessão não serão persistidos.";
                }
            }
        }
    }

    private static string GetLogCategory(string message)
    {
        int end = message.IndexOf(']');
        if (message.StartsWith('[') && end > 1)
            return message[1..end];
        return "Atividade";
    }

    private static string GetOperationActivityLabel(BrokerCommandType command, string? targetId) => command switch
    {
        BrokerCommandType.ApplyCatalogItem => CatalogRepository.Items.FirstOrDefault(item =>
            item.Id.Equals(targetId, StringComparison.OrdinalIgnoreCase))?.Name ?? "Ajuste do catálogo",
        BrokerCommandType.ApplyLegacyRepair => $"Reparo assistido {targetId}",
        BrokerCommandType.ManageStartupService => "Alteração da inicialização de serviço",
        BrokerCommandType.ManageScheduledTask => "Alteração de tarefa agendada",
        BrokerCommandType.QuarantineSafePaths => "Quarentena segura",
        BrokerCommandType.PurgeQuarantine => "Exclusão de item da quarentena",
        BrokerCommandType.PurgeQuarantineAll => "Exclusão conjunta da quarentena",
        BrokerCommandType.RevertSession => "Reversão de sessão",
        BrokerCommandType.RevertOperation => "Reversão de alteração individual",
        BrokerCommandType.RepairSystemHealth => "Reparo do Windows",
        BrokerCommandType.ExportDriversPnputil => "Cópia local de drivers",
        _ => "Operação protegida"
    };

    private static string SanitizeHistoryMessage(string message)
    {
        string result = message;
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile))
            result = result.Replace(profile, "[pasta do usuário]", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(Environment.UserName))
            result = result.Replace(Environment.UserName, "[usuário]", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(Environment.MachineName))
            result = result.Replace(Environment.MachineName, "[computador]", StringComparison.OrdinalIgnoreCase);
        try { result = AbsolutePathPattern.Replace(result, "[caminho local]"); }
        catch (RegexMatchTimeoutException) { return "Registro reduzido por conter texto excessivamente longo."; }
        return result.Length <= 512 ? result : result[..512];
    }

    private void RenderActiveSection()
    {
        if (_stabilityTestRunning && (_activeSection != "perflab" || _labSubTab != "stability"))
            _stabilityTestCts?.Cancel();
        if (_cpuPathBenchmarkRunning && (_activeSection != "perflab" || _labSubTab != "cpu-benchmark"))
            _cpuPathBenchmarkCts?.Cancel();
        UpdateNavigationSelection();
        if (_activeSection != "cleanup") _quarantinePurgeButtons.Clear();
        WorkspacePanel.Children.Clear();
        if (!TermsRepository.CanExecuteProtectedOperation(_termsRecord))
        {
            AddSectionCard("Termos de Aceitação Pendentes (Modo Leitura)",
                "As operações de mutação no sistema permanecem bloqueadas até você revisar e aceitar os Termos de Aceitação.");
            AddActionButton("Revisar e Aceitar Termos", ShowTermsModal);
        }

        if (_snapshot is null)
        {
            AddHeader(_activeSection == "dashboard" ? "Seu espaço de desempenho" : GetUnavailableSectionTitle(),
                _activeSection == "dashboard" ? "Um resumo claro do seu computador e das ferramentas compatíveis." : "Esta área continua acessível, mas funções que dependem do inventário ficam bloqueadas até a coleta ser confirmada.");
            if (_snapshotError is null)
                AddSectionCard("Preparando seu computador", "A tela já está pronta. Estamos lendo o inventário do Windows em segundo plano; você pode navegar enquanto a coleta termina.");
            else
            {
                AddSectionCard("Não foi possível ler os dados do computador",
                    "Nenhuma informação estimada foi mostrada. Tente atualizar o inventário; se falhar novamente, abra os detalhes do erro.");
                AddExpandableSection("Detalhes do erro",
                    "Informação técnica local para ajudar a entender a falha.",
                    SanitizeHistoryMessage(_snapshotError));
                AddAsyncActionButton("Tentar atualizar inventário", async () => await RefreshHardwareAsync());
            }
            RenderSectionWithoutSnapshot();
            return;
        }

        if (_snapshotError is not null)
            AddSectionCard(_snapshotIsCached ? "Atualização indisponível — cópia local em uso" : "Atualização falhou — dados anteriores em uso",
                $"Os dados exibidos foram coletados em {_snapshot!.CapturedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm}. A atualização falhou; esses dados não podem autorizar operações protegidas. Tente Recoletar.");

        switch (_activeSection)
        {
            case "dashboard": RenderDashboard(_snapshot); break;
            case "storage": RenderStorageArea(_snapshot); break;
            case "optimization": RenderOptimizationArea(_snapshot); break;
            case "cleanup": RenderCleanup(); break;
            case "diagnostics": RenderDiagnosticsAndSecurityArea(_snapshot); break;
            case "perflab": RenderPerformanceLabArea(_snapshot); break;
            case "aispecialist": RenderAiSpecialistView(_snapshot); break;
            case "history": RenderHistoryView(); break;
            case "settings": RenderSettingsView(); break;
            case "about": RenderAboutView(); break;
            case "more": RenderMoreToolsView(); break;
        }
    }

    private void UpdateNavigationSelection()
    {
        foreach (Button button in MainNavigationPanel.Children.OfType<Button>())
        {
            string selectedSection = _activeSection is "aispecialist" or "history" or "settings"
                ? "more"
                : _activeSection;
            bool selected = string.Equals(button.Tag as string, selectedSection, StringComparison.Ordinal);
            if (selected)
                button.SetResourceReference(Control.BackgroundProperty, "SelectedSurface");
            else
                button.ClearValue(Control.BackgroundProperty);
            button.SetResourceReference(Control.ForegroundProperty, selected ? "AccentPrimary" : "TextMuted");
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private string T(string source) => UiTextCatalog.Translate(source, _userSettings.UiLanguageCulture);

    private void ApplyUiLanguage()
    {
        string cultureName = UiLanguageCatalog.Normalize(_userSettings.UiLanguageCulture);
        _userSettings = _userSettings with { UiLanguageCulture = cultureName };
        var culture = CultureInfo.GetCultureInfo(cultureName);
        System.Threading.Thread.CurrentThread.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Language = XmlLanguage.GetLanguage(culture.IetfLanguageTag);
        Title = $"My Tali {GetShortProductVersion()} — {T("Inteligência e desempenho para Windows 11")}";

        BtnThemeToggle.ToolTip = T("Alternar tema");
        BtnThemeToggle.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, T("Alternar tema"));
        BtnTermsStatus.Content = T(TermsRepository.CanExecuteProtectedOperation(_termsRecord) ? "Termos Aceitos" : "Aceitar Termos (!)");
        BtnRefreshHw.Content = T("Recoletar");
        BtnPreflight.Content = T("Verificar segurança");
        BtnPreflight.ToolTip = T("Consulta o Defender, a proteção em tempo real e ameaças. Não inicia uma verificação de arquivos.");
        TxtMachineSummary.ToolTip = T("Os dados de hardware são coletados localmente e exibidos apenas quando a leitura é confirmada.");
        ChkSimulation.ToolTip = T("Simulação: nenhuma alteração será aplicada.");
        foreach (Button button in MainNavigationPanel.Children.OfType<Button>())
        {
            string? label = (button.Tag as string) switch
            {
                "dashboard" => "Início",
                "storage" => "Armazenamento",
                "optimization" => "Otimizar",
                "cleanup" => "Limpeza",
                "diagnostics" => "Diagnóstico",
                "perflab" => "Desempenho",
                "more" => "Mais",
                "about" => "Sobre",
                _ => null
            };
            if (label is not null) button.Content = T(label);
            string? tooltip = (button.Tag as string) switch
            {
                "storage" => "Volumes, discos físicos e dados de confiabilidade fornecidos pelo Windows",
                "perflab" => "Laboratório de desempenho e PresentMon",
                "more" => "Consultor, histórico, preferências e sobre",
                "about" => "Autoria, informações e homenagem ao My Tali",
                _ => null
            };
            if (tooltip is not null) button.ToolTip = T(tooltip);
        }

        BtnLogToggle.Content = T(LogDetailsPanel.Visibility == Visibility.Visible ? "Ocultar detalhes" : "Ver detalhes do registro");
        if (_trayMenu?.Items.Count >= 3)
        {
            if (_trayMenu.Items[0] is Forms.ToolStripMenuItem openItem) openItem.Text = T("Abrir My Tali");
            if (_trayMenu.Items[2] is Forms.ToolStripMenuItem exitItem) exitItem.Text = T("Sair");
        }
        UpdateTrayIconTooltip();
        UpdateSimulationToggle(_modeLock.CurrentMode == OperationalMode.Simulacao);
        UpdateOperationalSummary();
        UpdateTermsButtonBadge();
    }

    private void AddLanguagePicker()
    {
        var border = new Border
        {
            Background = (Brush)FindResource("BgPanel"),
            BorderBrush = (Brush)FindResource("BorderSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = T("Idioma da interface"),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("AccentPrimary"),
            Margin = new Thickness(0, 0, 0, 6)
        });
        stack.Children.Add(new TextBlock
        {
            Text = T("Escolha um idioma. A interface principal e os comandos comuns serão atualizados; explicações técnicas ainda podem aparecer em português."),
            FontSize = 12.5,
            Foreground = (Brush)FindResource("TextPrimary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });

        var picker = new ComboBox
        {
            MinWidth = 250,
            MaxWidth = 360,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = (Brush)FindResource("BgDeep"),
            Foreground = (Brush)FindResource("TextPrimary"),
            BorderBrush = (Brush)FindResource("BorderSubtle"),
            ToolTip = T("Idioma da interface")
        };
        _languagePickerUpdating = true;
        foreach (UiLanguageOption option in UiLanguageCatalog.All)
        {
            picker.Items.Add(new ComboBoxItem
            {
                Content = $"{option.NativeName} ({option.CultureName})",
                Tag = option.CultureName,
                IsSelected = string.Equals(option.CultureName, _userSettings.UiLanguageCulture, StringComparison.OrdinalIgnoreCase)
            });
        }
        _languagePickerUpdating = false;
        picker.SelectionChanged += (_, _) =>
        {
            if (_languagePickerUpdating || picker.SelectedItem is not ComboBoxItem { Tag: string selectedCulture }) return;
            string normalized = UiLanguageCatalog.Normalize(selectedCulture);
            if (string.Equals(normalized, _userSettings.UiLanguageCulture, StringComparison.Ordinal)) return;
            _userSettings = _userSettings with { UiLanguageCulture = normalized };
            PersistUserSettings();
            ApplyUiLanguage();
            RenderActiveSection();
        };
        stack.Children.Add(picker);
        border.Child = stack;
        WorkspacePanel.Children.Add(border);
    }

    private string GetUnavailableSectionTitle() => _activeSection switch
    {
        "storage" => "Armazenamento",
        "optimization" => "Otimização",
        "cleanup" => "Limpeza segura",
        "diagnostics" => "Diagnóstico e segurança",
        "perflab" => "Laboratório de desempenho",
        "aispecialist" => "Consultor local",
        "history" => "Histórico de atividades",
        "settings" => "Preferências",
        "about" => "Sobre o My Tali",
        "more" => "Mais ferramentas",
        _ => "Seu espaço de desempenho"
    };

    private void RenderSectionWithoutSnapshot()
    {
        switch (_activeSection)
        {
            case "storage":
                AddSectionCard("Inventário de armazenamento indisponível", "Atualize o inventário do Windows. Sem uma leitura atual, o My Tali não deduz o estado dos discos nem preenche valores estimados.");
                break;
            case "optimization" when _optSubTab == "memory":
                RenderMemoryDiagnostics();
                break;
            case "history":
                RenderHistoryView();
                break;
            case "more":
                RenderMoreToolsView();
                break;
            case "settings":
                RenderSettingsView();
                break;
            case "about":
                RenderAboutView();
                break;
            case "cleanup":
                AddSectionCard("Prévia de limpeza indisponível", "A lista de arquivos só será mostrada depois que o inventário e as verificações de segurança forem atualizados. Nenhum arquivo foi selecionado ou alterado.");
                break;
            case "diagnostics":
                AddSectionCard("Verificações que dependem do inventário estão bloqueadas", "Atualize o inventário antes de executar diagnósticos ou solicitar operações. O botão de verificação de segurança no cabeçalho continua disponível.");
                break;
            case "aispecialist":
            AddSectionCard("O consultor precisa de dados confirmados", "O consultor local usa regras determinísticas e precisa do inventário para uma análise contextualizada. Nenhuma resposta foi inferida sem dados.");
                break;
            default:
                AddSectionCard("Dados do computador indisponíveis", "Não é possível gerar recomendações de hardware, iniciar uma sessão guiada ou medir compatibilidade sem um inventário atual.");
                break;
        }
    }

    private void RenderDashboard(SystemSnapshot snap)
    {
        var evals = CatalogRepository.Evaluate(snap).Where(e => e.Applies && e.Needed).ToList();
        string freshness = _snapshotIsCached
            ? $"snapshot local de {snap.CapturedAtUtc.ToLocalTime():dd/MM HH:mm} · {(_snapshotError is null ? "atualizando em segundo plano" : "atualização indisponível")}"
            : $"{snap.MachineModel}  ·  Windows {snap.Windows.Build}  ·  atualizado {snap.CapturedAtUtc.ToLocalTime():dd/MM HH:mm}";
        AddHeader("Seu computador, em um só lugar", freshness);

        var hero = new Border
        {
            Background = (Brush)FindResource("HeroSurfaceBrush"),
            BorderBrush = (Brush)FindResource("BorderSubtle"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(22), Padding = new Thickness(22), Margin = new Thickness(0, 0, 0, 16)
        };
        var heroPrimary = (Brush)FindResource("TextPrimary");
        var heroSecondary = (Brush)FindResource("TextMuted");
        var heroAccent = (Brush)FindResource("AccentPrimary");
        string severity = _lastPreflight?.Severity.ToString() ?? "";
        string heroStatusKey = _lastPreflight is null || severity.Contains("Warn", StringComparison.OrdinalIgnoreCase)
            ? "WarningBrush"
            : severity.Contains("Critical", StringComparison.OrdinalIgnoreCase) || severity.Contains("Blocked", StringComparison.OrdinalIgnoreCase)
                ? "DangerBrush"
                : "SuccessBrush";
        var heroStatusBrush = (Brush)FindResource(heroStatusKey);
        var heroGrid = new Grid(); heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var heroText = new StackPanel();
        heroText.Children.Add(new TextBlock { Text = "VISÃO GERAL DO SISTEMA", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = heroAccent, Margin = new Thickness(0, 0, 0, 7) });
        heroText.Children.Add(new TextBlock { Text = snap.MachineModel, FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = heroPrimary, TextWrapping = TextWrapping.Wrap });
        heroText.Children.Add(new TextBlock { Text = $"{snap.Windows.Caption} · Build {snap.Windows.Build} · {snap.Windows.SupportState}", FontSize = 12, Foreground = heroSecondary, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(heroText, 0); heroGrid.Children.Add(heroText);
        var health = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
        health.Children.Add(new TextBlock { Text = "VERIFICAÇÃO DO WINDOWS", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = heroSecondary, HorizontalAlignment = HorizontalAlignment.Right });
        health.Children.Add(new TextBlock { Text = _lastPreflight is null ? "Verificação pendente" : PreflightSeverityLabel(_lastPreflight.Severity), FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = heroStatusBrush, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 5, 0, 0) });
        Grid.SetColumn(health, 1); heroGrid.Children.Add(health); hero.Child = heroGrid; WorkspacePanel.Children.Add(hero);

        var metrics = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        Border cpuCard = CreateMetricCard("PROCESSADOR", snap.Cpu.Name, $"{snap.Cpu.Cores} núcleos · {snap.Cpu.Threads} threads · clock ao vivo aguardando sensor");
        if (cpuCard.Child is StackPanel cpuStack && cpuStack.Children.Count >= 3)
            _liveCpuClockDetailText = cpuStack.Children[2] as TextBlock;
        metrics.Children.Add(cpuCard);
        metrics.Children.Add(CreateMetricCard("PLACA DE VÍDEO", snap.Gpus.FirstOrDefault()?.Name ?? "Não identificada", snap.Gpus.FirstOrDefault()?.DriverVersion ?? "Driver não disponível"));
        metrics.Children.Add(CreateMetricCard("MEMÓRIA", $"{snap.RamTotalGB:0.#} GB", $"{snap.Dimms.Count} módulos detectados"));
        metrics.Children.Add(CreateMetricCard("ARMAZENAMENTO", snap.SystemDriveFreeGB is double freeGb ? $"{freeGb:0.#} GB livres" : "Espaço indisponível", $"{snap.Disks.Count} unidades detectadas"));
        var liveCard = CreateMetricCard("USO EM TEMPO REAL", "Aguardando leitura…", "CPU global e memória física · atualização aproximada a cada segundo.");
        if (liveCard.Child is StackPanel liveStack && liveStack.Children.Count >= 3)
        {
            _liveMetricsValueText = liveStack.Children[1] as TextBlock;
            _liveMetricsDetailText = liveStack.Children[2] as TextBlock;
            UpdateLiveMetricsCard(_latestLiveMetrics ?? _latestTrayMetrics);
        }
        metrics.Children.Add(liveCard);
        WorkspacePanel.Children.Add(metrics);
        UpdateLiveCpuClockCard(CpuClockTelemetry.SelectFreshCurrent(
            _latestHardwareSensors?.Readings ?? Array.Empty<HardwareSensorReading>(), _latestCpuClockReading,
            DateTimeOffset.UtcNow, TimeSpan.FromSeconds(2)));

        string l2CacheText = snap.Cpu.L2CacheKB is int l2Cache && l2Cache > 0 ? $"{l2Cache:N0} KB" : "Indisponível";
        string l3CacheText = snap.Cpu.L3CacheKB > 0 ? $"{snap.Cpu.L3CacheKB:N0} KB" : "Indisponível";
        string currentClockText = snap.Cpu.CurrentClockMHz is int currentClock && currentClock > 0 ? $"{currentClock:N0} MHz" : "Indisponível";
        string maxClockText = snap.Cpu.MaxClockMHz > 0 ? $"{snap.Cpu.MaxClockMHz:N0} MHz" : "Indisponível";
        AddExpandableSection("Detalhes do processador",
            $"{snap.Cpu.Cores} núcleos · {snap.Cpu.Threads} threads · cache L2 {l2CacheText} · L3 {l3CacheText}",
            $"Arquitetura: {snap.Cpu.Arch} · microarquitetura: {snap.Cpu.MicroArch}\n" +
            $"Cache L2 informado pelo WMI: {l2CacheText}\nCache L3 informado pelo WMI: {l3CacheText}\n" +
            $"Clock atual informado pelo WMI no inventário: {currentClockText}\nClock máximo informado: {maxClockText}\n\n" +
            "O cartão do processador mostra a frequência atual dos sensores e se atualiza enquanto esta tela está aberta. O valor WMI acima é apenas do inventário; sensor, firmware ou permissão podem limitar a leitura ao vivo.");

        AddHeader("Acesso rápido", "Escolha uma área para começar. Alterações reais continuam protegidas e exigem sua autorização.");
        var quick = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        quick.Children.Add(CreateQuickCard("01", "Otimização", "Ajustes compatíveis com este PC", () => { _activeSection = "optimization"; _optSubTab = "wizard"; RenderActiveSection(); }));
        quick.Children.Add(CreateQuickCard("02", "Limpeza", "Revisar arquivos e quarentena", () => { _activeSection = "cleanup"; RenderActiveSection(); }));
        quick.Children.Add(CreateQuickCard("03", "Diagnóstico e Segurança", "Integridade, Defender e recuperação", () => { _activeSection = "diagnostics"; RenderActiveSection(); }));
        quick.Children.Add(CreateQuickCard("04", "Laboratório", "PresentMon e comparação A/B", () => { _activeSection = "perflab"; RenderActiveSection(); }));
        WorkspacePanel.Children.Add(quick);

        var opportunityText = evals.Count == 0
            ? "Nenhuma oportunidade compatível pendente foi identificada pelo catálogo atual."
            : string.Join("\n", evals.Take(3).Select(e => $"• {e.Item.Name} — {e.CurrentStateText} · risco {e.Item.Risk}"));
        AddSectionCard($"Oportunidades compatíveis · {Math.Min(evals.Count, 3)} de {evals.Count}", opportunityText + (evals.Count > 3 ? $"\nE mais {evals.Count - 3}; veja Otimização para revisar o catálogo completo." : ""));

        AddSectionCard("Configuração detectada",
            $"Placa-mãe: {snap.Motherboard} · BIOS: {snap.BiosVersion}\n" +
            $"Armazenamento: {string.Join(", ", snap.Disks.Take(3).Select(d => $"{d.Model} [{d.BusType}/{d.MediaType}]"))}\n" +
            $"Rede: {snap.NetworkAdapters.FirstOrDefault()?.AdapterName ?? "Sem adaptador ativo"} · verificação: {(_lastPreflight is null ? "pendente" : PreflightSeverityLabel(_lastPreflight.Severity))}");

        AddActionButton("Iniciar assistente de otimização", () =>
        {
            _activeSection = "optimization";
            _optSubTab = "wizard";
            ShowIntegrityGateModal();
        });

        var insights = IntelligenceEngine.AnalyzeArchitecture(snap);
        AddExpandableSection("Análise técnica do hardware",
            "Orientações adicionais sobre CPU, GPU, memória, tela e rede.",
            string.Join("\n\n", insights.Take(5).Select(i =>
                $"{i.Subsystem} — {i.Classification}\n{i.BottleneckAnalysis}\nSugestão: {i.Recommendation}\nLimite: {i.Restriction}")));

    }

    private async Task RefreshLivePerformanceMetricsAsync()
    {
        if (_windowClosing) return;

        LiveSystemMetrics? captureMetrics = null;
        if ((_activeSection == "dashboard" || _presentMonResourceSampling) && !_liveMetricsBusy)
        {
            _liveMetricsBusy = true;
            try
            {
                _latestLiveMetrics = await Task.Run(_liveMetricsCollector.Read);
                if (_presentMonResourceSampling) captureMetrics = _latestLiveMetrics;
                UpdateLiveMetricsCard();
                UpdateTrayUsageFromLiveData(_latestLiveMetrics, _latestHardwareSensors);
            }
            catch
            {
                _latestLiveMetrics = null;
                if (_liveMetricsValueText is { IsLoaded: true })
                    _liveMetricsValueText.Text = "CPU indisponível · RAM indisponível";
                if (_liveMetricsDetailText is { IsLoaded: true })
                    _liveMetricsDetailText.Text = "O Windows não forneceu uma leitura nesta amostra.";
            }
            finally
            {
                _liveMetricsBusy = false;
            }
        }

        bool showDashboard = _activeSection == "dashboard";
        bool showSensorView = _activeSection == "perflab" && _labSubTab == "sensors";
        bool showStorageView = _activeSection == "storage";
        HardwareSensorSnapshot? captureSensors = null;
        if ((showDashboard || showSensorView || showStorageView || _presentMonResourceSampling) && !_hardwareSensorsBusy)
        {
            _hardwareSensorsBusy = true;
            try
            {
                _latestHardwareSensors = await Task.Run(() => ReadHardwareSensors());
                if (_presentMonResourceSampling) captureSensors = _latestHardwareSensors;
                if (showSensorView)
                {
                    RecordSensorHistory(_latestHardwareSensors);
                    UpdateHardwareSensorView();
                }
                UpdateTrayUsageFromLiveData(_latestLiveMetrics, _latestHardwareSensors);
                if (showStorageView)
                {
                    UpdateStorageSensorReadings(_latestHardwareSensors);
                    await RefreshLiveStorageTemperaturesAsync(force: false);
                }
            }
            catch (Exception ex)
            {
                _latestHardwareSensors = new HardwareSensorSnapshot(DateTimeOffset.UtcNow, false,
                    $"A leitura de sensores falhou ({ex.GetType().Name}). Nenhum valor foi estimado.", Array.Empty<HardwareSensorReading>());
                if (_presentMonResourceSampling) captureSensors = _latestHardwareSensors;
                if (showSensorView) UpdateHardwareSensorView();
                if (showStorageView) UpdateStorageSensorReadings(_latestHardwareSensors);
            }
            finally
            {
                _hardwareSensorsBusy = false;
            }
        }

        if (_presentMonResourceSampling && captureMetrics is not null)
        {
            DxgiVideoMemoryReadResult videoMemory = await Task.Run(() => DxgiLiveVideoMemoryReader.Read());
            _presentMonResourceSamples.Add(ResourceContextTelemetry.FromReadings(
                captureMetrics.CapturedAtUtc,
                captureMetrics.CpuBusyPercent,
                captureMetrics.PhysicalMemoryUsedPercent,
                captureSensors,
                videoMemory.Adapters.Select(adapter => new GpuVideoMemoryReading(
                    adapter.AdapterDescription,
                    adapter.DedicatedVideoMemoryBytes,
                    adapter.LocalBudgetBytes,
                    adapter.LocalUsageBytes,
                    adapter.NonLocalBudgetBytes,
                    adapter.NonLocalUsageBytes,
                    adapter.Status)).ToArray()));
        }
    }

    private void UpdateLiveMetricsCard(LiveSystemMetrics? metrics = null)
    {
        if (_liveMetricsValueText is not { IsLoaded: true } valueText || _liveMetricsDetailText is not { IsLoaded: true } detailText)
            return;
        metrics ??= _latestLiveMetrics ?? _latestTrayMetrics;
        if (metrics is null)
        {
            valueText.Text = "Aguardando leitura…";
            detailText.Text = "CPU global e memória física · atualização aproximada a cada segundo.";
            return;
        }

        LiveUsageCardText presentation = LiveUsagePresentation.Format(metrics.CpuBusyPercent,
            metrics.PhysicalMemoryUsedPercent, metrics.TotalPhysicalBytes, metrics.AvailablePhysicalBytes,
            metrics.CapturedAtUtc);
        valueText.Text = presentation.Value;
        detailText.Text = presentation.Detail;
    }

    private async Task RefreshLiveCpuClockAsync()
    {
        if (_cpuClockBusy || _windowClosing || !_cpuClockTimer.IsEnabled) return;
        _cpuClockBusy = true;
        try
        {
            CpuClockLiveReading? windowsReading = await Task.Run(WindowsCpuClockReader.ReadCurrent);
            CpuClockLiveReading? clock = CpuClockTelemetry.SelectFreshCurrent(
                _latestHardwareSensors?.Readings ?? Array.Empty<HardwareSensorReading>(), windowsReading,
                DateTimeOffset.UtcNow, TimeSpan.FromSeconds(2));
            _latestCpuClockReading = clock;
            if (_activeSection == "dashboard") UpdateLiveCpuClockCard(clock);
        }
        catch
        {
            CpuClockLiveReading? clock = CpuClockTelemetry.SelectFreshCurrent(
                _latestHardwareSensors?.Readings ?? Array.Empty<HardwareSensorReading>(), null,
                DateTimeOffset.UtcNow, TimeSpan.FromSeconds(2));
            _latestCpuClockReading = clock;
            if (_activeSection == "dashboard") UpdateLiveCpuClockCard(clock);
        }
        finally
        {
            _cpuClockBusy = false;
        }
    }

    private void UpdateLiveCpuClockCard(CpuClockLiveReading? clock)
    {
        if (_liveCpuClockDetailText is not TextBlock text) return;
        if (clock is null)
        {
            text.Text = "Clock ao vivo indisponível · aguardando uma leitura atual do sensor ou do Windows";
            const string unavailableDetails = "O sensor e o Windows não forneceram uma frequência atual válida nesta amostra. O último valor não é reapresentado como se fosse atual.";
            text.ToolTip = unavailableDetails;
            System.Windows.Automation.AutomationProperties.SetHelpText(text, unavailableDetails);
            return;
        }

        string frequency = clock.CurrentMHz >= 1000
            ? $"{clock.CurrentMHz / 1000d:0.00} GHz"
            : $"{clock.CurrentMHz:0} MHz";
        string samples = clock.CoreSampleCount > 1 ? $"média atual de {clock.CoreSampleCount} processadores lógicos" : clock.SensorName;
        text.Text = $"Clock ao vivo: {frequency} · atualizado {clock.CapturedAtUtc.ToLocalTime():HH:mm:ss}";
        string details = $"Frequência média atual dos núcleos lógicos · {samples} · fonte: {clock.Source} · amostra de {clock.CapturedAtUtc.ToLocalTime():HH:mm:ss}. Atualização aproximada a cada segundo enquanto a janela estiver visível.";
        text.ToolTip = details;
        System.Windows.Automation.AutomationProperties.SetHelpText(text, details);
    }

    private void RenderStorageArea(SystemSnapshot snap)
    {
        _storageTemperatureLabels.Clear();
        _storageLiveTemperatureDetailLabels.Clear();
        _storageSensorStatusText = null;
        AddHeader("Armazenamento", "Veja o espaço livre e as informações que cada disco disponibiliza.");
        AddSectionCard("Leitura honesta", "A temperatura e a saúde só aparecem quando o disco, o controlador e o driver entregam esses dados. Ausência de leitura não significa que o disco esteja saudável ou com defeito.");
        AddExpandableSection("Detalhes da consulta do Windows", "Fontes consultadas e limitações desta leitura.", snap.StorageReadStatus);
        AddAsyncActionButton(_storageTemperatureProbeRunning ? "Consultando sensores de armazenamento…" : "Atualizar temperatura dos discos",
            RefreshStorageTemperatureSensorsAsync);
        _storageSensorStatusText = new TextBlock
        {
            Text = _storageTemperatureProbeRunning ? "Consultando sensores de armazenamento…" : _storageTemperatureStatus,
            Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap
        };
        WorkspacePanel.Children.Add(new Border
        {
            Background = (Brush)FindResource("BgPanel"), BorderBrush = (Brush)FindResource("BorderSubtle"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 10), Child = _storageSensorStatusText
        });

        var metrics = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        metrics.Children.Add(CreateMetricCard("DISCOS FÍSICOS", snap.Disks.Count.ToString(), "Dispositivos apresentados pelo provedor do Windows"));
        metrics.Children.Add(CreateMetricCard("VOLUMES", snap.Volumes.Count.ToString(), "Unidades lógicas apresentadas nesta leitura"));
        SystemVolumeInfo? systemVolume = snap.Volumes.FirstOrDefault(v => v.IsSystemVolume);
        metrics.Children.Add(CreateMetricCard("UNIDADE DO WINDOWS", systemVolume?.DeviceId ?? "Indisponível",
            systemVolume is null ? "O Windows não identificou o volume do sistema" : $"{StorageMetrics.FormatBytes(systemVolume.FreeBytes)} livres"));
        WorkspacePanel.Children.Add(metrics);

        AddHeader("Discos físicos", "Resumo por disco; dados técnicos ficam recolhidos.");
        if (snap.Disks.Count == 0)
            AddSectionCard("Nenhum disco físico informado", "O provedor de armazenamento não apresentou dispositivos físicos nesta coleta. Isso não significa que o computador não tenha discos.");

        var reliabilityById = snap.StorageReliability.ToDictionary(x => x.DeviceId, StringComparer.OrdinalIgnoreCase);
        foreach (StorageDiskInfo disk in snap.Disks)
        {
            reliabilityById.TryGetValue(disk.Id, out StorageReliabilityInfo? counters);
            NvmeSmartHealthInfo? nvmeHealth = snap.NvmeHealth.FirstOrDefault(x => x.DeviceId.Equals(disk.Id, StringComparison.OrdinalIgnoreCase));
            AtaSmartHealthInfo? ataHealth = snap.AtaSmartHealth.FirstOrDefault(x => x.DeviceId.Equals(disk.Id, StringComparison.OrdinalIgnoreCase));
            _storageSensorTemperatures.TryGetValue(disk.Id, out HardwareSensorReading? storageSensorTemperature);
            var panel = new StackPanel();
            var detailsPanel = new StackPanel();
            string systemLabel = disk.IsSystemDisk ? " · contém a partição de sistema" : string.Empty;
            panel.Children.Add(new TextBlock
            {
                Text = $"{disk.Model}{systemLabel}", FontSize = 14, FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("AccentPrimary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5)
            });
            panel.Children.Add(new TextBlock
            {
                Text = $"{disk.MediaType} · {disk.BusType} · {(disk.SizeAvailable ? $"{disk.SizeGB:0.#} GB" : "Capacidade indisponível")} · Firmware {disk.Firmware}",
                FontSize = 12, Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5)
            });
            panel.Children.Add(new TextBlock
            {
                Text = $"Saúde: {TranslateStorageHealth(disk.HealthStatus)}",
                FontSize = 12, Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5)
            });
            var temperatureLabel = new TextBlock
            {
                Text = $"Temperatura atual: {GetStorageTemperatureText(disk, nvmeHealth, counters, storageSensorTemperature)}",
                FontSize = 12, Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 5)
            };
            panel.Children.Add(temperatureLabel);
            _storageTemperatureLabels[disk.Id] = temperatureLabel;
            bool hasLiveTemperature = _liveStorageTemperatures.TryGetValue(disk.Id, out LiveStorageTemperature? liveTemperature) &&
                                      liveTemperature.TemperatureC is not null;
            if (!hasLiveTemperature && nvmeHealth?.TemperatureC is null && disk.TemperatureC is null && storageSensorTemperature?.Value is null &&
                !string.IsNullOrWhiteSpace(disk.TemperatureReadStatus))
            {
                detailsPanel.Children.Add(new TextBlock
                {
                    Text = $"Leitura do Windows Storage IOCTL no inventário {snap.CapturedAtUtc.ToLocalTime():HH:mm:ss}: {disk.TemperatureReadStatus}",
                    FontSize = 11.5, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 5)
                });
            }
            StorageTemperatureSample? currentLiveSample = _liveStorageTemperatures.TryGetValue(disk.Id, out LiveStorageTemperature? liveDetail)
                ? new StorageTemperatureSample(disk.Id, liveDetail.TemperatureC, liveDetail.Source, liveDetail.Status, liveDetail.CapturedAtUtc)
                : null;
            var liveTemperatureDetailLabel = new TextBlock
            {
                Text = StorageTemperaturePresentation.FormatLiveDetail(currentLiveSample),
                FontSize = 11.5, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 5)
            };
            detailsPanel.Children.Add(liveTemperatureDetailLabel);
            _storageLiveTemperatureDetailLabels[disk.Id] = liveTemperatureDetailLabel;

            if (disk.WindowsFailurePredicted is bool failurePredicted)
            {
                detailsPanel.Children.Add(new TextBlock
                {
                    Text = failurePredicted
                        ? "Previsão do Windows: o disco sinalizou possível falha. Faça backup dos arquivos importantes."
                        : "Previsão do Windows: nenhuma falha sinalizada nesta leitura; isso não confirma saúde completa.",
                    FontSize = 11.5,
                    Foreground = (Brush)FindResource(failurePredicted ? "DangerBrush" : "TextMuted"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 5)
                });
            }

            if (counters is not null)
            {
                detailsPanel.Children.Add(new TextBlock
                {
                    Text = $"Ligado: {(counters.PowerOnHours is ulong hours ? $"{hours:N0} h" : "Indisponível")} · Desgaste informado: {(counters.WearPercent is int wear ? $"{wear}%" : "Indisponível")} · Limite térmico informado pelo dispositivo: {(counters.TemperatureMaxC is int maxTemp ? $"{maxTemp} °C" : "Indisponível")}",
                    FontSize = 12, Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5)
                });
                detailsPanel.Children.Add(new TextBlock
                {
                    Text = $"Ciclos ligar/desligar: {FormatCycleCounter(counters.StartStopCycleCount, counters.StartStopCycleCountMax)} · ciclos carga/descarga: {FormatCycleCounter(counters.LoadUnloadCycleCount, counters.LoadUnloadCycleCountMax)} · Fabricação: {counters.ManufactureDate ?? "Indisponível"}",
                    FontSize = 11.5, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5)
                });
                detailsPanel.Children.Add(new TextBlock
                {
                    Text = $"Erros de leitura total/corrigidos/não corrigidos: {FormatCounter(counters.ReadErrorsTotal)}/{FormatCounter(counters.ReadErrorsCorrected)}/{FormatCounter(counters.ReadErrorsUncorrected)} · gravação: {FormatCounter(counters.WriteErrorsTotal)}/{FormatCounter(counters.WriteErrorsCorrected)}/{FormatCounter(counters.WriteErrorsUncorrected)}",
                    FontSize = 11.5, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5)
                });
            }

            if (disk.BusType.Equals("NVMe", StringComparison.OrdinalIgnoreCase))
            {
                string nvmeHealthStatus = nvmeHealth is null
                    ? "Indisponível"
                    : nvmeHealth.CriticalWarningBits == NvmeCriticalWarningBits.None
                        ? "sem alertas críticos reportados"
                        : nvmeHealth.CriticalWarningBits.HasFlag(NvmeCriticalWarningBits.ReliabilityDegraded) ||
                          nvmeHealth.CriticalWarningBits.HasFlag(NvmeCriticalWarningBits.ReadOnlyMedia) ||
                          nvmeHealth.CriticalWarningBits.HasFlag(NvmeCriticalWarningBits.VolatileMemoryBackupFailed)
                            ? "crítico"
                            : "aviso";
                string nvmeReadAt = nvmeHealth is null ? "Indisponível" : nvmeHealth.CapturedAtUtc.ToLocalTime().ToString("HH:mm:ss");
                string nvmeWear = nvmeHealth?.PercentageUsed is byte used ? used == byte.MaxValue ? ">254%" : $"{used}%" : "Indisponível";
                detailsPanel.Children.Add(new TextBlock
                {
                    Text = $"Saúde SMART/Health NVMe: {nvmeHealthStatus} · leitura: {nvmeReadAt} · Reserva: {(nvmeHealth?.AvailableSparePercent is byte spare ? $"{spare}%" : "Indisponível")} (limite {(nvmeHealth?.AvailableSpareThresholdPercent is byte threshold ? $"{threshold}%" : "Indisponível")}) · Vida estimada usada: {nvmeWear}",
                    FontSize = 11.5, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5)
                });
                detailsPanel.Children.Add(new TextBlock
                {
                    Text = $"Horas ligado (NVMe): {FormatBigCounter(nvmeHealth?.PowerOnHours)} · Erros de mídia: {FormatBigCounter(nvmeHealth?.MediaErrors)} · Entradas no log de erros: {FormatBigCounter(nvmeHealth?.ErrorInfoLogEntryCount)}",
                    FontSize = 11.5, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5)
                });
            }

            if (disk.BusType.Equals("ATA", StringComparison.OrdinalIgnoreCase) || disk.BusType.Equals("SATA", StringComparison.OrdinalIgnoreCase))
            {
                string status = ataHealth?.ThresholdExceeded switch
                {
                    true => "limite informado pelo disco excedido",
                    false => "nenhum limite informado foi atingido nesta leitura",
                    _ when ataHealth is not null => "dados disponíveis; tabela de limites indisponível",
                    _ => "Indisponível"
                };
                string timestamp = ataHealth is null ? "Indisponível" : ataHealth.CapturedAtUtc.ToLocalTime().ToString("HH:mm:ss");
                string attributes = ataHealth is null
                    ? "Indisponível"
                    : string.Join(" · ", ataHealth.Attributes
                        .Where(attribute => attribute.Id is 5 or 9 or 194 or 197 or 198 or 199)
                        .Select(attribute => $"ID {attribute.Id:D3}: atual {attribute.CurrentValue}, pior {attribute.WorstValue}, bruto 0x{attribute.RawValue:X12}, limite {attribute.Threshold?.ToString() ?? "Indisponível"}"));
                if (string.IsNullOrEmpty(attributes) && ataHealth is not null)
                    attributes = $"{ataHealth.Attributes.Count} atributo(s) disponíveis; nenhum dos IDs mais comuns foi reportado.";

                detailsPanel.Children.Add(new TextBlock
                {
                    Text = $"SMART ATA: {status} · leitura {timestamp} · {ataHealth?.Attributes.Count ?? 0} atributo(s)",
                    FontSize = 11.5, Foreground = (Brush)FindResource(ataHealth?.ThresholdExceeded == true ? "DangerBrush" : "TextMuted"),
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4)
                });
                detailsPanel.Children.Add(new TextBlock
                {
                    Text = $"IDs comuns (interpretação depende do fabricante): {attributes}",
                    FontSize = 11, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 5)
                });
            }

            foreach (StorageHealthAlert alert in StorageMetrics.Assess(disk, counters, nvmeHealth, ataHealth))
            {
                string brushKey = alert.Severity switch
                {
                    StorageAlertSeverity.Critical => "DangerBrush",
                    StorageAlertSeverity.Warning => "WarningBrush",
                    _ => "TextMuted"
                };
                detailsPanel.Children.Add(new TextBlock
                {
                    Text = $"{alert.Title}: {alert.Detail}", FontSize = 11.5,
                    Foreground = (Brush)FindResource(brushKey), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2)
                });
            }

            if (storageSensorTemperature is not null)
                detailsPanel.Children.Add(new TextBlock
                {
                    Text = $"Sensor adicional: {storageSensorTemperature.Source} · leitura {storageSensorTemperature.CapturedAtUtc.ToLocalTime():HH:mm:ss}. O vínculo foi feito pelo nome único do modelo.",
                    FontSize = 11.5, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 4)
                });
            if (detailsPanel.Children.Count > 0)
            {
                panel.Children.Add(new Expander
                {
                    Header = "Dados técnicos e alertas",
                    IsExpanded = false,
                    Foreground = (Brush)FindResource("TextMuted"),
                    Content = new Border
                    {
                        Background = (Brush)FindResource("BgDeep"),
                        BorderBrush = (Brush)FindResource("BorderSubtle"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(10),
                        Margin = new Thickness(0, 5, 0, 0),
                        Child = detailsPanel
                    }
                });
            }

            AddStorageCard(panel);
        }

        string[] unmatchedStorageSensors = _storageSensorReadings
            .Where(reading => !_storageSensorTemperatures.Values.Any(matched => matched.Id.Equals(reading.Id, StringComparison.OrdinalIgnoreCase)))
            .Select(reading => $"{reading.HardwareName} · {reading.SensorName}: {reading.Value:0.#} {reading.Unit} · {reading.CapturedAtUtc.ToLocalTime():HH:mm:ss}")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (unmatchedStorageSensors.Length > 0)
            AddExpandableSection("Sensores sem vínculo confirmado",
                $"{unmatchedStorageSensors.Length} leitura(s) não puderam ser associadas a um disco com segurança.",
                string.Join(Environment.NewLine, unmatchedStorageSensors));

        if (snap.Disks.Count > 0 && snap.Disks.All(d => !d.IsSystemDisk))
            AddSectionCard("Disco físico do Windows não associado", "O Windows não forneceu uma associação inequívoca entre o identificador do volume do sistema e um disco físico. O My Tali não assume que o Disco 0 seja o disco do Windows.");

        AddHeader("Volumes e unidades", "O anel mostra o espaço ocupado calculado a partir da capacidade e do espaço livre informados.");
        if (snap.Volumes.Count == 0)
            AddSectionCard("Nenhum volume informado", "O Windows não apresentou unidades lógicas com estes dados. Verifique a disponibilidade do provedor e atualize o inventário.");

        var diskNames = snap.Disks.ToDictionary(d => d.Id, d => d.Model, StringComparer.OrdinalIgnoreCase);
        foreach (SystemVolumeInfo volume in snap.Volumes)
        {
            ulong? usedBytes = volume.TotalBytes is ulong total && volume.FreeBytes is ulong free
                ? total - Math.Min(total, free)
                : null;
            double? usedPercent = StorageMetrics.UsedPercent(volume.TotalBytes, volume.FreeBytes);
            string volumeTitle = string.IsNullOrWhiteSpace(volume.Label) ? volume.DeviceId : $"{volume.DeviceId} · {volume.Label}";
            string physicalDiskDescription = volume.PhysicalDiskIds.Count == 0
                ? "Associação com disco físico: Indisponível"
                : $"Disco(s) físico(s): {string.Join(", ", volume.PhysicalDiskIds.Select(id => diskNames.TryGetValue(id, out string? name) ? name : $"ID {id}"))}";
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = volumeTitle, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("AccentPrimary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) });
            panel.Children.Add(new TextBlock
            {
                Text = $"{volume.Kind}{(volume.IsSystemVolume ? " · unidade do Windows" : string.Empty)} · Sistema de arquivos: {volume.FileSystem}",
                FontSize = 12, Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5)
            });
            panel.Children.Add(new TextBlock
            {
                Text = $"Capacidade: {StorageMetrics.FormatBytes(volume.TotalBytes)} · Usado: {StorageMetrics.FormatBytes(usedBytes)} · Livre: {StorageMetrics.FormatBytes(volume.FreeBytes)} · Ocupação: {(usedPercent is double pct ? $"{pct:0.0}%" : "Indisponível")}",
                FontSize = 12, Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap
            });
            var progress = new ProgressBar
            {
                Minimum = 0, Maximum = 100, Height = 8, Margin = new Thickness(0, 8, 0, 7),
                IsIndeterminate = usedPercent is null, Value = usedPercent ?? 0,
                Foreground = (Brush)FindResource("AccentPrimary"), Background = (Brush)FindResource("BgElevated")
            };
            panel.Children.Add(progress);
            panel.Children.Add(new TextBlock { Text = physicalDiskDescription, FontSize = 11.5, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap });
            if (volume.Kind == "Rede" && !string.IsNullOrWhiteSpace(volume.ProviderName))
                panel.Children.Add(new TextBlock { Text = $"Local de rede: {volume.ProviderName}", FontSize = 11, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            AddStorageCard(panel);
        }

        AddSectionCard("Leitura coletada", $"Inventário atualizado em {snap.CapturedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm:ss}. Valores refletem o Windows e o driver nesta captura; unidades sem suporte ficam como indisponíveis.");

    }

    private async Task RefreshStorageTemperatureSensorsAsync()
    {
        if (_storageTemperatureProbeRunning || _windowClosing || _hardwareSensorsBusy)
            return;

        _storageTemperatureProbeRunning = true;
        if (_storageSensorStatusText is not null)
            _storageSensorStatusText.Text = "Atualizando a leitura compartilhada de sensores e a consulta de armazenamento…";

        try
        {
            _hardwareSensorsBusy = true;
            _latestHardwareSensors = await Task.Run(() => ReadHardwareSensors(retry: true));
            UpdateStorageSensorReadings(_latestHardwareSensors);
            await RefreshLiveStorageTemperaturesAsync(force: true);
            AppendLog($"[Armazenamento] Leitura ao vivo concluída: {_liveStorageTemperatures.Count(x => x.Value.TemperatureC is not null)} temperatura(s) atual(is), amostra {DateTimeOffset.UtcNow.ToLocalTime():HH:mm:ss}.");
        }
        catch (Exception ex)
        {
            _storageTemperatureStatus = $"A atualização ao vivo falhou ({ex.GetType().Name}). O valor permanece indisponível; tente novamente.";
            UpdateStorageTemperatureUi();
            AppendLog($"[Armazenamento] A atualização ao vivo falhou ({ex.GetType().Name}).");
        }
        finally
        {
            _hardwareSensorsBusy = false;
            _storageTemperatureProbeRunning = false;
            UpdateStorageTemperatureUi();
        }
    }

    private void UpdateStorageSensorReadings(HardwareSensorSnapshot sensorSnapshot)
    {
        HardwareSensorReading[] candidates = sensorSnapshot.Readings
            .Where(reading => reading.HardwareType.Equals("Storage", StringComparison.OrdinalIgnoreCase) &&
                              reading.SensorType.Equals("Temperature", StringComparison.OrdinalIgnoreCase) &&
                              reading.Value is double value && double.IsFinite(value) && value is >= -40 and <= 150)
            .ToArray();
        _storageSensorReadings = candidates.Where(StorageTemperatureMatcher.IsCurrentTemperatureReading).ToArray();
        HardwareSensorReading[] thresholds = candidates.Where(StorageTemperatureMatcher.IsTemperatureThresholdReading).ToArray();
        _storageSensorTemperatures = StorageTemperatureMatcher.Match(
            _snapshot?.Disks ?? Array.Empty<StorageDiskInfo>(), _storageSensorReadings);

        _storageTemperatureStatus = _storageSensorTemperatures.Count > 0
            ? $"Sensores compartilhados: {_storageSensorTemperatures.Count} disco(s) associado(s) · amostra {sensorSnapshot.CapturedAtUtc.ToLocalTime():HH:mm:ss}."
            : _storageSensorReadings.Count > 0
                ? $"A biblioteca encontrou {_storageSensorReadings.Count} temperatura(s), mas sem associação inequívoca a um disco."
                : thresholds.Length > 0
                    ? $"A biblioteca informou limites, não temperaturas atuais: {DescribeStorageTemperatureThresholds(thresholds)}"
                    : "Consultando Windows Storage e SMART ATA; sem temperatura confirmada, o campo fica indisponível.";

        UpdateStorageTemperatureUi();
    }

    private async Task RefreshLiveStorageTemperaturesAsync(bool force)
    {
        if (_snapshot is null) return;
        if (!force && DateTimeOffset.UtcNow < _nextStorageTemperatureSampleUtc) return;

        _nextStorageTemperatureSampleUtc = DateTimeOffset.UtcNow.Add(StorageTemperaturePollInterval);

        // An already-authorized Broker can read hardware that Windows hides from the
        // asInvoker UI. Never launch UAC from a background sensor refresh.
        if (_broker.ElevatedSessionActive)
        {
            try
            {
                BrokerResponse response = await _broker.SendAsync(
                    new BrokerRequest(BrokerCommandType.ReadStorageTelemetry, null, null, SimulationOnly: false),
                    allowLaunchUac: false);
                if (response.Success && response.StorageInventory is { Disks.Count: > 0 } privilegedStorage)
                {
                    ApplyBrokerStorageInventory(privilegedStorage);
                    int availableFromBroker = privilegedStorage.CurrentTemperatures.Count(sample => sample.TemperatureC is not null);
                    _storageTemperatureStatus =
                        $"Leitura somente leitura pelo Broker: {availableFromBroker}/{privilegedStorage.Disks.Count} temperatura(s) atual(is) · atualização a cada 2 segundos · {DateTimeOffset.UtcNow.ToLocalTime():HH:mm:ss}.";
                    UpdateStorageTemperatureUi();
                    return;
                }
            }
            catch
            {
                // Keep the unprivileged sources available if the optional Broker read fails.
            }
        }

        StorageDiskInfo[] disks = _snapshot.Disks.Where(disk => disk.PhysicalDriveNumber is >= 0).ToArray();
        if (disks.Length == 0)
        {
            _liveStorageTemperatures = new Dictionary<string, LiveStorageTemperature>(StringComparer.OrdinalIgnoreCase);
            _storageTemperatureStatus = "O Windows não forneceu associação física inequívoca para atualizar temperaturas ao vivo.";
            UpdateStorageTemperatureUi();
            return;
        }

        _liveStorageTemperatures = await Task.Run(() => CollectLiveStorageTemperatures(disks));
        RecordStorageTemperatureHistory();
        int available = _liveStorageTemperatures.Count(pair => pair.Value.TemperatureC is not null);
        DateTimeOffset sampledAt = _liveStorageTemperatures.Count > 0
            ? _liveStorageTemperatures.Values.Max(x => x.CapturedAtUtc)
            : DateTimeOffset.UtcNow;
        string status = available > 0
            ? $"Leitura ao vivo de {available}/{disks.Length} disco(s) · atualização a cada 2 segundos enquanto esta tela está aberta · {sampledAt.ToLocalTime():HH:mm:ss}."
            : $"Sem temperatura atual confirmada · última tentativa {sampledAt.ToLocalTime():HH:mm:ss}. " +
              (_liveStorageTemperatures.Values.Select(sample => sample.Status).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
               ?? "Nenhuma interface de armazenamento forneceu uma temperatura nesta amostra.");
        _storageTemperatureStatus = status;
        UpdateStorageTemperatureUi();
    }

    private void ApplyBrokerStorageInventory(WindowsStorageInventory inventory)
    {
        if (_snapshot is not SystemSnapshot snapshot) return;
        string[] previousDiskIds = snapshot.Disks.Select(disk => disk.Id).ToArray();
        IReadOnlyList<StorageDiskInfo> disks = inventory.Disks.Count > 0 ? inventory.Disks : snapshot.Disks;
        IReadOnlyList<SystemVolumeInfo> volumes = inventory.Volumes.Count > 0 ? inventory.Volumes : snapshot.Volumes;
        _snapshot = snapshot with
        {
            Disks = disks,
            SystemDriveFreeGB = inventory.SystemDriveFreeGb ?? snapshot.SystemDriveFreeGB,
            StorageReliability = inventory.Reliability.Count > 0 ? inventory.Reliability : snapshot.StorageReliability,
            NvmeHealth = inventory.NvmeHealth.Count > 0 ? inventory.NvmeHealth : snapshot.NvmeHealth,
            AtaSmartHealth = inventory.AtaSmartHealth.Count > 0 ? inventory.AtaSmartHealth : snapshot.AtaSmartHealth,
            Volumes = volumes,
            StorageReadStatus = string.IsNullOrWhiteSpace(inventory.ReadStatus) ? snapshot.StorageReadStatus : inventory.ReadStatus
        };

        var currentById = inventory.CurrentTemperatures.ToDictionary(sample => sample.DeviceId, StringComparer.OrdinalIgnoreCase);
        _liveStorageTemperatures = disks.ToDictionary(
            disk => disk.Id,
            disk => currentById.TryGetValue(disk.Id, out StorageTemperatureSample? sample)
                ? new LiveStorageTemperature(sample.TemperatureC, sample.Source, sample.Status, sample.CapturedAtUtc)
                : new LiveStorageTemperature(null, string.Empty, "O Broker não retornou uma amostra para este disco.", DateTimeOffset.UtcNow),
            StringComparer.OrdinalIgnoreCase);
        RecordStorageTemperatureHistory();

        bool diskInventoryChanged = !previousDiskIds.SequenceEqual(disks.Select(disk => disk.Id), StringComparer.OrdinalIgnoreCase);
        if (diskInventoryChanged && _activeSection == "storage")
            RenderStorageArea(_snapshot);
        else
            UpdateStorageTemperatureUi();
    }

    private static IReadOnlyDictionary<string, LiveStorageTemperature> CollectLiveStorageTemperatures(
        IReadOnlyList<StorageDiskInfo> disks)
    {
        var readings = new Dictionary<string, LiveStorageTemperature>(StringComparer.OrdinalIgnoreCase);
        WindowsStorageReliabilityReadResult reliability = WindowsCollectors.ReadCurrentStorageReliabilityCounters();
        foreach (StorageDiskInfo disk in disks)
        {
            if (disk.PhysicalDriveNumber is not int physicalDriveNumber) continue;
            WindowsStorageDeviceTelemetry windows = WindowsStorageDeviceTelemetryReader.Read(physicalDriveNumber);
            double? reliabilityTemperature = reliability.Counters.TryGetValue(disk.Id, out StorageReliabilityInfo? counters)
                ? counters.TemperatureC
                : null;
            double? ataTemperature = null;
            double? nvmeTemperature = null;
            var failures = new List<string> { windows.TemperatureReadStatus, reliability.Status };

            if (disk.BusType.Equals("SATA", StringComparison.OrdinalIgnoreCase) ||
                disk.BusType.Equals("ATA", StringComparison.OrdinalIgnoreCase))
            {
                if (windows.TemperatureC is null && reliabilityTemperature is null)
                {
                    AtaSmartTemperatureReadResult ata = AtaSmartDataReader.ReadTemperature(physicalDriveNumber, disk.Model);
                    ataTemperature = ata.TemperatureC;
                    if (ata.TemperatureC is null) failures.Add(ata.Status);
                }
            }
            else if (disk.BusType.Equals("NVMe", StringComparison.OrdinalIgnoreCase) &&
                     windows.TemperatureC is null && reliabilityTemperature is null)
            {
                NvmeSmartHealthInfo? nvme = NvmeHealthLogReader.Read(physicalDriveNumber, disk.Id);
                nvmeTemperature = nvme?.TemperatureC;
                if (nvmeTemperature is null) failures.Add("O controlador não informou temperatura atual pelo log SMART/Health NVMe.");
            }

            StorageTemperatureReading selected = StorageTemperaturePolicy.SelectCurrent(
                ("Windows Storage IOCTL", windows.TemperatureC),
                ("MSFT_StorageReliabilityCounter", reliabilityTemperature),
                ("SMART/Health NVMe atual", nvmeTemperature),
                ("SMART ATA atual", ataTemperature));
            string status = selected.TemperatureC is not null
                ? $"Temperatura atual lida por {selected.Source}."
                : string.Join(" ", failures.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal));
            readings[disk.Id] = new LiveStorageTemperature(selected.TemperatureC, selected.Source, status, DateTimeOffset.UtcNow);
        }
        return readings;
    }

    private string GetStorageTemperatureText(StorageDiskInfo disk, NvmeSmartHealthInfo? nvme,
        StorageReliabilityInfo? counters, HardwareSensorReading? sensor)
    {
        if (_liveStorageTemperatures.TryGetValue(disk.Id, out LiveStorageTemperature? live) &&
            live.TemperatureC is double liveTemperature)
        {
            TemperatureSampleSummary? summary = GetStorageTemperatureSummary(disk.Id, liveTemperature);
            return StorageTemperaturePresentation.FormatLiveDetail(
                new StorageTemperatureSample(disk.Id, liveTemperature, live.Source, live.Status, live.CapturedAtUtc), summary);
        }
        if (sensor?.Value is double sensorTemperature)
            return StorageTemperaturePresentation.FormatCurrentTemperature(
                new StorageTemperatureSample(disk.Id, sensorTemperature, "sensor de armazenamento", "", sensor.CapturedAtUtc),
                GetSensorTemperatureSummary(sensor.Id, sensorTemperature));
        if (nvme?.TemperatureC is int nvmeTemperature)
            return StorageTemperaturePresentation.FormatCurrentTemperature(
                new StorageTemperatureSample(disk.Id, nvmeTemperature, "SMART NVMe", "", nvme.CapturedAtUtc),
                GetStorageTemperatureSummary(disk.Id, nvmeTemperature));
        if (disk.TemperatureC is double deviceTemperature)
            return StorageTemperaturePresentation.FormatCurrentTemperature(
                new StorageTemperatureSample(disk.Id, deviceTemperature, "inventário do armazenamento", "", _snapshot?.CapturedAtUtc ?? DateTimeOffset.UtcNow),
                GetStorageTemperatureSummary(disk.Id, deviceTemperature));
        if (counters?.TemperatureC is int providerTemperature)
            return StorageTemperaturePresentation.FormatCurrentTemperature(
                new StorageTemperatureSample(disk.Id, providerTemperature, "inventário do Windows", "", _snapshot?.CapturedAtUtc ?? DateTimeOffset.UtcNow),
                GetStorageTemperatureSummary(disk.Id, providerTemperature));
        if (_liveStorageTemperatures.TryGetValue(disk.Id, out LiveStorageTemperature? unavailable))
            return $"Indisponível · última tentativa {unavailable.CapturedAtUtc.ToLocalTime():HH:mm:ss}";
        return "Indisponível";
    }

    private void UpdateStorageTemperatureUi()
    {
        if (_storageSensorStatusText is { IsLoaded: true })
            _storageSensorStatusText.Text = _storageTemperatureProbeRunning
                ? "Atualizando sensores de armazenamento…"
                : _storageTemperatureStatus;
        if (_snapshot is null) return;
        var reliability = _snapshot.StorageReliability.ToDictionary(x => x.DeviceId, StringComparer.OrdinalIgnoreCase);
        foreach (StorageDiskInfo disk in _snapshot.Disks)
        {
            if (!_storageTemperatureLabels.TryGetValue(disk.Id, out TextBlock? label) || !label.IsLoaded) continue;
            reliability.TryGetValue(disk.Id, out StorageReliabilityInfo? counters);
            NvmeSmartHealthInfo? nvme = _snapshot.NvmeHealth.FirstOrDefault(x => x.DeviceId.Equals(disk.Id, StringComparison.OrdinalIgnoreCase));
            _storageSensorTemperatures.TryGetValue(disk.Id, out HardwareSensorReading? sensor);
            label.Text = $"Temperatura atual: {GetStorageTemperatureText(disk, nvme, counters, sensor)}";
            if (_storageLiveTemperatureDetailLabels.TryGetValue(disk.Id, out TextBlock? detailLabel))
            {
                StorageTemperatureSample? currentLiveSample = _liveStorageTemperatures.TryGetValue(disk.Id, out LiveStorageTemperature? liveDetail)
                    ? new StorageTemperatureSample(disk.Id, liveDetail.TemperatureC, liveDetail.Source, liveDetail.Status, liveDetail.CapturedAtUtc)
                    : null;
                TemperatureSampleSummary? summary = liveDetail?.TemperatureC is double currentTemperature
                    ? GetStorageTemperatureSummary(disk.Id, currentTemperature)
                    : null;
                detailLabel.Text = StorageTemperaturePresentation.FormatLiveDetail(currentLiveSample, summary);
            }
        }
    }

    private void RecordStorageTemperatureHistory()
    {
        foreach ((string diskId, LiveStorageTemperature reading) in _liveStorageTemperatures)
        {
            if (reading.TemperatureC is not double temperature || !TemperatureSampleSummaryPolicy.IsValid(temperature))
                continue;
            if (!_storageTemperatureHistory.TryGetValue(diskId, out TemperatureSampleAccumulator? samples))
                _storageTemperatureHistory[diskId] = samples = new TemperatureSampleAccumulator(maximumSamples: 60);
            samples.TryAdd(reading.CapturedAtUtc, temperature, reading.Source);
        }
    }

    private TemperatureSampleSummary? GetStorageTemperatureSummary(string diskId, double currentTemperature) =>
        _storageTemperatureHistory.TryGetValue(diskId, out TemperatureSampleAccumulator? samples)
            ? samples.Summarize(currentTemperature)
            : TemperatureSampleSummaryPolicy.Summarize([currentTemperature], currentTemperature);

    private TemperatureSampleSummary? GetSensorTemperatureSummary(string sensorId, double currentTemperature) =>
        _sensorHistory.TryGetValue(sensorId, out Queue<(DateTimeOffset CapturedAtUtc, double Value)>? samples)
            ? TemperatureSampleSummaryPolicy.Summarize(samples.Select(sample => sample.Value), currentTemperature)
            : TemperatureSampleSummaryPolicy.Summarize([currentTemperature], currentTemperature);

    private static string DescribeStorageTemperatureThresholds(IEnumerable<HardwareSensorReading> thresholds) =>
        string.Join(" · ", thresholds
            .OrderBy(reading => reading.HardwareName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(reading => reading.SensorName, StringComparer.OrdinalIgnoreCase)
            .Select(reading => $"{reading.HardwareName}: {reading.SensorName} {reading.Value:0.#} °C")) +
        ". Esses valores são limites do dispositivo, não uma medição atual.";

    private void AddStorageCard(StackPanel content)
    {
        var border = new Border
        {
            Background = (Brush)FindResource("BgPanel"), BorderBrush = (Brush)FindResource("BorderSubtle"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 10)
        };
        border.Child = content;
        WorkspacePanel.Children.Add(border);
    }

    private static string TranslateStorageHealth(string value) => value switch
    {
        "Healthy" => "Normal (relato do Windows)",
        "Warning" => "Aviso",
        "Unhealthy" => "Crítico",
        _ => "Indisponível"
    };

    private static string FormatCycleCounter(uint? count, uint? maximum) =>
        count is uint observed
            ? maximum is uint limit && limit > 0 ? $"{observed:N0} / {limit:N0}" : $"{observed:N0} / limite indisponível"
            : "Indisponível";

    private static string FormatCounter(ulong? value) => value is ulong count ? count.ToString("N0") : "Indisponível";

    private static string FormatBigCounter(System.Numerics.BigInteger? value) => value is System.Numerics.BigInteger count
        ? count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)
        : "Indisponível";

    private Border CreateMetricCard(string label, string value, string detail)
    {
        var border = new Border { Width = 254, MinHeight = 108, Background = (Brush)FindResource("BgPanel"), BorderBrush = (Brush)FindResource("BorderSubtle"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18), Padding = new Thickness(16), Margin = new Thickness(0, 0, 10, 10) };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = label, FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("AccentPrimary") });
        stack.Children.Add(new TextBlock { Text = value, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 3), ToolTip = value });
        stack.Children.Add(new TextBlock { Text = detail, FontSize = 10.5, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap, ToolTip = detail });
        border.Child = stack;
        return border;
    }

    private Button CreateQuickCard(string number, string title, string detail, Action action)
    {
        var border = new Border { Width = 254, MinHeight = 126, Background = (Brush)FindResource("BgPanel"), BorderBrush = (Brush)FindResource("BorderSubtle"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18), Padding = new Thickness(16), Margin = new Thickness(0, 0, 10, 10), Cursor = System.Windows.Input.Cursors.Hand };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = number, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("AccentPrimary") });
        stack.Children.Add(new TextBlock { Text = T(title), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("TextPrimary"), Margin = new Thickness(0, 7, 0, 3), TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(new TextBlock { Text = T(detail), FontSize = 10.5, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap });
        border.Child = stack;
        border.MouseEnter += (_, _) => border.BorderBrush = (Brush)FindResource("AccentPrimary");
        border.MouseLeave += (_, _) => border.BorderBrush = (Brush)FindResource("BorderSubtle");
        var button = new Button
        {
            Content = border,
            Style = (Style)FindResource("QuickCardButtonStyle"),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{title}. {detail}");
        button.Click += (_, _) => action();
        return button;
    }

    private void RenderHistoryView()
    {
        AddHeader("Histórico de atividades", "Registros locais e pesquisáveis. O aplicativo não envia esse histórico para a internet.");
        if (_activityHistoryError is not null)
            AddSectionCard("Histórico local indisponível", _activityHistoryError);

        var search = new TextBox
        {
            Text = _historySearchQuery,
            Width = 360,
            MaxWidth = 520,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 8),
            Padding = new Thickness(9),
            Background = (Brush)FindResource("BgDeep"),
            Foreground = (Brush)FindResource("TextPrimary"),
            BorderBrush = (Brush)FindResource("BorderSubtle"),
            ToolTip = "Pesquise por ação, resultado ou categoria"
        };
        WorkspacePanel.Children.Add(search);

        var list = new ListBox
        {
            MaxHeight = 420,
            MinHeight = 90,
            Margin = new Thickness(0, 0, 0, 12),
            Background = (Brush)FindResource("BgPanel"),
            Foreground = (Brush)FindResource("TextPrimary"),
            BorderBrush = (Brush)FindResource("BorderSubtle"),
            Padding = new Thickness(8)
        };
        System.Windows.Automation.AutomationProperties.SetName(list, "Histórico local de atividades");
        WorkspacePanel.Children.Add(list);
        void RefreshHistoryList()
        {
            string query = search.Text.Trim();
            list.Items.Clear();
            var matches = _activityHistory.AsEnumerable().Reverse()
                .Where(entry => query.Length == 0 || entry.Category.Contains(query, StringComparison.OrdinalIgnoreCase) || entry.Message.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Take(200).ToArray();
            foreach (var entry in matches)
            {
                list.Items.Add(new ListBoxItem
                {
                    Content = $"[{entry.TimestampUtc.ToLocalTime():dd/MM/yyyy HH:mm:ss}] [{entry.Category}] {entry.Message}",
                    Padding = new Thickness(4),
                    ToolTip = entry.Message
                });
            }
            if (matches.Length == 0)
                list.Items.Add(new ListBoxItem { Content = query.Length == 0 ? "Ainda não há atividades registradas." : "Nenhuma atividade corresponde à busca." });
        }
        RefreshHistoryList();
        search.TextChanged += (_, _) =>
        {
            _historySearchQuery = search.Text;
            RefreshHistoryList();
        };

        AddActionButton("Criar pacote rápido de suporte", ExportSupportPackage);
        AddActionButton("Exportar relatório do sistema (HTML / JSON)", ExportSystemReport);
        AddActionButton("Exportar histórico local", () =>
        {
            var dlg = new SaveFileDialog { Title = "Exportar histórico My Tali", Filter = "Arquivo de texto (*.txt)|*.txt", FileName = $"MyTali-historico-{DateTime.Now:yyyyMMdd-HHmm}.txt" };
            if (dlg.ShowDialog() != true) return;
            try
            {
                File.WriteAllLines(dlg.FileName, _activityHistory.Select(entry => $"{entry.TimestampUtc:O} [{entry.Category}] {entry.Message}"), Encoding.UTF8);
                AppendLog("[Relatório] Histórico local exportado.");
            }
            catch (Exception ex)
            {
                AppendLog($"[Erro] Não foi possível exportar o histórico. Verifique a pasta escolhida e as permissões. Detalhe: {ex.GetType().Name}");
            }
        });
        AddActionButton("Apagar histórico local", () =>
        {
            var choice = MessageBox.Show(this,
                "Isso apagará o histórico local e a chave de integridade. Essa ação não pode ser desfeita. Deseja continuar?",
                "Apagar histórico local", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (choice != MessageBoxResult.Yes) return;
            try
            {
                LocalActivityHistoryStore.Clear();
                _activityHistory.Clear();
                _activityHistoryError = null;
                _activityHistoryWritesDisabled = false;
                _historyNextWriteRetryUtc = DateTimeOffset.MinValue;
                AppendLog("[Histórico] O histórico local anterior foi apagado.");
                RenderActiveSection();
            }
            catch (Exception ex)
            {
                AppendLog($"[Erro] Não foi possível apagar o histórico local ({ex.GetType().Name}).");
            }
        });
    }

    private void ExportSupportPackage()
    {
        var dlg = new SaveFileDialog
        {
            Title = "Salvar pacote local de suporte",
            Filter = "Pacote ZIP (*.zip)|*.zip",
            FileName = $"MyTali-suporte-{DateTime.Now:yyyyMMdd-HHmm}.zip"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            string healthSummary = _lastHealthCheck is null
                ? "não executada nesta sessão"
                : $"DISM={_lastHealthCheck.DimsStatus}; SFC={_lastHealthCheck.SfcStatus}; reinicialização pendente={_lastHealthCheck.PendingRebootDetected}";
            string quarantineStatus = !_quarantineInventoryChecked
                ? "não consultada nesta sessão"
                : _quarantineError is not null
                    ? "consulta não concluída; nenhum detalhe de arquivo incluído"
                    : $"{_quarantineItems.Count} item(ns); {_quarantineItems.Count(item => item.IntegrityVerified)} com integridade confirmada";
            Version? version = typeof(MainWindow).Assembly.GetName().Version;
            var data = new SupportPackageData(
                DateTimeOffset.UtcNow,
                version?.ToString(3) ?? "indisponível",
                _snapshot?.Windows.Caption ?? "indisponível",
                _snapshot?.Windows.Build ?? 0,
                _snapshot?.Windows.DisplayVersion ?? "indisponível",
                _snapshot?.Windows.OsArch ?? "indisponível",
                _snapshot?.Cpu.Vendor ?? "indisponível",
                _snapshot?.Cpu.Cores ?? 0,
                _snapshot?.Cpu.Threads ?? 0,
                _snapshot?.RamTotalGB ?? 0,
                _snapshot?.Gpus.Count ?? 0,
                _lastPreflight?.Severity.ToString(),
                _lastPreflight?.DefenderActive,
                _lastPreflight?.RealTimeEnabled,
                _lastPreflight?.ActiveThreatsCount,
                _activityHistoryError is null ? "verificado" : "não confirmado",
                _lastJournalVerificationStatus,
                quarantineStatus,
                healthSummary,
                _activityHistory.ToArray());

            string preview = SupportPackageExporter.CreatePreview(data);
            if (preview.Length > 1800) preview = preview[..1800] + "…\n[prévia resumida]";
            MessageBoxResult consent = MessageBox.Show(this,
                "O pacote será salvo somente no local escolhido. Ele não será enviado pela internet.\n\n" +
                "Conteúdo da prévia:\n" + preview +
                "\n\nTambém será incluído um histórico recente sanitizado (até 100 registros). Deseja criar o arquivo?",
                "Confirmar pacote local de suporte",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information,
                MessageBoxResult.No);
            if (consent != MessageBoxResult.Yes) return;

            SupportPackageExporter.Export(dlg.FileName, data);
            AppendLog("[Relatório] Pacote rápido de suporte criado localmente com dados sanitizados.");
            MessageBox.Show(this,
                "O pacote de suporte foi salvo no local escolhido. Ele contém um resumo de hardware, verificações e até 100 atividades sanitizadas. Nenhum dado foi enviado pela internet.",
                "Pacote de suporte criado", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppendLog($"[Erro] Não foi possível criar o pacote de suporte ({ex.GetType().Name}). O arquivo escolhido não foi enviado a nenhum serviço.");
        }
    }

    private void ExportSystemReport()
    {
        if (_snapshot is null)
        {
            AppendLog("[Relatório] Não há inventário confirmado para exportar.");
            return;
        }

        SystemSnapshot snapshot = _snapshot;
        FrameRunStats[] performanceRuns = _unassignedPerformanceRuns.Concat(_baselineRuns).Concat(_candidateRuns)
            .OrderBy(run => run.CapturedAtUtc).TakeLast(100).ToArray();
        int contextualizedCaptures = performanceRuns.Count(run => run.ResourceContext is not null);
        SystemReportSensorSample[] sensorHistory = BuildSensorReportHistory();
        if (!CpuPathTracingHistoryStore.TryLoad(out IReadOnlyList<CpuPathTracingHistoryEntry> cpuBenchmarkHistory,
                out string? cpuBenchmarkHistoryError))
        {
            cpuBenchmarkHistory = Array.Empty<CpuPathTracingHistoryEntry>();
            AppendLog($"[Relatório] Histórico do benchmark CPU indisponível ({cpuBenchmarkHistoryError ?? "erro de leitura"}); relatório seguirá sem esses resultados.");
        }
        SystemReportCpuPathTracingRun[] cpuPathTracingRuns = cpuBenchmarkHistory.TakeLast(100)
            .Select(entry => new SystemReportCpuPathTracingRun(entry.CapturedAtUtc, entry.ProcessorName,
                entry.LogicalProcessors, entry.Mode.ToString(), entry.RunKind.ToString(), entry.Width, entry.Height,
                entry.SamplesPerPixel, entry.ActiveThreads, entry.SamplesProcessed, entry.DurationSeconds,
                entry.SamplesPerSecond, entry.Score, entry.RendererVersion))
            .ToArray();
        var anonymize = new CheckBox
        {
            Content = "Anonimizar séries, IDs de dispositivo/sensor, adaptadores, volumes, processos e nomes de inicialização",
            IsChecked = true,
            IsThreeState = false,
            Margin = new Thickness(0, 10, 0, 10)
        };
        var preview = new TextBlock
        {
            Text = $"Prévia do relatório v6\nWindows {snapshot.Windows.Caption} · build {snapshot.Windows.Build}\n" +
                   $"CPU: {snapshot.Cpu.Name} · GPUs: {snapshot.Gpus.Count} · módulos de RAM: {snapshot.Dimms.Count}\n" +
                   $"Discos: {snapshot.Disks.Count} · volumes: {snapshot.Volumes.Count} · monitores: {snapshot.Monitors.Count}\n" +
                   $"Adaptadores de rede: {snapshot.NetworkAdapters.Count} · itens de inicialização: {snapshot.StartupEntries.Count}\n" +
                   $"Capturas PresentMon salvas: {performanceRuns.Length} ({contextualizedCaptures} com contexto CPU/RAM/GPU) · benchmarks CPU concluídos: {cpuPathTracingRuns.Length} · amostras de sensores e temperatura: {sensorHistory.Length:N0} · o relatório resume temperatura atual, máxima observada e média por sensor quando há amostras válidas · atividades locais recentes: até 100. Captura do inventário: {snapshot.CapturedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm}.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 4)
        };
        var exportDialog = new Window
        {
            Title = "Prévia e privacidade do relatório",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 590,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            Content = null,
            Background = (Brush)FindResource("BgPanel"),
            Foreground = (Brush)FindResource("TextPrimary")
        };
        var dialogContent = new StackPanel { Margin = new Thickness(18) };
        dialogContent.Children.Add(new TextBlock
        {
            Text = "O arquivo será salvo somente na pasta escolhida. O My Tali não envia relatórios pela internet.",
            TextWrapping = TextWrapping.Wrap
        });
        dialogContent.Children.Add(preview);
        dialogContent.Children.Add(new TextBlock
        {
            Text = "O histórico da aba Sensores contém leituras desta sessão. Capturas PresentMon também podem incluir amostras locais aproximadas de CPU/RAM/sensores de GPU, mas esses dados são globais e não atribuídos ao jogo; na anonimização, os nomes das GPUs do contexto viram rótulos genéricos.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("TextMuted"),
            Margin = new Thickness(0, 0, 0, 8)
        });
        dialogContent.Children.Add(anonymize);
        dialogContent.Children.Add(new TextBlock
        {
            Text = "A anonimização mantém os modelos do hardware para que o relatório continue útil. Ela oculta nomes de processos e itens de inicialização e remove identificadores pessoais conhecidos; comandos e caminhos de inicialização nunca são exportados. Confira a prévia antes de compartilhar.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("TextMuted"),
            Margin = new Thickness(0, 0, 0, 12)
        });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var jsonButton = new Button { Content = "Exportar JSON", IsDefault = true, Margin = new Thickness(4), Padding = new Thickness(12, 6, 12, 6) };
        var htmlButton = new Button { Content = "Exportar HTML", Margin = new Thickness(4), Padding = new Thickness(12, 6, 12, 6) };
        var cancelButton = new Button { Content = "Cancelar", IsCancel = true, Margin = new Thickness(4), Padding = new Thickness(12, 6, 12, 6) };
        jsonButton.Click += (_, _) => { exportDialog.Tag = "json"; exportDialog.DialogResult = true; };
        htmlButton.Click += (_, _) => { exportDialog.Tag = "html"; exportDialog.DialogResult = true; };
        actions.Children.Add(jsonButton);
        actions.Children.Add(htmlButton);
        actions.Children.Add(cancelButton);
        dialogContent.Children.Add(actions);
        exportDialog.Content = dialogContent;
        if (exportDialog.ShowDialog() != true || exportDialog.Tag is not string format) return;

        bool redact = anonymize.IsChecked == true;
        string extension = format == "html" ? "html" : "json";
        var saveDialog = new SaveFileDialog
        {
            Title = "Salvar relatório My Tali",
            Filter = format == "html" ? "Relatório HTML offline (*.html)|*.html" : "Relatório JSON (*.json)|*.json",
            FileName = $"MyTali-relatorio-{DateTime.Now:yyyyMMdd-HHmm}.{extension}",
            AddExtension = true,
            DefaultExt = extension
        };
        if (saveDialog.ShowDialog(this) != true) return;

        try
        {
            SystemReportActivity[] activity = _activityHistory.Select(entry =>
                new SystemReportActivity(entry.TimestampUtc, entry.Category, entry.Message)).ToArray();
            SystemReportPerformanceRun[] reportPerformance = performanceRuns.Select(run =>
            {
                BottleneckAssessment assessment = BottleneckAnalyzer.AnalyzePresentMon(run);
                SystemReportResourceContext? reportContext = run.ResourceContext is ResourceContextSummary context
                    ? new SystemReportResourceContext(context.SampleCount, context.CpuSampleCount,
                        context.AverageCpuBusyPercent, context.HighCpuSamplePercent, context.MemorySampleCount,
                        context.AveragePhysicalMemoryUsedPercent, context.HighMemorySamplePercent,
                        context.Gpus.Select((gpu, index) => new SystemReportGpuResourceSummary(
                            redact ? $"GPU {index + 1}" : gpu.DeviceName,
                            gpu.LoadSampleCount, gpu.AverageLoadPercent, gpu.HighLoadSamplePercent,
                            gpu.TemperatureSampleCount, gpu.MaximumTemperatureC,
                            gpu.ClockSampleCount, gpu.AverageClockMHz,
                            gpu.PowerSampleCount, gpu.AveragePowerWatts)
                        {
                            AverageTemperatureC = gpu.AverageTemperatureC,
                            VideoMemorySampleCount = gpu.VideoMemorySampleCount,
                            AverageLocalVideoMemoryBudgetUsePercent = gpu.AverageLocalVideoMemoryBudgetUsePercent,
                            HighLocalVideoMemoryBudgetSamplePercent = gpu.HighLocalVideoMemoryBudgetSamplePercent,
                            DedicatedVideoMemoryBytes = gpu.DedicatedVideoMemoryBytes,
                            LastLocalVideoMemoryBudgetBytes = gpu.LastLocalVideoMemoryBudgetBytes,
                            LastLocalVideoMemoryUsageBytes = gpu.LastLocalVideoMemoryUsageBytes,
                            VideoMemoryStatus = gpu.VideoMemoryStatus
                        }).ToArray(),
                        context.SamplingSource)
                    : null;
                return new SystemReportPerformanceRun(run.CapturedAtUtc, run.FrameCount, run.DurationSec, run.AvgFps,
                    run.MedianFrameMs, run.P95FrameMs, run.P99FrameMs, run.OnePercentLowFps, run.PointOnePercentLowFps,
                    run.StutterPct, run.AvgGpuBusyMs, redact ? null : run.ProcessName, assessment.Classification,
                    assessment.Confidence, assessment.GpuBusyToFrameTimePercent, run.AvgCpuBusyMs, run.AvgCpuWaitMs,
                    assessment.CpuBusyToFrameTimePercent, assessment.CpuWaitToFrameTimePercent,
                    assessment.PotentialFrameRateCapFps, reportContext);
            }).ToArray();
            string content = format == "html"
                ? SystemReportExporter.CreateHtml(snapshot, activity, redact, reportPerformance, sensorHistory, cpuPathTracingRuns)
                : SystemReportExporter.CreateJson(snapshot, activity, redact, reportPerformance, sensorHistory, cpuPathTracingRuns);
            File.WriteAllText(saveDialog.FileName, content, new UTF8Encoding(false));
            AppendLog($"[Relatório] Relatório {format.ToUpperInvariant()} local criado; anonimização={(redact ? "ativada" : "desativada")}, nenhum envio foi feito.");
        }
        catch (Exception ex)
        {
            AppendLog($"[Erro] Não foi possível salvar o relatório ({ex.GetType().Name}). Nenhum dado foi enviado.");
        }
    }

    private void RenderSettingsView()
    {
        AddHeader("Preferências", "Ajuste a experiência sem reiniciar o aplicativo.");
        AddLanguagePicker();
        string themeSummary = string.Format(CultureInfo.CurrentCulture,
            T("Tema atual: {0}. Use o botão de sol ou lua na barra superior para alternar entre claro e escuro."),
            T(GetThemePreferenceLabel()));
        AddSectionCard("Aparência", themeSummary);
        AddSectionCard("Segurança", "O aplicativo sempre abre em Simulação. A autorização real vale somente enquanto esta janela e o Broker autorizado permanecerem ativos; ao abrir de novo, o UAC precisa ser confirmado novamente.");

        // C7: start MyTali with Windows (current user, reversible, no silent elevation).
        string exePath = Environment.ProcessPath ?? System.IO.Path.Combine(AppContext.BaseDirectory, "MyTali.exe");
        AppStartupState startupState = Thalita.WindowsIntegration.AppSelfStartupManager.Read(exePath);
        AddSectionCardWithButton(
            "Iniciar junto do Windows",
            (startupState.Enabled ? "Ativado: " : "Desativado. ") +
            $"Mecanismo: {startupState.Detail}. Usuário atual (HKCU\\Run), sem elevar silenciosamente. Reversível. " +
            "Não afeta outros apps, Defender nem 'Disable driver searching'.",
            startupState.Enabled ? "Desativar inicialização automática" : "Iniciar com o Windows",
            () =>
            {
                var result = Thalita.WindowsIntegration.AppSelfStartupManager.SetEnabled(!startupState.Enabled, exePath);
                AppendLog((result.Success ? "[OK] " : "[RECUSADO] ") + result.Message);
                RenderActiveSection();
                return Task.CompletedTask;
            });

        // C2: in-app uninstall (preserve data by default; explicit remove-data; confirm).
        AddSectionCardWithButton(
            "Desinstalar o My Tali",
            "Abre o desinstalador do instalador. Confirma antes. Por padrão preserva seus dados " +
            "(%LocalAppData%\\ProjectThalita e %ProgramData%\\ProjectThalita); remoção de dados é uma escolha explícita e separada. " +
            "Remove serviço Broker/tarefas/entradas de inicialização quando presentes.",
            "Desinstalar…",
            async () => await ShowUninstallConfirmationAsync());
    }

    // C2: in-app uninstall with explicit confirmation; preserve data by default; explicit remove-data choice.
    private async Task ShowUninstallConfirmationAsync()
    {
        string exePath = Environment.ProcessPath ?? System.IO.Path.Combine(AppContext.BaseDirectory, "MyTali.exe");
        var info = Thalita.WindowsIntegration.AppUninstallService.FindUninstaller(AppContext.BaseDirectory);
        var (userData, machineData) = Thalita.WindowsIntegration.AppUninstallService.DataPaths();

        if (!info.Found)
        {
            AppendLog("[Desinstalar] " + info.Detail);
            System.Windows.MessageBox.Show(info.Detail, "My Tali — Desinstalar",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            await Task.CompletedTask;
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            "Desinstalar o My Tali agora?\n\n" +
            $"Desinstalador: {info.UninstallerPath}\n\n" +
            "Serão removidos os arquivos do app, o serviço Broker (se houver), tarefas e entradas de inicialização do próprio My Tali.\n" +
            $"Seus dados serão PRESERVADOS por padrão:\n  {userData}\n  {machineData}",
            "My Tali — confirmar desinstalação",
            System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning,
            System.Windows.MessageBoxResult.No);

        if (confirm != System.Windows.MessageBoxResult.Yes) { await Task.CompletedTask; return; }

        bool removeData = false;
        var dataChoice = System.Windows.MessageBox.Show(
            "Remover TAMBÉM seus dados locais (diário, reversão, quarentena, termos, preferências)?\n\n" +
            $"  {userData}\n  {machineData}\n\n" +
            "Isso pode impedir recuperar ajustes antigos. Padrão recomendado: NÃO remover.",
            "My Tali — remover dados?",
            System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning,
            System.Windows.MessageBoxResult.No);
        removeData = dataChoice == System.Windows.MessageBoxResult.Yes;

        var (started, message) = Thalita.WindowsIntegration.AppUninstallService.StartUninstall(
            AppContext.BaseDirectory, exePath,
            new Thalita.WindowsIntegration.UninstallOptions(RemoveUserData: removeData, RemoveMachineData: removeData));
        AppendLog((started ? "[Desinstalar] " : "[RECUSADO] ") + message);
        System.Windows.MessageBox.Show(message, "My Tali — Desinstalar",
            System.Windows.MessageBoxButton.OK,
            started ? System.Windows.MessageBoxImage.Information : System.Windows.MessageBoxImage.Error);
        await Task.CompletedTask;
    }

    private void RenderAboutView()
    {
        string version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? GetShortProductVersion();
        AddHeader("Sobre o My Tali", "Autoria, propósito e homenagem.");
        AddSectionCard("My Tali", string.Format(CultureInfo.CurrentCulture,
            T("Versão {0} · aplicativo local para diagnóstico, desempenho e manutenção cuidadosa do Windows."), version));
        AddSectionCard("Criador e titular", "Pablo H. P. Silva · codinome Sable. Criação e desenvolvimento do projeto.");
        AddSectionCard("Inspiração", "Thalita Azevedo d M inspirou o nome e a homenagem do projeto.");
        AddSectionCard("Homenagem · Provérbios 4:7",
            "“A sabedoria é a coisa principal; adquire pois sabedoria; emprega tudo o que possuis na aquisição do entendimento.”");
        AddSectionCard("Sobre os dados", "O consultor e os relatórios são processados localmente. O aplicativo não envia automaticamente informações do computador para servidores.");

        SignedUpdateTrustPolicy? updatePolicy = TryGetUpdateTrustPolicy(out string updatePolicyStatus);
        AddSectionCardWithButton("Atualização iniciada por você",
            updatePolicy is null
                ? $"Atualizações estão desativadas nesta compilação porque faltam parâmetros de confiança de publicação. {updatePolicyStatus}"
                : "A verificação só começa quando você clicar. O servidor de atualização receberá a conexão e poderá ver seu endereço IP; nenhum dado de hardware é enviado.",
            "Verificar atualizações (conecta à internet)",
            updatePolicy is null ? null : CheckForUpdatesAsync);
    }

    private static SignedUpdateTrustPolicy? TryGetUpdateTrustPolicy(out string status)
    {
        var assembly = typeof(MainWindow).Assembly;
        string manifestUrl = BrokerExecutableTrustVerifier.GetAssemblyMetadata(assembly, "MyTali.UpdateManifestUrl");
        string hostText = BrokerExecutableTrustVerifier.GetAssemblyMetadata(assembly, "MyTali.UpdateAllowedHosts");
        string primaryId = BrokerExecutableTrustVerifier.GetAssemblyMetadata(assembly, "MyTali.UpdatePrimaryKeyId");
        string primaryKey = BrokerExecutableTrustVerifier.GetAssemblyMetadata(assembly, "MyTali.UpdatePrimaryPublicKeySpki");
        string rotationId = BrokerExecutableTrustVerifier.GetAssemblyMetadata(assembly, "MyTali.UpdateRotationKeyId");
        string rotationKey = BrokerExecutableTrustVerifier.GetAssemblyMetadata(assembly, "MyTali.UpdateRotationPublicKeySpki");
        string publisher = BrokerExecutableTrustVerifier.GetAssemblyMetadata(assembly, "MyTali.UpdateInstallerThumbprint");
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(manifestUrl)) missing.Add("URL do manifesto");
        if (string.IsNullOrWhiteSpace(hostText)) missing.Add("host permitido");
        if (string.IsNullOrWhiteSpace(primaryId) || string.IsNullOrWhiteSpace(primaryKey)) missing.Add("chave pública principal");
        if (string.IsNullOrWhiteSpace(publisher)) missing.Add("thumbprint Authenticode do instalador");
        if (missing.Count > 0)
        {
            status = "Parâmetros ausentes: " + string.Join(", ", missing) + ".";
            return null;
        }
        if (!IsSafeUpdateKeyId(primaryId) || (!string.IsNullOrWhiteSpace(rotationId) && !IsSafeUpdateKeyId(rotationId)) ||
            (string.IsNullOrWhiteSpace(rotationId) != string.IsNullOrWhiteSpace(rotationKey)))
        {
            status = "Os identificadores das chaves de atualização estão incompletos ou inválidos.";
            return null;
        }

        string[] hostValues = hostText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (hostValues.Length == 0 || hostValues.Any(host => host.Contains('/') || host.Contains(':') || host.Contains('@')))
        {
            status = "A lista de hosts permitidos está inválida.";
            return null;
        }
        var hosts = new HashSet<string>(hostValues, StringComparer.OrdinalIgnoreCase);
        var keys = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [primaryId] = primaryKey
        };
        if (!string.IsNullOrWhiteSpace(rotationId)) keys.Add(rotationId, rotationKey);
        string currentVersion = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? string.Empty;
        try
        {
            _ = SignedUpdateManifestVerifier.ValidateManifestUri(manifestUrl, hosts);
            if (!BrokerExecutableTrustVerifier.TryNormalizeThumbprint(publisher, out _))
                throw new InvalidDataException("Thumbprint inválido.");
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            status = "A configuração de atualização não passou na validação local.";
            return null;
        }

        status = "Configuração de atualização presente.";
        return new SignedUpdateTrustPolicy(manifestUrl, hosts, keys, currentVersion, publisher);
    }

    private static bool IsSafeUpdateKeyId(string value) => value.Length is > 0 and <= 64 &&
        value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.');

    private async Task CheckForUpdatesAsync()
    {
        SignedUpdateTrustPolicy? policy = TryGetUpdateTrustPolicy(out string configStatus);
        if (policy is null)
        {
            MessageBox.Show(this, configStatus, "My Tali — atualização indisponível", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        MessageBoxResult networkConsent = MessageBox.Show(this,
            "O My Tali vai consultar o servidor de atualizações agora. O servidor poderá ver o endereço IP desta conexão. Nenhum dado de hardware será enviado. Deseja continuar?",
            "My Tali — verificar atualização", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (networkConsent != MessageBoxResult.Yes) return;

        TxtLockStatus.Text = "Consultando atualização solicitada…";
        try
        {
            using var updateClient = new SignedUpdateClient();
            SignedUpdateManifest manifest = await updateClient.CheckAsync(policy, DateTimeOffset.UtcNow);
            if (!manifest.IsUpdateAvailable)
            {
                TxtLockStatus.Text = "O My Tali já está na versão mais recente publicada.";
                MessageBox.Show(this, "Não há uma versão mais recente disponível.", "My Tali — atualização", MessageBoxButton.OK, MessageBoxImage.Information);
                AppendLog("[Atualização] Consulta manual concluída; nenhuma atualização disponível.");
                return;
            }

            string summary = $"Nova versão: {manifest.Version}\nVersão instalada: {policy.CurrentVersion}\nTamanho: {manifest.SizeBytes:N0} bytes\n\n{manifest.Notes}\n\nDeseja baixar o instalador verificado?";
            if (MessageBox.Show(this, summary, "My Tali — atualização encontrada", MessageBoxButton.YesNo,
                    MessageBoxImage.Information, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            TxtLockStatus.Text = "Baixando e verificando o instalador…";
            using VerifiedUpdateInstaller installer = await updateClient.DownloadAndVerifyAsync(manifest, policy.AllowedHosts);
            if (MessageBox.Show(this,
                    $"O instalador da versão {manifest.Version} passou pela verificação de tamanho, SHA-256 e Authenticode. Deseja iniciá-lo agora? O Windows exibirá o UAC.",
                    "My Tali — confirmar instalação", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                installer.DeleteAfterTrustLeaseIsReleased();
                TxtLockStatus.Text = "Instalação cancelada; o arquivo temporário foi removido quando possível.";
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(installer.InstallerPath)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = Path.GetDirectoryName(installer.InstallerPath)!
                });
                TxtLockStatus.Text = "Instalador iniciado. O UAC e a instalação são controlados pelo Windows.";
                AppendLog($"[Atualização] Instalador verificado da versão {manifest.Version} iniciado pelo usuário.");
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                installer.DeleteAfterTrustLeaseIsReleased();
                TxtLockStatus.Text = "Instalação cancelada no UAC; nenhum instalador foi iniciado.";
                AppendLog("[Atualização] Instalação cancelada no UAC.");
            }
        }
        catch (OperationCanceledException)
        {
            TxtLockStatus.Text = "Verificação de atualização cancelada.";
        }
        catch (Exception ex)
        {
            TxtLockStatus.Text = "Não foi possível verificar a atualização. Nenhuma instalação foi iniciada.";
            AppendLog($"[Atualização] Falha na consulta ou validação ({ex.GetType().Name}).");
            MessageBox.Show(this, "O manifesto, o download ou a assinatura não puderam ser validados. Nenhum instalador foi iniciado.",
                "My Tali — atualização recusada", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RenderMoreToolsView()
    {
        AddHeader("Mais ferramentas", "Acesse o consultor local, o histórico e as preferências.");
        var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        tools.Children.Add(CreateQuickCard("01", "Consultor local", "Orientações com dados e regras locais", () => NavigateToSection("aispecialist")));
        tools.Children.Add(CreateQuickCard("02", "Histórico", "Atividades e verificações recentes", () => NavigateToSection("history")));
        tools.Children.Add(CreateQuickCard("03", "Preferências", "Aparência e comportamento", () => NavigateToSection("settings")));
        WorkspacePanel.Children.Add(tools);
    }

    private void NavigateToSection(string section)
    {
        _activeSection = section;
        RenderActiveSection();
    }

    private void RenderOptimizationArea(SystemSnapshot snap)
    {
        AddHeader("Otimização",
            "Revise uma ação compatível por vez. As alterações reais exigem autorização explícita.");

        string selectedSubTab = _optSubTab is "state" or "catalog" or "blocks" ? "advanced" : _optSubTab;
        AddSubTabBar(new[]
        {
            ("wizard", "Assistente"),
            ("memory", "Memória"),
            ("network", "Internet e USB"),
            ("hardware", "Dispositivos"),
            ("advanced", "Avançado")
        }, selectedSubTab, selected => { _optSubTab = selected; RenderActiveSection(); });

        switch (_optSubTab)
        {
            case "wizard": RenderSequentialWizard(snap); break;
            case "memory": RenderMemoryDiagnostics(); break;
            case "network": RenderNetworkArea(snap); break;
            case "hardware": RenderHardwareTuning(snap); break;
            case "state":
                AddActionButton("← Voltar para Avançado", () => OpenOptimizationDetail("advanced"));
                RenderOptimizationState(snap);
                break;
            case "catalog":
                AddActionButton("← Voltar para Avançado", () => OpenOptimizationDetail("advanced"));
                RenderFullCatalog(snap);
                break;
            case "blocks":
                AddActionButton("← Voltar para Avançado", () => OpenOptimizationDetail("advanced"));
                RenderBlocksAndLegacy();
                break;
            case "advanced": RenderOptimizationAdvanced(); break;
        }
    }

    private void RenderOptimizationAdvanced()
    {
        AddSectionCard("Consultas avançadas", "As informações técnicas ficam recolhidas nesta área para manter a navegação principal mais simples.");
        var options = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        options.Children.Add(CreateQuickCard("01", "Estado atual", "O que já está configurado", () => OpenOptimizationDetail("state")));
        options.Children.Add(CreateQuickCard("02", "Catálogo técnico", "Ver todas as ações e compatibilidades", () => OpenOptimizationDetail("catalog")));
        options.Children.Add(CreateQuickCard("03", "Bloqueios e reparos", "Entender proteções e opções legadas", () => OpenOptimizationDetail("blocks")));
        WorkspacePanel.Children.Add(options);
    }

    private void OpenOptimizationDetail(string section)
    {
        _optSubTab = section;
        RenderActiveSection();
    }

    private void RenderOptimizationState(SystemSnapshot snap)
    {
        AddSectionCard("O que este computador já tem",
            $"Estado detectado pelo catálogo local em {snap.CapturedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm}. Isso descreve configurações consultadas; não significa que o My Tali as aplicou nem que um ganho de desempenho foi medido.");

        IReadOnlyList<CatalogEvaluation> evaluations = CatalogRepository.Evaluate(snap);
        foreach (var group in evaluations.GroupBy(x => x.Item.Category).OrderBy(x => x.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            var details = new StringBuilder();
            foreach (CatalogEvaluation evaluation in group)
            {
                (string state, string explanation) = GetOptimizationComputerState(evaluation);
                details.AppendLine($"{state} · {evaluation.Item.Name}");
                details.AppendLine($"Estado consultado: {evaluation.CurrentStateText}");
                details.AppendLine(explanation);
                details.AppendLine();
            }

            int known = group.Count(x => x.StateKnown);
            AddExpandableSection(group.Key,
                $"{known} de {group.Count()} item(ns) com estado conhecido neste grupo.", details.ToString().TrimEnd());
        }

        AddExpandableSection("Como ler esta lista",
            "Os rótulos distinguem estado conhecido, informação ausente e compatibilidade.",
            "“Atende ao objetivo” significa que o valor consultado já corresponde ao objetivo descrito no catálogo. “Precisa de revisão” indica uma diferença, não uma ordem para alterar. “Não confirmado” significa que o Windows ou o inventário não forneceu um valor confiável. Itens não suportados ou ainda não implementados aparecem como não verificados; nenhum dado é estimado.");
    }

    private static (string State, string Explanation) GetOptimizationComputerState(CatalogEvaluation evaluation)
    {
        string id = evaluation.Item.Id;
        string current = evaluation.CurrentStateText;

        if (id == "EXP-01" && evaluation.StateKnown)
        {
            if (current.Contains("ativa", StringComparison.OrdinalIgnoreCase))
                return ("Proteção ativa", "A Integridade da Memória está ativa. O My Tali não recomenda nem desativa essa proteção para buscar desempenho.");
            if (current.Contains("desativada", StringComparison.OrdinalIgnoreCase))
                return ("Proteção desativada", "A Integridade da Memória está desativada. Considere conferir Segurança do Windows; este item não é uma otimização recomendada.");
        }

        if (!evaluation.StateKnown)
            return ("Não confirmado", evaluation.ReasonIfNot is null
                ? "Este item não tem uma leitura específica e confiável nesta versão. Não o considere ativo ou ausente com base neste resultado."
                : $"{evaluation.ReasonIfNot}. O estado atual não foi confirmado; não o considere ativo ou ausente.");
        if (!evaluation.Applies)
            return ("Não se aplica", evaluation.ReasonIfNot ?? "A compatibilidade necessária não foi confirmada.");
        if (evaluation.Needed)
            return ("Precisa de revisão", "O valor consultado difere do objetivo descrito. Confira compatibilidade, impacto e reversão antes de decidir.");
        return ("Atende ao objetivo", "O valor consultado corresponde ao objetivo do catálogo. Isso não comprova ganho de desempenho.");
    }

    private void RenderMemoryDiagnostics()
    {
        AddSectionCard("Diagnóstico e otimização de memória", "Consulte o uso atual e, se necessário, solicite ao Windows que reduza a memória residente de processos selecionados. Isso não apaga arquivos, não fecha programas e o processo pode voltar a usar RAM quando precisar.");
        AddSectionCardWithButton("Atualizar dados", "Consulta a memória física disponível, o limite de memória comprometida e os maiores working sets visíveis para esta conta. Não altera processos nem exige elevação.",
            _memorySnapshotLoading ? "Lendo dados do Windows…" : "Coletar dados agora", _memorySnapshotLoading ? null : CollectMemorySnapshotAsync);

        if (_memorySnapshotError is not null)
        {
            AddSectionCard("Leitura indisponível", _memorySnapshotError);
            return;
        }

        if (_memorySnapshot is not { } snapshot)
        {
            AddSectionCard("Ainda não há uma leitura", "Use “Coletar dados agora” para consultar os valores atuais. Nenhum dado estimado será exibido.");
            return;
        }

        var metrics = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        metrics.Children.Add(CreateMetricCard("RAM TOTAL", MemoryMetrics.FormatBytes(snapshot.TotalPhysicalBytes), "Memória física detectada pelo Windows"));
        metrics.Children.Add(CreateMetricCard("DISPONÍVEL", MemoryMetrics.FormatBytes(snapshot.AvailablePhysicalBytes),
            $"{FormatOptionalPercent(MemoryMetrics.AvailablePhysicalPercent(snapshot.TotalPhysicalBytes, snapshot.AvailablePhysicalBytes))} do total; inclui listas reutilizáveis pelo Windows"));
        metrics.Children.Add(CreateMetricCard("COMPROMISSO", MemoryMetrics.FormatBytes(snapshot.CommitBytes),
            $"Limite: {MemoryMetrics.FormatBytes(snapshot.CommitLimitBytes)} · {FormatOptionalPercent(MemoryMetrics.CommitPercent(snapshot.CommitBytes, snapshot.CommitLimitBytes))}"));
        WorkspacePanel.Children.Add(metrics);

        AddSectionCard("Como interpretar", $"A leitura foi feita em {snapshot.CapturedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm:ss}. Uma amostra isolada não confirma pressão, vazamento ou ganho de desempenho. “Cache do sistema” ({MemoryMetrics.FormatBytes(snapshot.SystemCacheBytes)}) é uma métrica distinta e não deve ser somada à memória disponível.");

        var processCard = new Border
        {
            Background = (Brush)FindResource("BgPanel"),
            BorderBrush = (Brush)FindResource("BorderSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var processPanel = new StackPanel();
        processPanel.Children.Add(new TextBlock { Text = "Maiores processos visíveis", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("AccentPrimary"), Margin = new Thickness(0, 0, 0, 6) });
        processPanel.Children.Add(new TextBlock { Text = "Working set é a memória residente do processo neste instante; memória privada é outro indicador. A lista fica limitada à sessão atual. Nomes/PIDs são lidos localmente e não enviados.", FontSize = 12, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });

        if (!snapshot.ProcessEnumerationAvailable)
        {
            processPanel.Children.Add(new TextBlock { Text = "O Windows não disponibilizou a lista de processos nesta leitura.", Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap });
        }
        else if (snapshot.TopProcesses.Count == 0)
        {
            processPanel.Children.Add(new TextBlock { Text = "Nenhum processo elegível para exibição foi encontrado.", Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap });
        }
        else
        {
            var rows = new StackPanel();
            var header = CreateMemoryProcessRow("Processo", "PID", "Working set", "Memória privada", true);
            rows.Children.Add(header);
            foreach (ProcessMemoryUsage process in snapshot.TopProcesses)
            {
                rows.Children.Add(CreateMemoryProcessRow(
                    process.ProcessName,
                    process.ProcessId.ToString("N0"),
                    MemoryMetrics.FormatBytes((ulong)Math.Max(0, process.WorkingSetBytes)),
                    MemoryMetrics.FormatBytes((ulong)Math.Max(0, process.PrivateBytes)),
                    false,
                    process,
                    () => RenderActiveSection()));
            }
            var scroll = new ScrollViewer
            {
                MaxHeight = 330,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = (Brush)FindResource("BgElevated"),
                BorderBrush = (Brush)FindResource("BorderSubtle"),
                BorderThickness = new Thickness(1),
                Content = rows
            };
            processPanel.Children.Add(scroll);
        }

        var selectedProcesses = snapshot.TopProcesses
            .Where(p => _memorySelectedProcessIds.Contains(p.ProcessId) && MemoryDiagnosticsCollector.CanRequestWorkingSetTrim(p))
            .Take(12)
            .ToArray();
        var optimizeButton = new Button
        {
            Content = _memoryTrimLoading ? "Solicitando ao Windows…" : $"Reduzir memória residente dos selecionados ({selectedProcesses.Length})",
            Style = (Style)FindResource("PrimaryBtn"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 10, 0, 0),
            IsEnabled = !_memoryTrimLoading && selectedProcesses.Length > 0,
            ToolTip = "Solicita ao Windows que remova páginas não essenciais da RAM física dos processos selecionados. Não encerra os processos e não garante ganho de velocidade."
        };
        optimizeButton.Click += async (_, _) => await OptimizeSelectedWorkingSetsAsync(selectedProcesses);
        processPanel.Children.Add(optimizeButton);
        processPanel.Children.Add(new TextBlock
        {
            Text = "Esta ação é manual. Processos protegidos, o My Tali e o Explorador de Arquivos não podem ser selecionados. A memória pode ser carregada novamente pelo Windows conforme o uso.",
            FontSize = 11,
            Foreground = (Brush)FindResource("TextMuted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 7, 0, 0)
        });

        processPanel.Children.Add(new TextBlock { Text = $"Processos no sistema (Windows): {snapshot.SystemProcessCount} · processos desta sessão sem leitura: {snapshot.ProcessesUnreadable} · carga física reportada pelo Windows: {snapshot.MemoryLoadPercent}%", FontSize = 11, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        processCard.Child = processPanel;
        WorkspacePanel.Children.Add(processCard);
    }

    private Grid CreateMemoryProcessRow(string process, string pid, string workingSet, string privateBytes, bool isHeader, ProcessMemoryUsage? processInfo = null, Action? selectionChanged = null)
    {
        var row = new Grid { MinHeight = isHeader ? 30 : 34, Background = isHeader ? (Brush)FindResource("BgElevated") : Brushes.Transparent };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        if (!isHeader && processInfo is not null)
        {
            bool canTrim = MemoryDiagnosticsCollector.CanRequestWorkingSetTrim(processInfo);
            var check = new CheckBox
            {
                IsChecked = _memorySelectedProcessIds.Contains(processInfo.ProcessId),
                IsEnabled = canTrim && !_memoryTrimLoading,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                ToolTip = canTrim ? "Selecionar para solicitar redução da memória residente" : "Processo protegido ou sem identidade confirmada"
            };
            check.Checked += (_, _) => { _memorySelectedProcessIds.Add(processInfo.ProcessId); selectionChanged?.Invoke(); };
            check.Unchecked += (_, _) => { _memorySelectedProcessIds.Remove(processInfo.ProcessId); selectionChanged?.Invoke(); };
            Grid.SetColumn(check, 0);
            row.Children.Add(check);
        }
        string[] cells = [process, pid, workingSet, privateBytes];
        for (int index = 0; index < cells.Length; index++)
        {
            var cell = new TextBlock
            {
                Text = cells[index],
                FontSize = isHeader ? 10.5 : 11.5,
                FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = (Brush)FindResource(isHeader ? "TextMuted" : "TextPrimary"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(8, 4, 8, 4),
                ToolTip = cells[index]
            };
            Grid.SetColumn(cell, index + 1);
            row.Children.Add(cell);
        }
        return row;
    }

    private async Task CollectMemorySnapshotAsync()
    {
        _memorySelectedProcessIds.Clear();
        _memorySnapshotLoading = true;
        _memorySnapshotError = null;
        SetUiLocked(false, "Consultando métricas locais de memória…");
        RenderActiveSection();
        try
        {
            _memorySnapshot = await Task.Run(() => MemoryDiagnosticsCollector.Collect());
            _memorySnapshotError = null;
            AppendLog("[Memória] Snapshot local coletado sob demanda; nenhuma ação foi executada em processos.");
        }
        catch (Exception ex)
        {
            _memorySnapshot = null;
            _memorySnapshotError = "O Windows não disponibilizou uma ou mais métricas. Tente novamente; nenhum processo foi alterado. Detalhes técnicos: " + SanitizeHistoryMessage(ex.Message);
            AppendLog($"[Memória] A coleta falhou ({ex.GetType().Name}); nenhuma ação foi executada.");
        }
        finally
        {
            _memorySnapshotLoading = false;
            TxtLockStatus.Text = "Leitura de memória concluída. Nenhuma alteração foi feita.";
            RenderActiveSection();
        }
    }

    private async Task OptimizeSelectedWorkingSetsAsync(IReadOnlyList<ProcessMemoryUsage> selectedProcesses)
    {
        if (_memoryTrimLoading || selectedProcesses.Count == 0) return;
        string list = string.Join("\n", selectedProcesses.Select(p => $"• {p.ProcessName} ({p.ProcessId})"));
        var confirm = MessageBox.Show(
            $"O Windows receberá uma solicitação para reduzir a memória residente destes processos:\n\n{list}\n\nIsso não fecha programas nem apaga dados. Pode haver uma pequena pausa e a memória pode voltar a ser usada. Deseja continuar?",
            "Reduzir memória residente",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        _memoryTrimLoading = true;
        SetUiLocked(false, "Solicitando ao Windows a redução da memória residente…");
        RenderActiveSection();
        try
        {
            IReadOnlyList<MemoryDiagnosticsCollector.WorkingSetTrimResult> results = await Task.Run(() => MemoryDiagnosticsCollector.RequestWorkingSetTrim(selectedProcesses));
            _memorySnapshot = await Task.Run(() => MemoryDiagnosticsCollector.Collect());
            _memorySnapshotError = null;
            _memorySelectedProcessIds.Clear();
            int successes = results.Count(r => r.Success);
            string resultLine = string.Join("\n", results.Select(r => r.Success
                ? $"• {r.ProcessName}: {MemoryMetrics.FormatBytes((ulong)Math.Max(0, r.BeforeBytes))} → {MemoryMetrics.FormatBytes((ulong)Math.Max(0, r.AfterBytes))}"
                : $"• {r.ProcessName}: não foi possível ({r.Message})"));
            AppendLog($"[Memória] Solicitação manual enviada para {selectedProcesses.Count} processo(s); sucesso em {successes}. Nenhum processo foi encerrado.");
            MessageBox.Show($"Solicitações concluídas: {successes} de {results.Count}.\n\n{resultLine}\n\nO valor pode mudar novamente quando os programas precisarem de memória.",
                "Resultado da otimização de memória", MessageBoxButton.OK,
                successes == results.Count ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _memorySnapshotError = "Não foi possível concluir a solicitação de memória. Nenhum programa foi encerrado. Atualize os dados e tente novamente.";
            AppendLog($"[Memória] Solicitação de redução falhou ({ex.GetType().Name}); nenhum processo foi encerrado.");
        }
        finally
        {
            _memoryTrimLoading = false;
            TxtLockStatus.Text = "Solicitação de memória concluída. Confira novamente os valores atuais.";
            RenderActiveSection();
        }
    }

    private void RenderSequentialWizard(SystemSnapshot snap)
    {
        RenderOptimizationModeSelector();
        if (_useCompleteOptimization) { RenderCompleteOptimization(snap); return; }
        AddSectionCard("Assistente de otimização",
            "Escolha seu objetivo. O assistente apresenta uma recomendação por vez e deixa claro se a ação é compatível, simulada ou real.");

        var goalBar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        foreach (WizardGoal g in Enum.GetValues<WizardGoal>())
        {
            var btn = new Button
            {
                Content = WizardGoalLabel(g),
                Style = (Style)FindResource(_wizardGoal == g ? "PrimaryBtn" : "SecondaryBtn"),
                Margin = new Thickness(0, 0, 6, 6)
            };
            btn.Click += (_, _) =>
            {
                _wizardGoal = g;
                _selectedGoalProfile = GetGoalProfile(g);
                PersistUserSettings();
                if (_wizardActive)
                    StartSequentialWizardInternal();
                else
                    RenderActiveSection();
            };
            goalBar.Children.Add(btn);
        }
        WorkspacePanel.Children.Add(goalBar);

        if (!_wizardActive)
        {
            AddSectionCard("Porta de Integridade Pré-Otimização",
                $"Estado atual do gate: {_integrityGate.Status} — {_integrityGate.Summary}");
            AddActionButton("Iniciar Assistente Sequencial (com verificação de integridade)", ShowIntegrityGateModal);
            return;
        }

        if (_wizardIndex >= _wizardSteps.Count)
        {
            int applied = _wizardDecisions.Values.Count(v => v == WizardStepDecision.Applied);
            int simulated = _wizardDecisions.Values.Count(v => v == WizardStepDecision.Simulated);
            int declined = _wizardDecisions.Values.Count(v => v == WizardStepDecision.Declined);
            int skipped = _wizardDecisions.Values.Count(v => v == WizardStepDecision.Skipped);
            int blocked = _wizardDecisions.Values.Count(v => v == WizardStepDecision.Blocked);
            AddSectionCard("Sessão Guiada Concluída",
                $"Etapas: {_wizardSteps.Count} · aplicadas: {applied} · simuladas: {simulated} · recusadas: {declined} · puladas: {skipped} · bloqueadas ou sem confirmação: {blocked}.");
            AddActionButton("Reiniciar Assistente", StartSequentialWizardInternal);
            return;
        }

        var step = _wizardSteps[_wizardIndex];
        var card = new Border
        {
            Background = (Brush)FindResource("BgPanel"),
            BorderBrush = (Brush)FindResource("AccentPrimary"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(18),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock
        {
            Text = $"Etapa {step.StepNumber} de {step.TotalSteps} · {step.Evaluation.Item.Category}",
            FontSize = 12,
            Foreground = (Brush)FindResource("AccentPrimary"),
            FontWeight = FontWeights.SemiBold
        });
        sp.Children.Add(new TextBlock
        {
            Text = step.PlainTitle,
            FontSize = 17,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextPrimary"),
            Margin = new Thickness(0, 4, 0, 8),
            TextWrapping = TextWrapping.Wrap
        });
        sp.Children.Add(new TextBlock
        {
            Text =
                $"O que encontramos: {step.Evaluation.CurrentStateText}\n" +
                $"Mudança proposta: {step.Evaluation.Item.Objective}\n" +
                $"Por que agora: {step.WhyRecommended}\n\n" +
                $"Benefício esperado: {step.ExpectedBenefit}\n" +
                $"Riscos / efeitos colaterais: {step.RisksAndSideEffects}\n" +
                $"Como desfazer: {step.Evaluation.Item.RollbackMethod}" +
                (step.RequiresReboot ? "\nAviso: Requer reinicialização para entrar em vigor." : "") +
                (BrokerDispatcher.IsCatalogOperationImplemented(step.Evaluation.Item.Id) ? "\nAntes da alteração real, o Broker tentará criar e confirmar um ponto de restauração do Windows. Se o Windows recusar, haverá um aviso único por sessão administrativa para autorizar ou cancelar as ações elegíveis sem o ponto; as demais confirmações e verificações continuam. O ponto não substitui backup dos seus arquivos." : ""),
            FontSize = 12.5,
            Foreground = (Brush)FindResource("TextPrimary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        string choiceDisclosure = GetWizardChoiceDisclosure(step);
        if (!string.IsNullOrWhiteSpace(choiceDisclosure))
        {
            var riskNotice = new Border
            {
                Background = (Brush)FindResource("BgElevated"),
                BorderBrush = (Brush)FindResource(step.Evaluation.Item.Id == "EXP-01" ? "DangerBrush" : "WarningBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11),
                Margin = new Thickness(0, 0, 0, 12),
                Child = new TextBlock
                {
                    Text = choiceDisclosure + "\n\nSim aplica ou simula a escolha. Não recusa este ajuste. Pular registra a etapa como ignorada.",
                    FontSize = 12,
                    FontWeight = step.Evaluation.Item.Id == "EXP-01" ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = (Brush)FindResource("TextPrimary"),
                    TextWrapping = TextWrapping.Wrap
                }
            };
            sp.Children.Add(riskNotice);
        }

        _activeWizardExpander = new Expander
        {
            Header = "Entender compatibilidade, evidência e detalhes técnicos",
            Foreground = (Brush)FindResource("TextMuted"),
            IsExpanded = false,
            Margin = new Thickness(0, 0, 0, 14),
            Content = new Border
            {
                Background = (Brush)FindResource("BgDeep"),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 6, 0, 0),
                CornerRadius = new CornerRadius(4),
                Child = new TextBlock
                {
                    Text = $"Código interno: {step.Evaluation.Item.Id}\n\nCompatibilidade com este PC:\n{step.CompatibilityText}\n\nEvidência disponível:\n{step.EvidenceSummary}\n\nComando / chave técnica:\n{step.TechnicalCommand}\n\nProcedimento técnico de reversão:\n{step.RollbackCommand}",
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    FontSize = 11.5,
                    Foreground = (Brush)FindResource("TextPrimary"),
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };
        sp.Children.Add(_activeWizardExpander);

        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        bool operationImplemented = BrokerDispatcher.IsCatalogOperationImplemented(step.Evaluation.Item.Id);
        bool canApplyNow = step.CanApply && step.Evaluation.Needed && operationImplemented;
        var btnApply = new Button
        {
            Content = canApplyNow
                ? "Sim · Aplicar / Simular"
                : !step.CanApply
                    ? "Bloqueado neste hardware"
                    : !operationImplemented
                        ? "Ainda não disponível"
                        : "Já está no estado recomendado",
            Style = (Style)FindResource("PrimaryBtn"),
            IsEnabled = canApplyNow,
            Margin = new Thickness(0, 0, 8, 6)
        };
        var btnDecline = new Button { Content = "Não · recusar ajuste", Style = (Style)FindResource("SecondaryBtn"), Margin = new Thickness(0, 0, 8, 6) };
        var btnSkip = new Button { Content = "Pular etapa", Style = (Style)FindResource("SecondaryBtn"), Margin = new Thickness(0, 0, 8, 6) };
        var btnAskAi = new Button { Content = "Consultar orientações locais", Style = (Style)FindResource("SecondaryBtn"), Margin = new Thickness(0, 0, 8, 6), ToolTip = "Consulta local, sem conexão externa." };
        var btnBack = new Button { Content = "Voltar", Style = (Style)FindResource("SecondaryBtn"), IsEnabled = _wizardIndex > 0, Margin = new Thickness(0, 0, 8, 6) };
        var btnCancel = new Button { Content = "Cancelar Assistente", Style = (Style)FindResource("SecondaryBtn"), Margin = new Thickness(0, 0, 0, 6) };

        BindAsyncButton(btnApply, $"Aplicar etapa {step.StepNumber}", async () => await ApplyCurrentWizardStepAsync(step));
        btnDecline.Click += (_, _) => DeclineCurrentWizardStep(step);
        btnSkip.Click += (_, _) => SkipCurrentWizardStep(step);
        btnAskAi.Click += (_, _) =>
        {
            _aiFocusItemId = step.Evaluation.Item.Id;
            _aiQuestion = $"Explique detalhadamente o item {step.Evaluation.Item.Id} ({step.Evaluation.Item.Name}) para o meu hardware.";
            _aiReport = IntelligenceEngine.ConsultHardwareSpecialist(snap, _aiQuestion, _aiFocusItemId, _memorySnapshot);
            _activeSection = "aispecialist";
            RenderActiveSection();
        };
        btnBack.Click += (_, _) => { if (_wizardIndex > 0) { _wizardIndex--; RenderActiveSection(); } };
        btnCancel.Click += (_, _) => { _wizardActive = false; RenderActiveSection(); };

        row.Children.Add(btnApply);
        row.Children.Add(btnDecline);
        row.Children.Add(btnSkip);
        row.Children.Add(btnAskAi);
        row.Children.Add(btnBack);
        row.Children.Add(btnCancel);
        sp.Children.Add(row);

        card.Child = sp;
        WorkspacePanel.Children.Add(card);
    }

    private async Task ApplyCurrentWizardStepAsync(SequentialWizardStep step)
    {
        if (!step.CanApply || !step.Evaluation.Needed || !BrokerDispatcher.IsCatalogOperationImplemented(step.Evaluation.Item.Id))
        {
            _wizardDecisions[step.Evaluation.Item.Id] = WizardStepDecision.Blocked;
            _wizardIndex++;
            RenderActiveSection();
            return;
        }
        bool simulation = _modeLock.CurrentMode == OperationalMode.Simulacao;
        bool ok = await ExecuteBrokerOperationAsync(BrokerCommandType.ApplyCatalogItem, step.Evaluation.Item.Id);
        _wizardDecisions[step.Evaluation.Item.Id] = !ok
            ? WizardStepDecision.Blocked
            : simulation ? WizardStepDecision.Simulated : WizardStepDecision.Applied;
        PersistUserSettings();
        _wizardIndex++;
        RenderActiveSection();
    }

    private void SkipCurrentWizardStep(SequentialWizardStep step)
    {
        _wizardDecisions[step.Evaluation.Item.Id] = WizardStepDecision.Skipped;
        PersistUserSettings();
        AppendLog($"[Assistente] Etapa {step.StepNumber} ({step.Evaluation.Item.Id}) pulada pelo usuário.");
        _wizardIndex++;
        RenderActiveSection();
    }

    private void DeclineCurrentWizardStep(SequentialWizardStep step)
    {
        _wizardDecisions[step.Evaluation.Item.Id] = WizardStepDecision.Declined;
        PersistUserSettings();
        AppendLog($"[Assistente] Etapa {step.StepNumber} ({step.Evaluation.Item.Id}) recusada pelo usuário; nenhuma alteração foi solicitada.");
        _wizardIndex++;
        RenderActiveSection();
    }

    private static string GetWizardChoiceDisclosure(SequentialWizardStep step) => step.Evaluation.Item.Id switch
    {
        "ESS-03" when step.Evaluation.CurrentStateText.Contains("Indeterminado", StringComparison.OrdinalIgnoreCase) =>
            "Aviso: o estado de TRIM não pôde ser lido. Se você escolher Sim, o My Tali pedirá ao Windows para habilitar TRIM no NTFS e conferirá o resultado. Em HDD ou dispositivo sem suporte, não há ganho garantido.",
        "ESS-03" =>
            "Aviso: o disco do Windows não foi confirmado como SSD/NVMe. O TRIM será habilitado no NTFS; o próprio dispositivo precisa oferecer suporte para receber essas notificações.",
        "NET-07" when step.Evaluation.CurrentStateText.Contains("Ethernet", StringComparison.OrdinalIgnoreCase) =>
            "Aviso: sua conexão atual usa Ethernet. Se escolher Sim, o My Tali fará o teste RSC nessa interface, mesmo que a recomendação original fosse para Wi-Fi. O uso de CPU pode subir e a conexão pode precisar ser reconectada.",
        "NET-07" =>
            "Aviso: o teste desligará RSC em IPv4 e IPv6 na interface conectada. O efeito varia por driver; o uso de CPU pode subir e talvez seja necessário reconectar a rede.",
        "EXP-01" =>
            "Risco alto: desligar a Integridade da Memória reduz a proteção contra alterações maliciosas no kernel. Exige reinicialização e a proteção pode não ser desligada se houver bloqueio UEFI ou política ativa.",
        "EXP-03" =>
            "Aviso: o plano Alto desempenho pode aumentar consumo e temperatura, inclusive em repouso. O plano personalizado existente não será apagado; o My Tali registra o plano anterior para permitir a reversão.",
        _ => string.Empty
    };

    private void RenderNetworkArea(SystemSnapshot snap)
    {
        var network = snap.NetworkAdapters.FirstOrDefault();
        string networkSummary = network is null
            ? "Nenhum adaptador ativo foi identificado."
            : network.GatewayAvgMs.HasValue || network.GatewayJitterMs.HasValue || network.PacketLossPct.HasValue
                ? $"{network.AdapterName} · ping ICMP até o gateway {FormatLatency(network.GatewayAvgMs)} ms · variação {FormatLatency(network.GatewayJitterMs)} ms · respostas ICMP sem retorno {FormatOptionalPercent(network.PacketLossPct)}."
                : $"{network.AdapterName} está conectado, mas não há medição atual de latência, variação ou perda.";
        string networkDetails = snap.NetworkAdapters.Count == 0
            ? "Nenhum adaptador foi consultado no inventário atual."
            : string.Join("\n\n", snap.NetworkAdapters.Select(n =>
                $"{n.AdapterName} ({n.Kind} · {n.LinkSpeed} · driver {n.DriverVersion})\n" +
                $"Ping ICMP até o gateway: {FormatLatency(n.GatewayAvgMs)} ms · variação: {FormatLatency(n.GatewayJitterMs)} ms · respostas sem retorno: {FormatOptionalPercent(n.PacketLossPct)}\n" +
                $"MTU: {n.Mtu?.ToString() ?? "indisponível"} · TCP Auto-Tuning: {n.TcpAutoTuning ?? "indisponível"} · RSS: {n.RssEnabled?.ToString() ?? "indisponível"} · EEE: {n.EeeEnabled?.ToString() ?? "indisponível"} · DNS: {n.ActiveDnsServers ?? "indisponível"}"));
        AddExpandableSection("Rede detectada", networkSummary, networkDetails);

        AddSectionCard("Teste rápido de conexão",
            "Mede o tempo de resposta ao roteador e a um destino público, além da resolução DNS. Envia apenas pequenas consultas de diagnóstico; não baixa nem envia arquivos.");

        string[] activeAdapterNames = snap.NetworkAdapters
            .Select(adapter => adapter.AdapterName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (activeAdapterNames.Length > 0)
        {
            if (_networkDiagnosticAdapterDescription is null ||
                !activeAdapterNames.Contains(_networkDiagnosticAdapterDescription, StringComparer.OrdinalIgnoreCase))
                _networkDiagnosticAdapterDescription = activeAdapterNames[0];

            var controls = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            var adapterPicker = new ComboBox
            {
                ItemsSource = activeAdapterNames,
                SelectedItem = _networkDiagnosticAdapterDescription,
                MinWidth = 280,
                MaxWidth = 620,
                Margin = new Thickness(0, 0, 8, 8),
                IsEnabled = !_networkDiagnosticBusy,
                ToolTip = "Escolha o adaptador ativo que será avaliado."
            };
            adapterPicker.SelectionChanged += (_, _) =>
            {
                if (adapterPicker.SelectedItem is string selected)
                    _networkDiagnosticAdapterDescription = selected;
            };
            controls.Children.Add(adapterPicker);

            if (_networkDiagnosticBusy)
            {
                var cancelButton = new Button
                {
                    Content = "Cancelar teste",
                    Style = (Style)FindResource("SecondaryBtn"),
                    Margin = new Thickness(0, 0, 8, 8)
                };
                cancelButton.Click += (_, _) => _networkDiagnosticCts?.Cancel();
                controls.Children.Add(cancelButton);
                controls.Children.Add(new TextBlock
                {
                    Text = "Consultando rede…",
                    Foreground = (Brush)FindResource("TextMuted"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 8)
                });
            }
            else
            {
                var runButton = new Button
                {
                    Content = "Executar diagnóstico rápido",
                    Style = (Style)FindResource("PrimaryBtn"),
                    Margin = new Thickness(0, 0, 8, 8)
                };
                runButton.Click += async (_, _) => await RunNetworkDiagnosticsAsync(_networkDiagnosticAdapterDescription!);
                controls.Children.Add(runButton);

                var loadButton = new Button
                {
                    Content = "Comparar antes, durante e depois do tráfego",
                    Style = (Style)FindResource("SecondaryBtn"),
                    Margin = new Thickness(0, 0, 8, 8),
                    ToolTip = "Você inicia e controla o download/upload; o My Tali coleta apenas pequenas amostras ICMP."
                };
                loadButton.Click += async (_, _) => await RunNetworkLoadDiagnosticsAsync(_networkDiagnosticAdapterDescription!);
                controls.Children.Add(loadButton);
            }
            WorkspacePanel.Children.Add(controls);
        }
        else
        {
            AddSectionCard("Teste rápido indisponível", "O Windows não informou um adaptador de rede ativo para consultar. Atualize o inventário quando a conexão estiver ativa.");
        }

        if (_networkDiagnosticMessage is not null)
            AddSectionCard("Resultado do último teste", _networkDiagnosticMessage);
        if (_networkDiagnosticReport is { } report)
            AddSectionCard("Medições do último teste", FormatNetworkDiagnosticReport(report));
        if (_networkLoadDiagnosticReport is { } loadReport)
            AddSectionCard("Comparação da latência com tráfego", FormatNetworkLoadDiagnosticReport(loadReport));

        var profileBar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        foreach (IntelligenceEngine.NetworkContextProfile p in Enum.GetValues<IntelligenceEngine.NetworkContextProfile>())
        {
            var btn = new Button
            {
                Content = NetworkProfileLabel(p),
                Style = (Style)FindResource(_netProfile == p ? "PrimaryBtn" : "SecondaryBtn"),
                Margin = new Thickness(0, 0, 6, 6)
            };
            btn.Click += (_, _) => { _netProfile = p; RenderActiveSection(); };
            profileBar.Children.Add(btn);
        }
        WorkspacePanel.Children.Add(profileBar);

        var card = IntelligenceEngine.AnalyzeNetworkEnvironment(snap, _netProfile);
        AddExpandableSection($"Diagnóstico: {NetworkProfileLabel(_netProfile)}",
            card.Diagnosis,
            $"As medições de gateway usam seis tentativas ICMP; roteadores podem filtrar esse tipo de resposta. Elas não medem perda de pacotes em jogos ou na internet.\n\nRecomendações:\n{string.Join("\n", card.Recommendations.Select(r => $"• {r}"))}\n\nLimite: {card.TradeoffWarning}");

        AddSectionCard("Otimizações de conectividade e USB",
            "Ajustes de rede e energia USB estão reunidos nesta área. O resultado depende do adaptador, do driver e do plano de energia.");
        RenderCatalogActionCards(
            CatalogRepository.Evaluate(snap).Where(e => e.Item.Category == "Rede").ToArray(),
            "Ajustes de internet e rede");
        RenderCatalogActionCards(
            CatalogRepository.Evaluate(snap).Where(e => e.Item.Id == "USB-01").ToArray(),
            "Energia de dispositivos USB");
    }

    private async Task RunNetworkDiagnosticsAsync(string adapterDescription)
    {
        if (_networkDiagnosticBusy) return;
        var choice = MessageBox.Show(this,
            "O teste fará cinco consultas ICMP ao roteador, cinco a um destino público (1.1.1.1) e uma consulta DNS para www.microsoft.com. " +
            "As consultas são pequenas e não transferem arquivos. O teste não mede latência sob carga; respostas ICMP podem ser filtradas pela rede. Deseja continuar?",
            "Confirmar diagnóstico de rede", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (choice != MessageBoxResult.Yes) return;

        _networkDiagnosticBusy = true;
        _networkDiagnosticMessage = "Diagnóstico em andamento. Você pode cancelar a qualquer momento.";
        _networkDiagnosticReport = null;
        var diagnosticCts = new CancellationTokenSource();
        _networkDiagnosticCts = diagnosticCts;
        try
        {
            RenderActiveSection();
            NetworkDiagnosticReport report = await NetworkDiagnosticsCollector.CollectAsync(adapterDescription, diagnosticCts.Token);
            _networkDiagnosticReport = report;
            _networkDiagnosticMessage = "Diagnóstico concluído. Os valores medem apenas o momento desta consulta.";
            AppendLog("[Rede] Diagnóstico rápido concluído. Consulte as medições e a metodologia na tela de Rede.");
        }
        catch (OperationCanceledException) when (diagnosticCts.IsCancellationRequested)
        {
            _networkDiagnosticMessage = "Diagnóstico cancelado. Nenhuma transferência de arquivos foi iniciada.";
            AppendLog("[Rede] Diagnóstico rápido cancelado pelo usuário.");
        }
        catch (Exception ex)
        {
            _networkDiagnosticMessage = ex is InvalidOperationException
                ? ex.Message
                : "Não foi possível concluir o diagnóstico. Confira a conexão e tente novamente.";
            AppendLog($"[Rede] Diagnóstico não concluído ({ex.GetType().Name}).");
        }
        finally
        {
            _networkDiagnosticBusy = false;
            diagnosticCts.Dispose();
            if (ReferenceEquals(_networkDiagnosticCts, diagnosticCts)) _networkDiagnosticCts = null;
            if (!_windowClosing) RenderActiveSection();
        }
    }

    private async Task RunNetworkLoadDiagnosticsAsync(string adapterDescription)
    {
        if (_networkDiagnosticBusy) return;
        var choice = MessageBox.Show(this,
            "Esta comparação faz três coletas curtas de ping ao roteador e a 1.1.1.1. O My Tali não gera download nem upload. " +
            "Você iniciará e interromperá manualmente o tráfego entre as coletas. ICMP pode ser filtrado pela rede. Deseja continuar?",
            "Confirmar comparação de rede", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (choice != MessageBoxResult.Yes) return;

        _networkDiagnosticBusy = true;
        _networkDiagnosticReport = null;
        _networkLoadDiagnosticReport = null;
        var diagnosticCts = new CancellationTokenSource();
        _networkDiagnosticCts = diagnosticCts;
        try
        {
            _networkDiagnosticMessage = "Coletando a linha de base sem tráfego intenso…";
            RenderActiveSection();
            DateTimeOffset startedAt = DateTimeOffset.UtcNow;
            NetworkLoadPhaseMetrics idle = await NetworkDiagnosticsCollector.CollectLoadPhaseAsync(adapterDescription, diagnosticCts.Token);

            _networkDiagnosticMessage = "Linha de base pronta. Inicie agora o download/upload que deseja comparar.";
            RenderActiveSection();
            var startTraffic = MessageBox.Show(this,
                "Linha de base coletada. Inicie o tráfego que deseja avaliar (por exemplo, um download ou upload iniciado por você) e selecione Sim. " +
                "O My Tali não transfere arquivos; a próxima coleta leva alguns segundos.",
                "Iniciar tráfego manual", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (startTraffic != MessageBoxResult.Yes)
            {
                _networkDiagnosticMessage = "Comparação encerrada antes da fase com tráfego; nenhum tráfego foi gerado pelo My Tali.";
                AppendLog("[Rede] Comparação antes/durante/depois encerrada pelo usuário antes da fase sob carga.");
                return;
            }

            _networkDiagnosticMessage = "Coletando latência durante o tráfego iniciado por você…";
            RenderActiveSection();
            NetworkLoadPhaseMetrics loaded = await NetworkDiagnosticsCollector.CollectLoadPhaseAsync(adapterDescription, diagnosticCts.Token);

            var stopTraffic = MessageBox.Show(this,
                "A coleta durante o tráfego terminou. Pare agora o download/upload. Selecione Sim para medir a recuperação ou Não para encerrar sem essa fase.",
                "Encerrar tráfego manual", MessageBoxButton.YesNo, MessageBoxImage.Information);
            NetworkLoadPhaseMetrics? recovery = null;
            if (stopTraffic == MessageBoxResult.Yes)
            {
                _networkDiagnosticMessage = "Tráfego encerrado. Coletando a fase de recuperação…";
                RenderActiveSection();
                recovery = await NetworkDiagnosticsCollector.CollectLoadPhaseAsync(adapterDescription, diagnosticCts.Token);
            }

            _networkLoadDiagnosticReport = new NetworkLoadDiagnosticReport(startedAt, idle, loaded, recovery);
            _networkDiagnosticMessage = recovery is null
                ? "Fases sem carga e durante carga concluídas; a coleta após parar o tráfego foi pulada."
                : "Comparação antes, durante e depois concluída. O tráfego foi controlado por você.";
            AppendLog("[Rede] Comparação de latência antes/durante/depois concluída com amostras ICMP; o aplicativo não gerou tráfego de arquivos.");
        }
        catch (OperationCanceledException) when (diagnosticCts.IsCancellationRequested)
        {
            _networkDiagnosticMessage = "Comparação cancelada pelo usuário. Nenhuma transferência de arquivos foi iniciada pelo My Tali.";
            AppendLog("[Rede] Comparação de latência cancelada pelo usuário.");
        }
        catch (Exception ex)
        {
            _networkDiagnosticMessage = ex is InvalidOperationException
                ? ex.Message
                : "Não foi possível concluir a comparação. Confira a conexão e tente novamente.";
            AppendLog($"[Rede] Comparação não concluída ({ex.GetType().Name}).");
        }
        finally
        {
            _networkDiagnosticBusy = false;
            diagnosticCts.Dispose();
            if (ReferenceEquals(_networkDiagnosticCts, diagnosticCts)) _networkDiagnosticCts = null;
            if (!_windowClosing) RenderActiveSection();
        }
    }

    private static string FormatNetworkDiagnosticReport(NetworkDiagnosticReport report)
    {
        static string FormatProbe(NetworkProbeMetrics metrics) =>
            $"{metrics.Replies}/{metrics.Attempts} respostas · média {FormatLatency(metrics.AverageMs)} ms · variação {FormatLatency(metrics.JitterMs)} ms · perda {FormatOptionalPercent(metrics.PacketLossPercent)}" +
            (metrics.Replies == 0 ? string.Empty : $" · mínimo {FormatLatency(metrics.MinimumMs)} ms · máximo {FormatLatency(metrics.MaximumMs)} ms");

        return $"Concluído em {report.StartedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm:ss}.\n" +
               $"Roteador (rede local): {FormatProbe(report.Gateway)}\n" +
               $"Destino público 1.1.1.1 (rota externa): {FormatProbe(report.PublicEndpoint)}\n" +
               $"DNS do Windows para www.microsoft.com: {report.DnsResult}" +
               (report.DnsResolutionMs.HasValue ? $" · {FormatLatency(report.DnsResolutionMs)} ms" : string.Empty) +
               "\n\nMetodologia: cinco tentativas ICMP por destino; a variação é a média da diferença absoluta entre respostas consecutivas recebidas. A resolução DNS usa o resolvedor configurado no Windows. ICMP pode ser bloqueado por roteadores, provedores ou destinos; perda ICMP não prova perda em jogos ou aplicativos.";
    }

    private static string FormatNetworkLoadDiagnosticReport(NetworkLoadDiagnosticReport report)
    {
        static string FormatMetrics(NetworkProbeMetrics metrics, NetworkProbeMetrics baseline) =>
            $"{metrics.Replies}/{metrics.Attempts} respostas · média {FormatLatency(metrics.AverageMs)} ms · variação {FormatLatency(metrics.JitterMs)} ms · perda {FormatOptionalPercent(metrics.PacketLossPercent)} · delta da linha de base {FormatSignedLatency(NetworkDiagnosticMetrics.CalculateLatencyDeltaMs(baseline, metrics))} ms";
        static string FormatPhase(string name, NetworkLoadPhaseMetrics phase, NetworkLoadPhaseMetrics baseline) =>
            $"{name} ({phase.CapturedAtUtc.ToLocalTime():HH:mm:ss})\nRoteador: {FormatMetrics(phase.Gateway, baseline.Gateway)}\nDestino externo 1.1.1.1: {FormatMetrics(phase.PublicEndpoint, baseline.PublicEndpoint)}";

        return $"Início: {report.StartedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm:ss}. O My Tali não gerou tráfego de arquivos; o download/upload foi iniciado e interrompido por você.\n\n" +
               FormatPhase("Antes, sem carga intensa", report.Idle, report.Idle) + "\n\n" +
               FormatPhase("Durante o tráfego manual", report.Loaded, report.Idle) + "\n\n" +
               (report.Recovery is null
                   ? "Depois: não coletado; a fase de recuperação foi pulada."
                   : FormatPhase("Depois de parar o tráfego", report.Recovery, report.Idle)) +
               "\n\nMetodologia: oito amostras ICMP de 32 bytes para cada destino em cada fase. Delta é média da fase menos média da linha de base; valor positivo indica aumento observado. As fases ocorrem em momentos diferentes, o tráfego não é medido pelo aplicativo e pode variar. ICMP bloqueado não comprova perda em jogos, e uma amostra curta não identifica sozinha a causa da latência.";
    }

    private static string FormatSignedLatency(double? value) => value.HasValue
        ? (value.Value > 0 ? $"+{value.Value:0.##}" : value.Value.ToString("0.##"))
        : "indisponível";

    private void RenderHardwareTuning(SystemSnapshot snap)
    {
        AddSectionCard("GPU & Matriz Multi-Fabricante",
            string.Join("\n", snap.Gpus.Select(g =>
                $"• {g.Name} ({g.Vendor}) | Tipo: {(g.IsDiscrete ? "aparentemente dedicada" : "não classificada como dedicada")} | Driver: {g.DriverVersion}" +
                $"\n  Memória dedicada (capacidade DXGI): {FormatMemoryCapacity(g.DedicatedVideoMemoryBytes)} | Memória compartilhada (limite DXGI): {FormatMemoryCapacity(g.SharedSystemMemoryBytes)}" +
                $"\n  Assinatura informada pelo Windows: {(g.DriverIsSigned is bool signed ? signed ? $"Assinado · {g.DriverSigner ?? "signatário indisponível"}" : "Não assinado" : "Indisponível")}. Este dado não confirma sozinho certificação WHQL." +
                $"\n  Direct3D 12: Feature Level {g.Direct3D12FeatureLevel ?? "Indisponível"} · {g.Direct3D12Status}. O nível descreve funcionalidades suportadas, não desempenho." +
                $"\n  HAGS: {g.HagsState} | WDDM: {g.WddmVersion} | Resizable BAR: {g.RebarState}" +
                $"\n  Leitura DXGI: {g.DxgiStatus}")));
        AddAsyncActionButton("Exportar Backup de Drivers (pnputil /export-driver via Broker)",
            async () => await ExecuteBrokerOperationAsync(BrokerCommandType.ExportDriversPnputil));

        AddSectionCard($"Orientação para {GoalProfileLabel(_selectedGoalProfile)}",
            "O objetivo é escolhido no Assistente de otimização. Nenhuma configuração do Windows é aplicada automaticamente.");

        var plan = IntelligenceEngine.BuildGoalProfilePlan(snap, _selectedGoalProfile);
        AddExpandableSection($"Orientação: {GoalProfileLabel(_selectedGoalProfile)}",
            $"{plan.Objective}\n\n{plan.FrameCapAdvice}",
            $"Baixa latência: {plan.LowLatencyAdvice}\n\nSincronização: {plan.VrrAndVsyncAdvice}\n\nLimite: {plan.TradeoffWarning}");

        AddExpandableSection("Monitores e dispositivos conectados",
            $"Monitores: {snap.Monitors.Count} · dispositivos USB/HID: {snap.Peripherals.Count}",
            (snap.Monitors.Count == 0 ? "Nenhum monitor identificado." : string.Join("\n", snap.Monitors.Select((m, i) => $"• Tela {i + 1}: {m.Name} ({m.Manufacturer}) · {m.Resolution} · {m.ActiveHz?.ToString() ?? "indisponível"} Hz · HDR {m.HdrState} · VRR {m.VrrDeclared}"))) +
            "\n\nDispositivos USB/HID:\n" +
            string.Join("\n", snap.Peripherals.Take(12).Select(p => $"• {p.DeviceClass}: {p.FriendlyName} — {p.Status}")));

        AddSectionCard("Ajustes de energia USB",
            "O ajuste reversível de suspensão seletiva USB está reunido em Otimização → Internet, rede e USB. Esta tela mantém o inventário dos dispositivos conectados.");
    }

    private static string FormatMemoryCapacity(ulong? bytes) => bytes is null
        ? "Indisponível"
        : $"{bytes.Value / 1024d / 1024d / 1024d:0.0} GB";

    private void RenderFullCatalog(SystemSnapshot snap)
    {
        RenderCatalogActionCards(CatalogRepository.Evaluate(snap), "Catálogo completo");
    }

    private void RenderCatalogActionCards(IReadOnlyList<CatalogEvaluation> evaluations, string sectionTitle)
    {
        var ready = evaluations.Where(e =>
            BrokerDispatcher.GetCatalogActionReadiness(e) == CatalogActionReadiness.ReadyForTest).ToArray();
        var alreadyAtTarget = evaluations.Where(e =>
            BrokerDispatcher.GetCatalogActionReadiness(e) == CatalogActionReadiness.AlreadyAtTarget).ToArray();
        var notImplemented = evaluations.Where(e =>
            BrokerDispatcher.GetCatalogActionReadiness(e) == CatalogActionReadiness.NotImplementedInThisBuild).ToArray();
        var incompatible = evaluations.Where(e =>
            BrokerDispatcher.GetCatalogActionReadiness(e) == CatalogActionReadiness.IncompatibleWithThisPc).ToArray();

        AddSectionCard($"{sectionTitle}: liberados para revisão",
            $"{ready.Length} item(ns) têm compatibilidade e ação disponíveis. Ajustes mostram aplicação/reversão; diagnósticos executam somente leitura.");

        foreach (CatalogEvaluation evaluation in ready)
        {
            bool readOnlyDiagnostic = evaluation.Item.Id.Equals("NET-04", StringComparison.OrdinalIgnoreCase);
            string summary = readOnlyDiagnostic
                ? $"Consulta somente leitura. Estado disponível: {evaluation.CurrentStateText}. O My Tali não altera MTU."
                : $"{evaluation.Item.PlainSummary ?? evaluation.Item.Objective}\n" +
                    $"Estado: {evaluation.CurrentStateText} · risco {evaluation.Item.Risk}. {evaluation.Item.SideEffects}" +
                    (evaluation.Item.RequiresReboot ? " Será necessário reiniciar o Windows." : "") +
                    " Antes da aplicação real, o Broker verificará um ponto de restauração. Se o Windows recusar, o aviso de contingência aparece uma vez por sessão administrativa; ações elegíveis só continuam se você autorizar.";
            string details =
                $"Código: {evaluation.Item.Id} · categoria: {evaluation.Item.Category}\n" +
                $"Benefício esperado: {evaluation.Item.ExpectedBenefit}\n" +
                $"Risco: {evaluation.Item.Risk} · evidência funcional: {evaluation.Item.FuncEvidence} · evidência de ganho: {evaluation.Item.GainEvidence}\n" +
                $"Como desfazer: {evaluation.Item.RollbackMethod}";

            AddExpandableActionCard(evaluation.Item.Name, summary, details,
                readOnlyDiagnostic ? "Ver auditoria de MTU" : "Aplicar / Simular via Broker",
                async () =>
                {
                    if (readOnlyDiagnostic)
                    {
                        string report = _snapshot is null || _snapshot.NetworkAdapters.Count == 0
                            ? "Nenhuma interface de rede ativa foi coletada. Atualize o inventário e tente novamente."
                            : string.Join("\n", _snapshot.NetworkAdapters.Select(x => $"{x.Kind} · {x.AdapterName}: MTU {x.Mtu?.ToString() ?? "não consultado"} bytes")) +
                                "\n\nNenhuma configuração foi alterada. MTU depende do tipo de conexão e do caminho de rede; não use um valor genérico sem medir o caminho até o destino.";
                        AddSectionCard("Auditoria MTU concluída · somente leitura", report);
                        return;
                    }
                    await ExecuteBrokerOperationAsync(BrokerCommandType.ApplyCatalogItem, evaluation.Item.Id);
                });
        }

        if (alreadyAtTarget.Length > 0)
        {
            string details = string.Join("\n\n", alreadyAtTarget.Select(e =>
                $"{e.Item.Id} — {e.Item.Name}\nEstado consultado: {e.CurrentStateText}\nNenhuma alteração necessária: o estado já corresponde ao objetivo."));
            AddExpandableSection($"Já atendem ao objetivo ({alreadyAtTarget.Length})",
                "Nenhuma ação pode ser aplicada enquanto esses valores já estiverem no estado recomendado.", details);
        }

        if (notImplemented.Length > 0)
        {
            string details = string.Join("\n\n", notImplemented.Select(e =>
                $"{e.Item.Id} — {e.Item.Name}\nEstado: {e.CurrentStateText}\nCompatível com o hardware, mas bloqueado nesta versão porque aplicação e reversão ainda não estão verificadas."));
            AddExpandableSection($"Bloqueados nesta versão ({notImplemented.Length})",
                "A lista fica recolhida para evitar tentativas que o Broker recusará. O bloqueio permanece até a implementação e a reversão serem verificadas.", details);
        }

        if (incompatible.Length > 0)
        {
            string details = string.Join("\n\n", incompatible.Select(e =>
                $"{e.Item.Id} — {e.Item.Name}\nMotivo: {e.ReasonIfNot ?? "A compatibilidade não foi confirmada."}\nEstado: {e.CurrentStateText}"));
            AddExpandableSection($"Incompatíveis ou indisponíveis neste PC ({incompatible.Length})",
                "Estes ajustes não aparecem como aplicáveis ao hardware ou às informações consultadas.", details);
        }
    }

    private void RenderBlocksAndLegacy()
    {
        AddSectionCard("Ajustes bloqueados por segurança ou compatibilidade",
            "Não podem ser aplicados porque podem comprometer a proteção, a estabilidade ou a recuperação do Windows.");
        AddExpandableSection("Ver os motivos dos bloqueios",
            $"{CatalogRepository.BlockedUniversalTweaks.Count} ajustes universais bloqueados.",
            string.Join("\n\n", CatalogRepository.BlockedUniversalTweaks.Select(b =>
                $"{b.Id} — {b.Name} · risco {b.Risk}\n{b.ReasonBlocked}\nExceção: {b.ExceptionCondition}")));

        var repairDetails = new StackPanel();
        foreach (var repair in CatalogRepository.LegacyRepairs)
        {
            var item = new Border
            {
                Background = (Brush)FindResource("BgPanel"),
                BorderBrush = (Brush)FindResource("BorderSubtle"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 8)
            };
            var content = new StackPanel();
            content.Children.Add(new TextBlock
            {
                Text = $"[{repair.Id}] {repair.Name}", FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(new TextBlock
            {
                Text = repair.Note, Margin = new Thickness(0, 4, 0, 6),
                Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap
            });
            if (repair.HasAssistedRepair && BrokerDispatcher.IsLegacyRepairImplemented(repair.Id))
            {
                var action = new Button
                {
                    Content = "Revisar reparo", Style = (Style)FindResource("SecondaryBtn"),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                BindAsyncButton(action, $"Reparo {repair.Id}", async () =>
                    await ExecuteBrokerOperationAsync(BrokerCommandType.ApplyLegacyRepair, repair.Id));
                content.Children.Add(action);
            }
            else
            {
                content.Children.Add(new TextBlock
                {
                    Text = "Sem execução automática nesta versão.", FontSize = 11,
                    Foreground = (Brush)FindResource("TextMuted")
                });
            }
            item.Child = content;
            repairDetails.Children.Add(item);
        }
        AddExpandableSection("Reparos antigos e orientações",
            "Apenas ações com recuperação implementada podem ser iniciadas.", repairDetails);
    }

    private void RenderCleanup()
    {
        _quarantinePurgeButtons.Clear();
        AddHeader("Limpeza segura",
            "Revise os arquivos temporários e, se decidir, mova-os para a quarentena antes de apagar.");

        bool simulation = _modeLock.CurrentMode == OperationalMode.Simulacao;
        AddSectionCard("Modo desta tela", simulation
            ? "Simulação ligada: nenhuma pasta será alterada. Arquivos apenas simulados não entram na quarentena e não podem ser apagados. Para mover ou excluir arquivos, desligue Simulação e autorize o Broker."
            : "Aplicação real ligada: mover arquivos exige autorização do Windows. Depois, confira a lista abaixo; cada arquivo pode ser apagado separadamente após confirmação.");

        var wal = new WalQuarantineManager(_sysRoot);
        var reports = WindowsCollectors.ScanSafeCleanupTargets(wal);
        long totalBytes = reports.Sum(r => r.TotalBytes);

        AddSectionCard("Arquivos temporários encontrados",
            $"{reports.Sum(r => r.FileCount)} arquivo(s), cerca de {totalBytes / (1024.0 * 1024.0):0.0} MB. Liberar espaço não garante aumento de FPS.");

        if (reports.Count == 0)
            AddSectionCard("Nenhuma categoria permitida contém arquivos elegíveis.", "Todas as pastas seguras estão vazias ou indisponíveis.");
        else
            AddExpandableSection("Conferir categorias e locais",
                "Veja os tipos de arquivo que entram na prévia.",
                string.Join("\n", reports.Select(r => $"• {r.Category}: {r.FileCount} arquivo(s), {r.TotalBytes / 1024.0:0.0} KB · {r.Path}")));

        AddAsyncActionButton("Mover temporários para a quarentena", 
            async () => await ExecuteBrokerOperationAsync(BrokerCommandType.QuarantineSafePaths));

        AddSectionCard("Arquivos em quarentena", "Para liberar espaço, apague cada arquivo pelo botão abaixo. A confirmação mostra o item exato e a exclusão não pode ser desfeita.");
        AddAsyncActionButton(_quarantineLoading ? "Conferindo quarentena…" : "Atualizar lista da quarentena", LoadQuarantineInventoryAsync);

        RenderQuarantineSelectionActions();
        if (_quarantineLoading)
        {
            AddSectionCard("Consulta em andamento", "O My Tali está verificando os manifestos e a integridade dos arquivos. Nenhum item será alterado.");
            return;
        }

        if (_quarantineError is not null)
        {
            AddSectionCard("Não foi possível ler a quarentena", _quarantineError);
            return;
        }

        if (_quarantineItems.Count == 0)
        {
            AddSectionCard("Nenhum arquivo listado", simulation
                ? "Use “Atualizar lista da quarentena” para consultar itens reais já isolados. Uma movimentação feita em Simulação não cria arquivos na quarentena."
                : "Use “Atualizar lista da quarentena”. Se o Broker não puder confirmar local e integridade, o arquivo não será oferecido para exclusão.");
            return;
        }

        int verifiedQuarantineCount = _quarantineItems.Count(item => item.IntegrityVerified);
        var purgeAll = new Button
        {
            Content = $"Excluir todos os itens confirmados ({verifiedQuarantineCount})",
            Style = (Style)FindResource("SecondaryBtn"),
            Foreground = (Brush)FindResource("DangerBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 10),
            IsEnabled = verifiedQuarantineCount > 0 && !simulation,
            ToolTip = simulation
                ? "Desative Simulação para excluir os itens confirmados depois da confirmação do Broker."
                : verifiedQuarantineCount == 0
                    ? "Nenhum item passou na verificação; os itens serão preservados."
                    : "Exclui de uma vez apenas itens cuja origem e integridade foram conferidas. A ação é permanente."
        };
        BindAsyncButton(purgeAll, "Excluir todos da quarentena", async () =>
        {
            if (_modeLock.CurrentMode != OperationalMode.AplicacaoReal)
            {
                AppendLog("[Bloqueio] A exclusão conjunta está indisponível durante a simulação.");
                return;
            }
            await ExecuteBrokerOperationAsync(BrokerCommandType.PurgeQuarantineAll);
        });
        WorkspacePanel.Children.Add(purgeAll);
        AddSectionCard("Conferência da exclusão",
            $"A exclusão conjunta inclui {verifiedQuarantineCount} item(ns) íntegro(s). Arquivos sem origem ou integridade confirmadas serão preservados.");

        foreach (QuarantineFileSummary item in _quarantineItems)
        {
            var card = new Border
            {
                Background = (Brush)FindResource("BgPanel"),
                BorderBrush = (Brush)FindResource("BorderSubtle"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var content = new StackPanel();
            content.Children.Add(new TextBlock
            {
                Text = item.FileName,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                Foreground = (Brush)FindResource("TextPrimary"),
                TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(new TextBlock
            {
                Text = $"{MemoryMetrics.FormatBytes((ulong)Math.Max(0, item.Size))} · {item.Status}\nOrigem: {item.OriginalPath}\nSHA-256: {item.Sha256}",
                FontSize = 11,
                Foreground = (Brush)FindResource(item.IntegrityVerified ? "TextMuted" : "WarningBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 8)
            });
            var pick = new CheckBox { Content = "Selecionar para exclusão", IsEnabled = item.IntegrityVerified, IsChecked = _quarantineSelection.Contains(item.SessionId + ":" + item.ItemId), Foreground = (Brush)FindResource("TextPrimary") };
            pick.Checked += (_, _) => _quarantineSelection.Add(item.SessionId + ":" + item.ItemId);
            pick.Unchecked += (_, _) => _quarantineSelection.Remove(item.SessionId + ":" + item.ItemId);
            content.Children.Add(pick);
            var delete = new Button
            {
                Content = "Excluir definitivamente",
                Style = (Style)FindResource("SecondaryBtn"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Foreground = (Brush)FindResource("DangerBrush"),
                IsEnabled = item.IntegrityVerified && !simulation,
                ToolTip = !item.IntegrityVerified
                    ? "Bloqueado porque a integridade deste item não foi confirmada."
                    : simulation
                        ? "Desative Simulação para solicitar a exclusão protegida deste arquivo."
                        : "Apaga somente este arquivo depois de nova conferência e confirmação."
            };
            _quarantinePurgeButtons.Add((delete, item));
            BindAsyncButton(delete, $"Excluir {item.FileName}", async () =>
            {
                if (_modeLock.CurrentMode != OperationalMode.AplicacaoReal)
                {
                    AppendLog("[Bloqueio] A exclusão definitiva está indisponível durante a simulação.");
                    return;
                }
                await ExecuteBrokerOperationAsync(BrokerCommandType.PurgeQuarantine, item.ItemId, item.SessionId);
            });
            content.Children.Add(delete);
            card.Child = content;
            WorkspacePanel.Children.Add(card);
        }
    }

    private async Task LoadQuarantineInventoryAsync()
    {
        _quarantineLoading = true;
        _quarantineError = null;
        SetUiLocked(true, "Conferindo a quarentena com o Broker protegido…");
        RenderActiveSection();
        try
        {
            BrokerResponse response = await _broker.SendAsync(
                new BrokerRequest(BrokerCommandType.ListQuarantine, null, null, SimulationOnly: false),
                _lastPreflight, _snapshot);
            if (response.Success)
            {
                _quarantineItems = response.QuarantineItems ?? Array.Empty<QuarantineFileSummary>();
                _quarantineError = null;
                _quarantineInventoryChecked = true;
                AppendLog($"[Quarentena] Consulta somente leitura concluída: {_quarantineItems.Count} item(ns), sem alterações.");
            }
            else
            {
                _quarantineItems = Array.Empty<QuarantineFileSummary>();
                _quarantineError = response.Message;
                _quarantineInventoryChecked = true;
                AppendLog($"[Quarentena] Consulta não concluída: {response.Message}");
            }
        }
        catch (Exception ex)
        {
            _quarantineItems = Array.Empty<QuarantineFileSummary>();
            _quarantineError = $"A lista não pôde ser conferida ({ex.GetType().Name}). Nenhum arquivo foi alterado.";
            _quarantineInventoryChecked = true;
            AppendLog($"[Quarentena] Falha de leitura ({ex.GetType().Name}); nenhum arquivo foi alterado.");
        }
        finally
        {
            _quarantineLoading = false;
            SetUiLocked(false, "Consulta da quarentena concluída. Nenhum arquivo foi alterado.");
            RenderActiveSection();
        }
    }

    private async Task RefreshQuarantineInventoryWithActiveBrokerAsync()
    {
        if (!_broker.ElevatedSessionActive) return;
        try
        {
            BrokerResponse response = await _broker.SendAsync(
                new BrokerRequest(BrokerCommandType.ListQuarantine, null, null, SimulationOnly: false),
                _lastPreflight, _snapshot, allowLaunchUac: false);
            if (response.Success)
            {
                _quarantineItems = response.QuarantineItems ?? Array.Empty<QuarantineFileSummary>();
                _quarantineError = null;
                _quarantineInventoryChecked = true;
            }
            else
            {
                _quarantineError = response.Message;
                _quarantineInventoryChecked = true;
            }
        }
        catch (Exception ex)
        {
            _quarantineError = $"A ação terminou, mas a lista não pôde ser atualizada ({ex.GetType().Name}). Atualize-a manualmente.";
            _quarantineInventoryChecked = true;
        }
    }

    private void RenderDiagnosticsAndSecurityArea(SystemSnapshot snap)
    {
        AddHeader("Diagnóstico e segurança",
            "Confira a proteção do Windows, verifique arquivos do sistema ou consulte as opções de recuperação.");

        AddSubTabBar(new[]
        {
            ("health", "Proteção e integridade"),
            ("startup", "Inicialização & Serviços"),
            ("history", "Verificar diário técnico"),
            ("backups", "Cópias e reversão")
        }, _diagSubTab, selected => { _diagSubTab = selected; RenderActiveSection(); });

        if (_diagSubTab == "health")
        {
            string defenderState = !snap.Security.DefenderAvailable ? "indisponível" : snap.Security.DefenderActive ? "ativo" : "inativo ou em modo passivo";
            string threatState = !snap.Security.DefenderAvailable
                ? "não foi possível consultar"
                : snap.Security.ActiveThreatsCount == 0 ? "nenhuma ativa reportada" : $"{snap.Security.ActiveThreatsCount} ativa(s) reportada(s)";
            AddSectionCard("Proteção do Windows",
                $"Microsoft Defender: {defenderState}\n" +
                $"Proteção em tempo real: {(snap.Security.RealTimeProtection ? "ativada" : "desativada ou indisponível")} · ameaças: {threatState}\n" +
                $"Espaço livre na unidade do Windows: {(snap.SystemDriveFreeGB is double free ? $"{free:0.0} GB" : "indisponível")}");
            if (_lastHealthCheck is not null)
            {
                AddSectionCard("Resultado da última verificação do Windows",
                    $"DISM: {_lastHealthCheck.DimsStatus}\n" +
                    $"SFC: {_lastHealthCheck.SfcStatus}\n" +
                    $"Serviços essenciais: {_lastHealthCheck.ServicesSummary}\n" +
                    $"Espaço livre suficiente: {(_lastHealthCheck.FreeSpaceOk is bool freeSpaceOk ? (freeSpaceOk ? "sim" : "não") : "não verificado")} · " +
                    $"reinicialização pendente: {(_lastHealthCheck.PendingRebootDetected ? "sim" : "não detectada")}");
            }
            AddExpandableSection("Mais detalhes do sistema",
                "Integridade da memória, inicialização segura e última verificação de integridade.",
                $"Integridade da memória: {OptionalOnOff(snap.Security.HvciRunning)} · bloqueada pela configuração UEFI: {OptionalOnOff(snap.Security.HvciLocked)}\n" +
                $"Inicialização segura: {snap.Security.SecureBootState}\n" +
                (_lastHealthCheck is null
                    ? "Nenhuma verificação de integridade do Windows foi executada nesta sessão."
                    : $"Estado de proteção consultado: {_lastHealthCheck.SecurityCenterStatus} · reinicialização pendente: {_lastHealthCheck.PendingRebootDetected}\nDISM: {_lastHealthCheck.DimsStatus}\nSFC: {_lastHealthCheck.SfcStatus}\nServiços: {_lastHealthCheck.ServicesSummary}"));

            AddAsyncActionButton("Solicitar verificação rápida do Microsoft Defender", async () =>
            {
                var choice = MessageBox.Show(this,
                    "O Defender pode levar alguns minutos e pode colocar ameaças encontradas em quarentena. My Tali apenas solicita a verificação; o resultado final será acompanhado na Segurança do Windows.\n\nDeseja iniciar?",
                    "Verificação rápida do Defender", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (choice != MessageBoxResult.Yes)
                {
                    AppendLog("[Defender] Solicitação de verificação rápida cancelada pelo usuário.");
                    return;
                }

                SetUiLocked(true, "Solicitando verificação rápida ao Microsoft Defender…");
                try
                {
                    string outcome = await WindowsCollectors.RequestDefenderQuickScanAsync();
                    AppendLog($"[Defender] {outcome}");
                    _lastPreflight = await Task.Run(WindowsCollectors.RunPreflightCheck);
                    RenderActiveSection();
                }
                catch (Exception ex)
                {
                    AppendLog($"[Defender] Solicitação não confirmada: {ex.Message}");
                    AddSectionCard("Verificação não confirmada", "Nenhum resultado de verificação está disponível. Confira o estado do Microsoft Defender na Segurança do Windows.");
                }
                finally
                {
                    SetUiLocked(false);
                }
            });

            AddAsyncActionButton("Verificar arquivos do Windows (sem reparos)", async () =>
            {
                SetUiLocked(true, "Verificando o Windows em modo somente leitura…");
                try
                {
                    BrokerResponse check = await RequestSystemHealthCheckAsync();
                    if (!check.Success || check.HealthCheck is null || check.Preflight is null)
                    {
                        AppendLog($"[Saúde] {check.Message}");
                        AddSectionCard("Verificação não concluída", $"Nenhum reparo foi executado. {check.Message}");
                        return;
                    }

                    _lastHealthCheck = check.HealthCheck;
                    _lastPreflight = check.Preflight;
                    _integrityGate = WizardEngine.BuildIntegrityVerificationState(
                        check.HealthCheck.FreeSpaceOk,
                        check.HealthCheck.ServicesHealthy,
                        check.Preflight.Severity,
                        check.HealthCheck.DimsStatus,
                        check.HealthCheck.SfcStatus);
                    AppendLog($"[Saúde] Proteção do Windows={_lastHealthCheck.SecurityCenterStatus} | DISM={_lastHealthCheck.DimsStatus} | SFC={_lastHealthCheck.SfcStatus}");
                    RenderActiveSection();
                }
                catch (Exception ex)
                {
                    AppendLog($"[Erro] Verificação de integridade não concluída. Nada foi reparado. Detalhe: {ex.GetType().Name}");
                    AddSectionCard("Verificação não concluída", "Nenhum reparo foi executado. Tente novamente ou consulte o histórico para obter o detalhe técnico.");
                }
                finally
                {
                    SetUiLocked(false);
                }
            });

            AddAsyncActionButton("Executar reparo oficial do Windows (DISM e SFC)",
                async () => await ExecuteBrokerOperationAsync(BrokerCommandType.RepairSystemHealth));
        }
        else if (_diagSubTab == "startup")
        {
            AddSectionCard("Programas que iniciam com o Windows",
                "A lista reúne HKCU\\Run, atalhos da pasta Inicializar, serviços Win32 e tarefas agendadas de aplicativos identificáveis. Cada mudança exige confirmação e registro para reversão; componentes do Windows permanecem protegidos.");
            StartupEntry[] startupEntries = snap.StartupEntries.Concat(snap.StartupServices).Concat(snap.StartupScheduledTasks).ToArray();
            if (startupEntries.Length == 0)
            {
                AddSectionCard("Nenhuma entrada encontrada", "Não há entradas compatíveis nas fontes de inicialização consultadas.");
            }
            else
            {
                foreach (StartupEntry entry in startupEntries)
                {
                    bool supported = entry.CanManage &&
                        (entry.SourceType == StartupEntry.WindowsServiceSource ||
                         entry.SourceType == StartupEntry.ScheduledTaskSource ||
                         entry.SourceType == StartupEntry.UserStartupFolderSource ||
                         entry.SourceType == StartupEntry.RegistryRunSource && entry.Command is not null &&
                         (string.Equals(entry.RegistryValueKind, "String", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(entry.RegistryValueKind, "ExpandString", StringComparison.OrdinalIgnoreCase)));
                    string actionLabel = entry.CriticalProtected ? "Protegido pelo My Tali"
                        : !supported ? "Tipo de entrada não suportado"
                        : entry.SourceType == StartupEntry.WindowsServiceSource
                            ? entry.Enabled ? "Desativar próxima inicialização" : "Ativar como automático"
                        : entry.SourceType == StartupEntry.ScheduledTaskSource
                            ? entry.Enabled ? "Desativar execuções futuras" : "Ativar execuções futuras"
                        : entry.Enabled ? "Desativar na próxima entrada do Windows"
                        : "Restaurar inicialização";
                    AddSectionCardWithButton(entry.Name,
                        $"Estado: {(entry.Enabled ? "ativo" : "desativado")}. Escopo: {entry.Scope}. " +
                        (entry.CriticalProtected ? "Entrada de segurança protegida." :
                            supported ? entry.SourceType is StartupEntry.WindowsServiceSource or StartupEntry.ScheduledTaskSource
                                ? $"{entry.ServiceManagementNote} Reversão disponível no diário desta sessão."
                                : "O My Tali mantém uma cópia reversível antes da mudança."
                                : entry.ServiceManagementNote ?? "O item permanece visível, mas não pode ser editado com segurança nesta versão."),
                        actionLabel,
                        entry.CriticalProtected || !supported ? null : () => ChangeStartupEntryAsync(entry, !entry.Enabled));
                    string technicalDescription = entry.SourceType switch
                    {
                        StartupEntry.WindowsServiceSource => "Configuração lida do Service Control Manager e do Registro; a lista não executa o binário do serviço.",
                        StartupEntry.ScheduledTaskSource => "Tarefa lida do Agendador do Windows; o My Tali não executa a tarefa nem suas ações ao mostrar estes detalhes.",
                        StartupEntry.UserStartupFolderSource or StartupEntry.CommonStartupFolderSource =>
                            "Arquivo da pasta Inicializar; o My Tali não abre nem executa o conteúdo ao exibir estes detalhes.",
                        _ => "Comando e tipo do valor lidos do Registro; nenhum comando é executado por esta tela."
                    };
                    string technicalDetails = entry.SourceType switch
                    {
                        StartupEntry.WindowsServiceSource =>
                            $"Serviço: {entry.ServiceName ?? "Indisponível"}\nModo de inicialização: {entry.ServiceStartMode ?? "Indisponível"}\nEstado atual: {(entry.ServiceIsRunning is true ? "em execução" : entry.ServiceIsRunning is false ? "parado" : "indisponível")}\nConta: {entry.Publisher}\nExecutável: {entry.Command ?? "Indisponível"}\n{entry.ServiceManagementNote}",
                        StartupEntry.ScheduledTaskSource =>
                            $"Caminho: {entry.TaskPath ?? "Indisponível"}\nAutor informado: {entry.TaskAuthor ?? "Indisponível"}\nExecutável: {entry.TaskExecutablePath ?? "Indisponível"}\nIdentidade SHA-256: {entry.TaskIdentitySha256 ?? "Indisponível"}\n{entry.ServiceManagementNote}",
                        StartupEntry.UserStartupFolderSource or StartupEntry.CommonStartupFolderSource =>
                            $"Arquivo: {entry.FilePath ?? "Indisponível"}\nSHA-256: {entry.ContentSha256 ?? "Indisponível"}",
                        _ => $"Tipo: {entry.RegistryValueKind ?? "Indisponível"}\nComando original: {entry.Command ?? "Indisponível"}"
                    };
                    AddExpandableSection($"Detalhes técnicos — {entry.Name}", technicalDescription, technicalDetails);
                }
            }
        }
        else if (_diagSubTab == "history")
        {
            AddActionButton("Selecionar diário JSONL acessível", () =>
            {
                var dlg = new OpenFileDialog
                {
                    InitialDirectory = JournalFileDialogPolicy.ResolveInitialDirectory(
                        Path.Combine(_sysRoot, "sessions"),
                        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                        AppContext.BaseDirectory),
                    Filter = "Diários JSONL (*.jsonl)|*.jsonl|Todos (*.*)|*.*",
                    CheckFileExists = true,
                    Title = "Selecionar um diário JSONL acessível para verificar"
                };
                if (dlg.ShowDialog(this) != true) return;
                byte[]? key = null;
                try { key = DpapiKeyStore.LoadOrCreateKey(_sysRoot); } catch { }
                var res = JournalVerifier.VerifyFile(dlg.FileName, key, skipMacWhenKeyUnavailable: true);
                _lastJournalVerificationStatus = res.Valid
                    ? key is null
                        ? $"cadeia válida; HMAC não verificado; {res.IntentsCount} intenção(ões), {res.DoneCount} concluída(s)"
                        : $"HMAC válido; {res.IntentsCount} intenção(ões), {res.DoneCount} concluída(s), {res.OrphanIntents.Count} pendente(s)"
                    : $"não validado; {res.IntentsCount} intenção(ões), {res.DoneCount} concluída(s), {res.OrphanIntents.Count} pendente(s)";
                AppendLog($"[Diário] Válido={res.Valid} | Schema={res.Schema} | Intenções={res.IntentsCount} | Concluídas={res.DoneCount} | Órfãs={res.OrphanIntents.Count} {(res.ErrorMessage ?? "")}");
            });
        }
        else
        {
            AddSectionCardWithButton("Reversão da sessão atual",
                _lastSessionId is null
                    ? "Nenhuma sessão com identificador de reversão está disponível. A última sessão será lembrada após uma operação concluída; o Broker sempre verificará o diário e pedirá autorização antes de reverter."
                    : $"Última sessão lembrada: {_lastSessionId}. O Broker verificará o diário HMAC e o estado antes de pedir autorização para reverter.",
                "Solicitar reversão", _lastSessionId is null
                    ? null
                    : async () => await ExecuteBrokerOperationAsync(BrokerCommandType.RevertSession, null, _lastSessionId));
            if (_lastSessionId is not null)
            {
                AddSectionCard("Reversão individual",
                    "Carregue as operações do diário HMAC e escolha uma alteração reversível. O Broker confere o estado atual; se houve uma mudança posterior, bloqueia somente aquele item. Ações sem reversão verificada aparecem como indisponíveis.");
                AddAsyncActionButton("Carregar alterações da última sessão", LoadSessionOperationsAsync);
                _sessionOperationsPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
                WorkspacePanel.Children.Add(_sessionOperationsPanel);
            }
            else
            {
                _sessionOperationsPanel = null;
            }
            AddSectionCard("Itens em quarentena",
                "Confira os itens em Limpeza segura. A reversão da sessão tenta restaurar os arquivos ainda presentes e íntegros; a exclusão definitiva é individual, exige confirmação e não pode ser desfeita depois.");
            string manualPath = Path.Combine(AppContext.BaseDirectory, "MANUAL_DO_USUARIO.md");
            if (File.Exists(manualPath))
            {
                AddSectionCard("Manual do usuário",
                    "O guia completo abre em separado; o conteúdo não ocupa mais o final da tela de recuperação.");
                AddActionButton("Abrir manual do usuário", () =>
                    Process.Start(new ProcessStartInfo(manualPath) { UseShellExecute = true }));
            }
            else
            {
                AddSectionCard("Manual indisponível",
                    "O arquivo MANUAL_DO_USUARIO.md não foi incluído nesta instalação.");
            }
        }
    }

    private async Task ChangeStartupEntryAsync(StartupEntry entry, bool enabled)
    {
        if (entry.SourceType == StartupEntry.ScheduledTaskSource)
        {
            bool targetEnabled = !entry.Enabled;
            string targetLabel = targetEnabled ? "ativar" : "desativar";
            MessageBoxResult taskChoice = MessageBox.Show(this,
                $"Deseja {targetLabel} a tarefa agendada “{entry.Name}”?\n\n" +
                $"Caminho: {entry.TaskPath ?? "indisponível"}\nPrograma associado: {entry.TaskExecutablePath ?? "indisponível"}\n" +
                "Isso altera somente execuções futuras. Uma execução que já começou não será interrompida. " +
                "A tarefa e as ações do Windows são conferidas antes da mudança; o Broker tenta criar e confirmar um ponto de restauração. Se o Windows recusar, o aviso de contingência aparece uma vez por sessão administrativa; ações elegíveis só continuam se você autorizar. O estado é registrado para reversão no diário HMAC.",
                "My Tali — tarefa agendada", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (taskChoice != MessageBoxResult.Yes) return;
            await ExecuteBrokerOperationAsync(BrokerCommandType.ManageScheduledTask,
                entry.TaskPath, scheduledTaskEnabled: targetEnabled);
            return;
        }

        if (entry.SourceType == StartupEntry.WindowsServiceSource)
        {
            string targetMode = enabled ? "Automatic" : "Disabled";
            string targetLabel = enabled ? "automático" : "desativado";
            MessageBoxResult serviceChoice = MessageBox.Show(this,
                $"Alterar a inicialização de “{entry.Name}” para {targetLabel}?\n\n" +
                $"Modo atual: {entry.ServiceStartMode ?? "indisponível"}. Estado atual: {(entry.ServiceIsRunning is true ? "em execução" : entry.ServiceIsRunning is false ? "parado" : "indisponível")}.\n" +
                "A mudança não para nem inicia o serviço agora e afeta somente tentativas futuras de inicialização. Programas ou dispositivos que dependem dele podem deixar de funcionar. " +
                "O Broker exigirá autorização, tentará criar e confirmar um ponto de restauração e registrará o estado anterior no diário HMAC. Se o Windows recusar o ponto, haverá um aviso único por sessão administrativa para autorizar ou cancelar ações elegíveis sem essa proteção.",
                "My Tali — alterar serviço", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (serviceChoice != MessageBoxResult.Yes) return;

            await ExecuteBrokerOperationAsync(BrokerCommandType.ManageStartupService,
                entry.ServiceName, serviceStartMode: targetMode);
            return;
        }

        string action = enabled ? "restaurar" : "desativar";
        bool folderItem = entry.SourceType == StartupEntry.UserStartupFolderSource;
        string impact = enabled
            ? folderItem
                ? "O arquivo guardado será movido de volta para a pasta Inicializar desta conta. Se já existir outro arquivo no mesmo local, o My Tali bloqueará a restauração."
                : "O valor guardado será restaurado na inicialização do usuário atual. Se outro programa já criou um valor com esse nome, a restauração será bloqueada."
            : folderItem
                ? "O arquivo sairá da pasta Inicializar desta conta e será guardado para restauração. O My Tali confere o conteúdo por SHA-256 antes e depois da movimentação."
                : "A entrada deixará de iniciar automaticamente para esta conta. O My Tali guardará primeiro o comando e o tipo original para permitir a restauração.";
        MessageBoxResult choice = MessageBox.Show(this,
            $"Deseja {action} “{entry.Name}”?\n\n{impact}\n\nNenhuma tarefa agendada ou item compartilhado será alterado por esta ação.",
            "My Tali — inicialização do Windows", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (choice != MessageBoxResult.Yes) return;

        SetUiLocked(true, $"Tentando {action} a entrada de inicialização…");
        try
        {
            StartupChangeResult result = await Task.Run(() => new StartupEntryManager().SetEnabled(entry, enabled));
            AppendLog($"[Inicialização] {result.Message}");
            if (_snapshot is not null)
            {
                IReadOnlyList<StartupEntry> entries = await Task.Run(WindowsCollectors.CollectStartupEntries);
                _snapshot = _snapshot with { StartupEntries = entries };
            }
            if (!result.Success)
                MessageBox.Show(this, result.Message, "My Tali — nenhuma alteração confirmada", MessageBoxButton.OK, MessageBoxImage.Information);
            else
                TxtLockStatus.Text = result.Message;
        }
        catch (Exception ex)
        {
            AppendLog($"[Inicialização] Operação não confirmada ({ex.GetType().Name}).");
            MessageBox.Show(this, "Não foi possível confirmar a operação. Confira a lista antes de tentar novamente.",
                "My Tali — inicialização", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SetUiLocked(false);
            RenderActiveSection();
        }
    }

    private async Task LoadSessionOperationsAsync()
    {
        string? sessionId = _lastSessionId;
        if (sessionId is null)
        {
            AppendLog("[Reversão] Nenhuma sessão está disponível para consulta.");
            return;
        }

        string profile = _wizardGoal is WizardGoal.GamingCompetitivo or WizardGoal.BaixaLatencia
            ? "Competitivo"
            : "Essencial";
        SetUiLocked(true, "Lendo o diário HMAC da sessão; nenhuma alteração será feita…");
        try
        {
            var request = new BrokerRequest(BrokerCommandType.ListSessionOperations, null, sessionId,
                SimulationOnly: false, Profile: profile);
            BrokerResponse response = await _broker.SendAsync(request, _lastPreflight, _snapshot);
            if (!response.Success)
            {
                AppendLog($"[Reversão] {response.Message}");
                RenderSessionOperations(Array.Empty<SessionOperationSummary>());
                return;
            }

            RenderSessionOperations(response.SessionOperations ?? Array.Empty<SessionOperationSummary>());
            AppendLog($"[Reversão] {response.Message}");
        }
        catch (Exception ex)
        {
            AppendLog($"[Reversão] A consulta do diário não foi concluída ({ex.GetType().Name}); nenhuma alteração foi feita.");
        }
        finally
        {
            SetUiLocked(false, "Consulta de operações concluída; o modo continua sendo o indicado no cabeçalho.");
        }
    }

    private void RenderSessionOperations(IReadOnlyList<SessionOperationSummary> operations)
    {
        if (_sessionOperationsPanel is null) return;
        _sessionOperationsPanel.Children.Clear();
        if (operations.Count == 0)
        {
            _sessionOperationsPanel.Children.Add(new TextBlock
            {
                Text = "O diário não contém operações reversíveis nesta sessão.",
                Foreground = (Brush)FindResource("TextMuted"),
                Margin = new Thickness(4, 0, 4, 10),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        foreach (SessionOperationSummary operation in operations)
        {
            var row = new Border
            {
                Background = (Brush)FindResource("BgPanel"),
                BorderBrush = (Brush)FindResource("BorderSubtle"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var layout = new DockPanel();
            var action = new Button
            {
                Content = operation.CanRevert ? "Reverter esta alteração" : operation.Status,
                IsEnabled = operation.CanRevert,
                Style = (Style)FindResource("SecondaryBtn"),
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = operation.BlockReason
            };
            DockPanel.SetDock(action, Dock.Right);
            layout.Children.Add(action);
            var description = new TextBlock
            {
                Text = $"{operation.Title}\nEstado: {operation.Status}{(operation.BlockReason is null || operation.CanRevert ? string.Empty : $"\n{operation.BlockReason}")}",
                Foreground = (Brush)FindResource("TextPrimary"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            layout.Children.Add(description);
            row.Child = layout;
            _sessionOperationsPanel.Children.Add(row);

            if (operation.CanRevert)
            {
                action.Click += async (_, _) =>
                {
                    action.IsEnabled = false;
                    string? currentSession = _lastSessionId;
                    if (currentSession is not null && await ExecuteBrokerOperationAsync(
                        BrokerCommandType.RevertOperation, null, currentSession, operation.OperationId))
                        await LoadSessionOperationsAsync();
                    else
                        action.IsEnabled = true;
                };
            }
        }
    }

    private void RenderPerformanceLabArea(SystemSnapshot snap)
    {
        AddHeader("Laboratório de desempenho",
            _labSubTab == "cpu-benchmark"
                ? "Benchmark local de path tracing monocromático, original e cancelável."
                : _labSubTab == "stability"
                ? "Teste CPU/RAM cancelável, com leitura térmica obrigatória e reserva de memória para o Windows."
                : _labSubTab == "gpu-stress"
                ? "Teste Direct3D 11 cancelável, com proteção térmica obrigatória e carga controlada."
                : _labSubTab == "sensors"
                ? "Consulte leituras reais do hardware em segundo plano enquanto esta tela estiver aberta."
                : _labSubTab == "disk-benchmark"
                ? "Medição local, temporária e cancelável de leitura e escrita do armazenamento."
                : _labSubTab == "advanced"
                ? "Acesse ferramentas adicionais de medição e a sobreposição."
                : "Compare capturas reais do PresentMon. Use pelo menos cinco medições válidas em cada grupo para avaliar a variação.");

        string selectedLabTab = _labSubTab is "cpu-benchmark" or "overlay" or "disk-benchmark" ? "advanced" : _labSubTab;
        AddSubTabBar(new[]
        {
            ("perflab", "Comparar A/B"),
            ("sensors", "Sensores"),
            ("stability", "Teste CPU/RAM"),
            ("gpu-stress", "Estresse GPU"),
            ("advanced", "Mais ferramentas")
        }, selectedLabTab, selected =>
        {
            if (_stabilityTestRunning && selected != "stability")
                _stabilityTestCts?.Cancel();
            if (_cpuPathBenchmarkRunning && selected != "cpu-benchmark")
                _cpuPathBenchmarkCts?.Cancel();
            if (_diskBenchmarkRunning && selected != "disk-benchmark")
                _diskBenchmarkCts?.Cancel();
            _labSubTab = selected;
            RenderActiveSection();
        });

        if (_labSubTab == "stability")
        {
            RenderStabilityTestArea();
        }
        else if (_labSubTab == "gpu-stress")
        {
            RenderGpuStressArea();
        }
        else if (_labSubTab == "cpu-benchmark")
        {
            AddActionButton("← Voltar para Mais ferramentas", () => OpenPerformanceTool("advanced"));
            RenderCpuPathTracingBenchmarkArea(snap);
        }
        else if (_labSubTab == "disk-benchmark")
        {
            AddActionButton("← Voltar para Mais ferramentas", () => OpenPerformanceTool("advanced"));
            RenderDiskBenchmarkArea();
        }
        else if (_labSubTab == "sensors")
        {
            RenderHardwareSensorsArea();
        }
        else if (_labSubTab == "perflab")
        {
            RenderPresentMonCaptureControls();
            AddActionButton("Importar capturas anteriores", () => ImportPresentMonCsv(_baselineRuns, "Antes"));
            AddActionButton("Importar capturas posteriores", () => ImportPresentMonCsv(_candidateRuns, "Depois"));
            var confirmConditions = new CheckBox
            {
                Content = "As duas séries foram capturadas nas mesmas condições.",
                IsChecked = _manualBenchmarkConditionConfirmed,
                Foreground = (Brush)FindResource("TextPrimary"),
                Margin = new Thickness(0, 0, 0, 8),
                ToolTip = "Confira jogo, cena, resolução, API gráfica, driver e configurações. O arquivo não confirma todos esses dados."
            };
            confirmConditions.Checked += (_, _) => _manualBenchmarkConditionConfirmed = true;
            confirmConditions.Unchecked += (_, _) => _manualBenchmarkConditionConfirmed = false;
            WorkspacePanel.Children.Add(confirmConditions);
            AddActionButton("Comparar as duas séries", () =>
            {
                _lastComparison = StatisticalComparator.Compare(
                    _baselineRuns, _candidateRuns, null, null,
                    "Antes", "Depois",
                    manualConditionConfirmation: _manualBenchmarkConditionConfirmed);
                AppendLog($"[PerfLab] Veredito: {_lastComparison.OverallVerdict}");
                RenderActiveSection();
            });

            AddSectionCard("Medições importadas",
                $"Antes: {_baselineRuns.Count} · Depois: {_candidateRuns.Count}.\n" +
                (_lastComparison is null
                    ? "Importe pelo menos cinco capturas em cada grupo para avaliar a variação."
                    : ComparisonResultForPeople(_lastComparison)));
            AddExpandableSection("Como interpretar 1% low e 0,1% low",
                "Os valores vêm dos percentis de frametime; a cauda de 0,1% exige mais quadros para ficar estável.",
                "1% low = 1000 ÷ P99 do frametime; 0,1% low = 1000 ÷ P99,9. Os percentis usam interpolação linear sobre os tempos de quadro ordenados. São o inverso do frametime de cauda, não a média simples dos quadros mais lentos.\n\nCom menos de 10.000 quadros, a cauda de 0,1% representa menos de cerca de dez quadros e deve ser lida com cautela. Isso não invalida a captura, mas torna o indicador mais sensível a poucos quadros atípicos.");

            FrameRunStats? bottleneckSource = _candidateRuns.LastOrDefault() ?? _baselineRuns.LastOrDefault();
            BottleneckAssessment bottleneck = BottleneckAnalyzer.AnalyzePresentMon(bottleneckSource);
            AddExpandableSection("Indício preliminar de limitação",
                $"{bottleneck.Classification} · confiança {bottleneck.Confidence}" +
                (bottleneck.CpuBusyToFrameTimePercent is double cpuRatio ? $" · CPU Busy / quadro: {FormatOptionalPercent(cpuRatio)}" : string.Empty) +
                (bottleneck.GpuBusyToFrameTimePercent is double gpuRatio ? $" · GPU Busy / quadro: {FormatOptionalPercent(gpuRatio)}" : string.Empty) +
                (bottleneck.PotentialFrameRateCapFps is double frameCap ? $" · cadência compatível com limite de ~{frameCap:0} FPS" : string.Empty),
                $"Evidência: {bottleneck.Evidence}\n\nPróximo passo: {bottleneck.Recommendation}\n\nLimite: {bottleneck.Limitation}");
            if (_lastComparison is not null)
                AddExpandableSection("Detalhes da comparação",
                    "Métricas, intervalo de confiança, avisos e motivos de bloqueio.",
                    FormatComparisonSummary(_lastComparison));

            var storedRuns = _unassignedPerformanceRuns.Concat(_baselineRuns).Concat(_candidateRuns)
                .OrderByDescending(x => x.CapturedAtUtc).Take(15).ToArray();
            string historyText = storedRuns.Length == 0
                ? "Ainda não há medições PresentMon salvas neste computador."
                : string.Join("\n", storedRuns.Select(x =>
                    $"• {x.CapturedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm} · {x.GroupName ?? "Medição anterior"} · {x.ProcessName ?? "processo não identificado"} · {x.AvgFps:0.##} FPS · 1% low {x.OnePercentLowFps:0.##} · 0,1% low {x.PointOnePercentLowFps:0.##}{(x.FrameCount < 10_000 ? " (cauda curta; cautela)" : string.Empty)} · P95 {x.P95FrameMs:0.###} ms · {x.DurationSec:0.##} s"));
            AddExpandableSection("Histórico local de desempenho",
                _performanceHistoryError ?? (storedRuns.Length == 0 ? "Nenhuma captura foi salva ainda." : $"Últimas {storedRuns.Length} capturas salvas neste computador."),
                historyText);
            AddActionButton("Exportar medições PresentMon", () => ExportPerformanceHistory());

            var layers = LatencyLayersAnalyzer.BuildFiveLayerProfile(snap, _candidateRuns.LastOrDefault() ?? _baselineRuns.LastOrDefault());
            AddExpandableSection("O que as capturas não medem",
                "PresentMon informa quadros e tempos de apresentação; não mede latência física do mouse até a tela.",
                string.Join("\n", layers.Select(l => $"• {l.LayerName} [{l.Provenance}]: {l.MeasuredOrEstimate} ({l.Responsibility})")));
        }
        else if (_labSubTab == "overlay")
        {
            AddActionButton("← Voltar para Mais ferramentas", () => OpenPerformanceTool("advanced"));
            RenderGameOverlayControls();
        }
        else if (_labSubTab == "advanced")
        {
            RenderPerformanceAdvancedTools();
        }
        else
        {
            AddSectionCard("Área do Laboratório",
                "Escolha uma das ferramentas disponíveis nesta página.");
        }
    }

    private void RenderPerformanceAdvancedTools()
    {
        AddSectionCard("Ferramentas avançadas", "Medições locais e sobreposição. Cada ensaio é iniciado manualmente.");
        var options = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        options.Children.Add(CreateQuickCard("01", "Benchmark de CPU", "Ensaio experimental, sem nota comparável", () => OpenPerformanceTool("cpu-benchmark")));
        options.Children.Add(CreateQuickCard("02", "Sobreposição", "Métricas por cima de jogos em janela", () => OpenPerformanceTool("overlay")));
        options.Children.Add(CreateQuickCard("03", "Armazenamento", "Leitura e escrita temporárias; resultado inconclusivo se variar muito", () => OpenPerformanceTool("disk-benchmark")));
        WorkspacePanel.Children.Add(options);
    }

    private void RenderDiskBenchmarkArea()
    {
        AddSectionCard("Benchmark local de armazenamento",
            "O ensaio grava e lê um arquivo temporário de 64 MiB na pasta escolhida, com leitura e escrita sem buffer e alinhadas. Faz uma passagem de aquecimento descartada e três medições; o arquivo é removido ao final ou ao cancelar. Pode gerar atividade e deixar o disco mais ocupado durante alguns minutos. Não mede FPS nem prevê a velocidade de todos os aplicativos.");
        AddExpandableSection("Como os valores são calculados",
            "Leitura e escrita sequenciais em blocos de 1 MiB e acessos aleatórios de 4 KiB.",
            "O My Tali mostra a mediana das três passagens válidas, a dispersão MAD e a faixa mediana ± MAD. Se a MAD superar 20% da mediana, o resultado é marcado como inconclusivo. Os acessos aleatórios são síncronos e não equivalem a uma carga de aplicativo específica.");

        _diskBenchmarkStartButton = new Button
        {
            Content = _diskBenchmarkRunning ? "Benchmark em andamento…" : "Escolher pasta e iniciar",
            Style = (Style)FindResource("PrimaryBtn"),
            Margin = new Thickness(0, 0, 8, 8),
            IsEnabled = !_diskBenchmarkRunning
        };
        _diskBenchmarkCancelButton = new Button
        {
            Content = "Cancelar",
            Style = (Style)FindResource("SecondaryBtn"),
            Margin = new Thickness(0, 0, 8, 8),
            IsEnabled = _diskBenchmarkRunning
        };
        _diskBenchmarkStartButton.Click += async (_, _) => await StartDiskBenchmarkAsync();
        _diskBenchmarkCancelButton.Click += (_, _) => _diskBenchmarkCts?.Cancel();
        var actions = new WrapPanel();
        actions.Children.Add(_diskBenchmarkStartButton);
        actions.Children.Add(_diskBenchmarkCancelButton);
        WorkspacePanel.Children.Add(actions);
        _diskBenchmarkStatusText = new TextBlock
        {
            Text = _diskBenchmarkRunning ? "Preparando medição…" : "Nenhuma medição foi executada.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("TextPrimary"),
            Margin = new Thickness(0, 4, 0, 10)
        };
        WorkspacePanel.Children.Add(_diskBenchmarkStatusText);
    }

    private async Task StartDiskBenchmarkAsync()
    {
        if (_diskBenchmarkRunning) return;
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "Escolha uma pasta em um disco local fixo. O My Tali cria somente um arquivo temporário descartável.",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath)) return;

        MessageBoxResult confirmation = MessageBox.Show(this,
            $"O My Tali fará uma passagem de aquecimento e três medições usando um arquivo temporário de 64 MiB em:\n\n{dialog.SelectedPath}\n\nO teste grava e lê dados com acesso direto e pode gerar uso, ruído e aquecimento temporários. O arquivo exclusivo será removido ao terminar ou cancelar. Iniciar?",
            "My Tali — confirmar benchmark de disco", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes) return;

        _diskBenchmarkCts?.Dispose();
        _diskBenchmarkCts = new CancellationTokenSource();
        CancellationToken token = _diskBenchmarkCts.Token;
        _diskBenchmarkRunning = true;
        if (_diskBenchmarkStartButton is not null) _diskBenchmarkStartButton.IsEnabled = false;
        if (_diskBenchmarkCancelButton is not null) _diskBenchmarkCancelButton.IsEnabled = true;
        if (_diskBenchmarkStatusText is not null) _diskBenchmarkStatusText.Text = "Preparando arquivo temporário…";
        AppendLog("[Desempenho] Benchmark de armazenamento iniciado após confirmação; arquivo temporário local.");

        try
        {
            var progress = new Progress<string>(message =>
            {
                if (_diskBenchmarkStatusText is { IsLoaded: true } status) status.Text = message;
            });
            DiskBenchmarkResult result = await Task.Run(
                () => new WindowsDiskBenchmarkService().Run(dialog.SelectedPath, progress, token), token);
            string report = FormatDiskBenchmarkResult(result);
            if (_diskBenchmarkStatusText is not null) _diskBenchmarkStatusText.Text = report;
            AppendLog("[Desempenho] Benchmark de armazenamento concluído; arquivo temporário fechado e removido.");
        }
        catch (OperationCanceledException)
        {
            if (_diskBenchmarkStatusText is not null) _diskBenchmarkStatusText.Text = "Benchmark cancelado. O arquivo temporário será removido ao fechar.";
            AppendLog("[Desempenho] Benchmark de armazenamento cancelado pelo usuário.");
        }
        catch (Exception ex)
        {
            string message = $"Benchmark não concluído ({ex.GetType().Name}). Nenhuma pasta existente foi alterada.";
            if (_diskBenchmarkStatusText is not null) _diskBenchmarkStatusText.Text = message;
            AppendLog($"[Desempenho] {message}");
        }
        finally
        {
            _diskBenchmarkRunning = false;
            _diskBenchmarkCts?.Dispose();
            _diskBenchmarkCts = null;
            if (_diskBenchmarkStartButton is not null) _diskBenchmarkStartButton.IsEnabled = true;
            if (_diskBenchmarkCancelButton is not null) _diskBenchmarkCancelButton.IsEnabled = false;
        }
    }

    private static string FormatDiskBenchmarkResult(DiskBenchmarkResult result)
    {
        static string Format(DiskBenchmarkMetric metric) =>
            $"{(metric.Inconclusive ? "Inconclusivo" : "Mediana")} {metric.Median:N1} {metric.Unit} · MAD {metric.Mad:N1} · faixa {metric.LowerDispersionBound:N1}–{metric.UpperDispersionBound:N1} {metric.Unit}";
        return $"Volume: {result.VolumeName} · {result.FileSystem}\n" +
               $"Sequencial — gravação: {Format(result.SequentialWrite)}\n" +
               $"Sequencial — leitura: {Format(result.SequentialRead)}\n" +
               $"Aleatório 4 KiB — gravação: {Format(result.RandomWrite)}\n" +
               $"Aleatório 4 KiB — leitura: {Format(result.RandomRead)}\n\n" +
               result.Methodology;
    }

    private void OpenPerformanceTool(string tool)
    {
        _labSubTab = tool;
        RenderActiveSection();
    }

    private void RenderCpuPathTracingBenchmarkArea(SystemSnapshot snap)
    {
        AddSectionCard("Benchmark de CPU por path tracing",
            "O My Tali renderiza uma cena original em tons de cinza com iluminação global, sombras, metal e vidro. O teste usa a CPU e pode elevar uso, temperatura, ruído e consumo; feche tarefas pesadas antes de começar. Ele não altera configurações do Windows e pode ser cancelado.");
        AddExpandableSection("Metodologia",
            $"Cena fixa · {BenchRenderer.ReferenceWidth} × {BenchRenderer.ReferenceHeight} · {BenchRenderer.ReferenceSamplesPerPixel:N0} amostras por pixel · blocos de {BenchRenderer.ReferenceTileSize} pixels",
            $"O trabalho é distribuído do centro para as bordas. A semente é determinística por pixel/amostra. A pontuação é amostras processadas por segundo ÷ 10.000; não é FPS, nota de jogo nem comparação direta com outro renderizador. Versão: {BenchRenderer.Version}. Uma passada processa {((long)BenchRenderer.ReferenceWidth * BenchRenderer.ReferenceHeight * BenchRenderer.ReferenceSamplesPerPixel):N0} amostras; dependendo da CPU, pode demorar bastante.");

        var selectors = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var modePicker = new ComboBox { Width = 230, Margin = new Thickness(0, 0, 8, 8) };
        modePicker.Items.Add(new ComboBoxItem { Content = "Single-core · 1 thread", Tag = CpuPathTracingMode.SingleCore });
        int logicalProcessors = Math.Max(1, Math.Min(snap.Cpu.Threads, Environment.ProcessorCount));
        modePicker.Items.Add(new ComboBoxItem
        {
            Content = $"Multi-core · {logicalProcessors} threads",
            Tag = CpuPathTracingMode.MultiCore,
            IsEnabled = logicalProcessors > 1
        });
        modePicker.SelectedIndex = logicalProcessors > 1 ? 1 : 0;
        modePicker.ToolTip = "Multi-core utiliza os processadores lógicos disponíveis nesta sessão.";
        selectors.Children.Add(modePicker);

        var runKindPicker = new ComboBox { Width = 250, Margin = new Thickness(0, 0, 8, 8) };
        runKindPicker.Items.Add(new ComboBoxItem { Content = "Uma passada completa", Tag = CpuPathTracingRunKind.SinglePass });
        runKindPicker.Items.Add(new ComboBoxItem { Content = "Sustentado · 10 minutos", Tag = CpuPathTracingRunKind.Sustained });
        runKindPicker.SelectedIndex = 0;
        runKindPicker.ToolTip = "O teste sustentado dura pelo menos 10 minutos e pode ser cancelado.";
        selectors.Children.Add(runKindPicker);
        WorkspacePanel.Children.Add(selectors);

        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        _cpuPathBenchmarkStartButton = new Button
        {
            Content = _cpuPathBenchmarkRunning ? "Benchmark em execução…" : "Iniciar benchmark",
            Style = (Style)FindResource("PrimaryBtn"),
            IsEnabled = !_cpuPathBenchmarkRunning,
            Margin = new Thickness(0, 0, 8, 8)
        };
        _cpuPathBenchmarkStartButton.Click += async (_, _) => await StartCpuPathTracingBenchmarkAsync(snap, modePicker, runKindPicker);
        actions.Children.Add(_cpuPathBenchmarkStartButton);
        _cpuPathBenchmarkCancelButton = new Button
        {
            Content = "Cancelar benchmark",
            Style = (Style)FindResource("SecondaryBtn"),
            IsEnabled = _cpuPathBenchmarkRunning,
            Margin = new Thickness(0, 0, 8, 8)
        };
        _cpuPathBenchmarkCancelButton.Click += (_, _) =>
        {
            _cpuPathBenchmarkStatusText?.SetCurrentValue(TextBlock.TextProperty, "Cancelando… aguarde a thread de renderização encerrar com segurança.");
            _cpuPathBenchmarkCts?.Cancel();
        };
        actions.Children.Add(_cpuPathBenchmarkCancelButton);
        WorkspacePanel.Children.Add(actions);

        _cpuPathBenchmarkStatusText = new TextBlock
        {
            Text = _cpuPathBenchmarkRunning
                ? "Preparando a cena…"
                : _latestCpuPathBenchmark is CpuPathTracingResult last
                    ? CpuPathTracingResultSummary(last)
                    : _cpuPathBenchmarkHistoryError ?? "Nenhum benchmark path tracing executado nesta sessão.",
            Foreground = (Brush)FindResource("TextPrimary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        WorkspacePanel.Children.Add(_cpuPathBenchmarkStatusText);

        if (_latestCpuPathBenchmark is CpuPathTracingResult previewResult && previewResult.SamplesProcessed > 0)
        {
            var preview = new Image
            {
                Width = 640,
                Height = 360,
                Stretch = System.Windows.Media.Stretch.Uniform,
                Source = CreateCpuPathTracingPreview(previewResult),
                ToolTip = "Prévia monocromática produzida pelo próprio renderizador My Tali."
            };
            var previewBorder = new Border
            {
                Background = (Brush)FindResource("BgPanel"),
                BorderBrush = (Brush)FindResource("BorderSubtle"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 10),
                Child = preview
            };
            WorkspacePanel.Children.Add(previewBorder);
        }

        var recentHistory = _cpuPathBenchmarkHistory.TakeLast(10).Reverse().ToArray();
        AddExpandableSection("Histórico local do renderizador",
            _cpuPathBenchmarkHistoryError ?? (recentHistory.Length == 0 ? "Nenhum resultado salvo." : $"{_cpuPathBenchmarkHistory.Count} resultado(s) local(is); exibindo os 10 mais recentes."),
            recentHistory.Length == 0
                ? "Os resultados completos somente são salvos quando a passada ou os 10 minutos terminam sem cancelamento."
                : string.Join("\n", recentHistory.Select(entry =>
                    $"• {entry.CapturedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm} · {entry.Mode} · {entry.ActiveThreads} thread(s) · {entry.SamplesPerSecond:N0} amostras/s · pontuação {entry.Score:0.###} · {entry.DurationSeconds:0.0} s · {entry.ProcessorName}")));
        AddActionButton("Exportar histórico do path tracer (JSON)", ExportCpuPathTracingHistory);
    }

    private async Task StartCpuPathTracingBenchmarkAsync(SystemSnapshot snap, ComboBox modePicker, ComboBox runKindPicker)
    {
        if (_cpuPathBenchmarkRunning) return;
        if (modePicker.SelectedItem is not ComboBoxItem { Tag: CpuPathTracingMode mode } ||
            runKindPicker.SelectedItem is not ComboBoxItem { Tag: CpuPathTracingRunKind runKind })
        {
            MessageBox.Show(this, "Escolha um modo e uma duração válidos.", "Benchmark CPU", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        int availableThreads = Math.Max(1, Math.Min(snap.Cpu.Threads, Environment.ProcessorCount));
        if (mode == CpuPathTracingMode.MultiCore && availableThreads < 2)
        {
            MessageBox.Show(this, "O Windows informou apenas um processador lógico disponível. O modo multi-core não pode ser iniciado.",
                "Benchmark multi-core indisponível", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        TimeSpan? sustainedDuration = runKind == CpuPathTracingRunKind.Sustained
            ? TimeSpan.FromSeconds(BenchRenderer.MinimumSustainedSeconds)
            : null;
        var options = new CpuPathTracingOptions(mode, runKind,
            mode == CpuPathTracingMode.SingleCore ? 1 : availableThreads,
            SustainedDuration: sustainedDuration);
        try { BenchRenderer.Validate(options); }
        catch (ArgumentException ex)
        {
            MessageBox.Show(this, ex.Message, "Opções inválidas", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string modeText = mode == CpuPathTracingMode.SingleCore ? "uma thread" : $"{availableThreads} threads";
        string runText = runKind == CpuPathTracingRunKind.SinglePass
            ? $"uma passada completa ({((long)options.Width * options.Height * options.SamplesPerPixel):N0} amostras)"
            : "um teste sustentado de pelo menos 10 minutos";
        if (MessageBox.Show(this,
            $"O My Tali usará {modeText} para executar {runText}. Isso pode manter a CPU em carga alta, elevar temperatura, ruído e consumo e deixar outros programas mais lentos. O teste não altera o Windows e pode ser cancelado.\n\nIniciar?",
            "Confirmar benchmark de CPU", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        _cpuPathBenchmarkRunning = true;
        _cpuPathBenchmarkCts = new CancellationTokenSource();
        _latestCpuPathBenchmark = null;
        RenderActiveSection();
        _cpuPathBenchmarkStatusText?.SetCurrentValue(TextBlock.TextProperty, "Preparando renderizador…");
        var progress = new Progress<CpuPathTracingProgress>(sample =>
        {
            if (_cpuPathBenchmarkStatusText is not { IsLoaded: true } status) return;
            string duration = runKind == CpuPathTracingRunKind.Sustained
                ? $" · meta 600 s · decorrido {sample.ElapsedSeconds:0.0} s"
                : $" · decorrido {sample.ElapsedSeconds:0.0} s";
            status.Text = $"Passada {sample.Pass} · blocos {sample.TilesCompleted}/{sample.TilesPerPass} · " +
                $"{sample.SamplesProcessed:N0} amostras · {sample.SamplesPerSecond:N0} amostras/s{duration}";
        });

        try
        {
            CpuPathTracingResult result = await BenchRenderer.RenderAsync(options, progress, _cpuPathBenchmarkCts.Token);
            _latestCpuPathBenchmark = result;
            if (result.Completed && result.Score is double score)
            {
                _cpuPathBenchmarkHistoryError = null;
                var historyEntry = new CpuPathTracingHistoryEntry(result.CapturedAtUtc,
                    snap.Cpu.Name, snap.Cpu.Threads, result.Mode, result.RunKind, result.Width, result.Height,
                    result.SamplesPerPixel, result.ActiveThreads, result.SamplesProcessed,
                    result.DurationSeconds, result.SamplesPerSecond, score, result.RendererVersion);
                if (!CpuPathTracingHistoryStore.TryAppend(historyEntry, out _cpuPathBenchmarkHistoryError))
                    AppendLog($"[Benchmark CPU] Resultado calculado ({score:0.###}), mas o histórico não foi salvo.");
                else
                    AppendLog($"[Benchmark CPU] Concluído: {result.SamplesPerSecond:N0} amostras/s · pontuação {score:0.###} · {result.DurationSeconds:0.0} s.");
                CpuPathTracingHistoryStore.TryLoad(out _cpuPathBenchmarkHistory, out string? loadError);
                _cpuPathBenchmarkHistoryError ??= loadError;
            }
            else
            {
                string status = result.Cancelled
                    ? $"Benchmark cancelado depois de {result.SamplesProcessed:N0} amostras. Resultado parcial sem pontuação."
                    : "O benchmark não completou os critérios; não foi atribuída pontuação.";
                _cpuPathBenchmarkHistoryError = status;
                AppendLog($"[Benchmark CPU] {status}");
            }
        }
        catch (Exception ex)
        {
            _cpuPathBenchmarkHistoryError = $"O benchmark falhou ({ex.GetType().Name}). Nenhuma pontuação foi salva.";
            AppendLog($"[Benchmark CPU] Falha controlada ({ex.GetType().Name}); sem pontuação registrada.");
        }
        finally
        {
            _cpuPathBenchmarkRunning = false;
            _cpuPathBenchmarkCts.Dispose();
            _cpuPathBenchmarkCts = null;
            if (_activeSection == "perflab" && _labSubTab == "cpu-benchmark")
                RenderActiveSection();
        }
    }

    private static string CpuPathTracingResultSummary(CpuPathTracingResult result)
    {
        if (result.Completed && result.Score is double score)
            return $"Concluído · {result.Mode} · {result.ActiveThreads} thread(s) · {result.DurationSeconds:0.0} s · " +
                $"{result.SamplesPerSecond:N0} amostras/s · pontuação {score:0.###} (amostras/s ÷ 10.000).";
        return result.Cancelled
            ? $"Cancelado · {result.SamplesProcessed:N0} amostras processadas · sem pontuação válida."
            : result.StopReason ?? "Resultado ainda não concluído.";
    }

    private static BitmapSource CreateCpuPathTracingPreview(CpuPathTracingResult result)
    {
        var bitmap = new WriteableBitmap(result.Width, result.Height, 96, 96, PixelFormats.Gray8, null);
        bitmap.WritePixels(new Int32Rect(0, 0, result.Width, result.Height), result.GrayscalePreview,
            result.Width, 0);
        bitmap.Freeze();
        return bitmap;
    }

    private void ExportCpuPathTracingHistory()
    {
        if (_cpuPathBenchmarkHistory.Count == 0 && !CpuPathTracingHistoryStore.TryLoad(out _cpuPathBenchmarkHistory, out _cpuPathBenchmarkHistoryError))
        {
            MessageBox.Show(this, _cpuPathBenchmarkHistoryError ?? "O histórico não pôde ser carregado.",
                "Histórico indisponível", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_cpuPathBenchmarkHistory.Count == 0)
        {
            MessageBox.Show(this, "Ainda não há resultados concluídos para exportar.",
                "Histórico vazio", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "Exportar histórico local do path tracer",
            Filter = "JSON (*.json)|*.json",
            FileName = $"MyTali-pathtracer-{DateTime.Now:yyyyMMdd-HHmm}.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            string json = JsonSerializer.Serialize(_cpuPathBenchmarkHistory, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(dialog.FileName, json, new UTF8Encoding(false));
            AppendLog("[Benchmark CPU] Histórico JSON exportado localmente.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Não foi possível exportar o histórico ({ex.GetType().Name}).",
                "Falha na exportação", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RenderGameOverlayControls()
    {
        AddSectionCard("Sobreposição para janela sem borda",
            "Acompanhe CPU, RAM e sensores de GPU disponíveis. FPS e tempo entre apresentações são opcionais e usam o PresentMon selecionado, sem injeção no jogo. A sobreposição segue a janela, não captura mouse/teclado e não solicita elevação.");

        _overlayProcessPicker = new ComboBox
        {
            Width = 600,
            MaxDropDownHeight = 360,
            Margin = new Thickness(0, 0, 0, 4)
        };
        RefreshOverlayProcessPicker();
        WorkspacePanel.Children.Add(_overlayProcessPicker);

        var frameCaptureRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 6) };
        _overlayPresentMonEnabledCheckBox = new CheckBox
        {
            Content = "Mostrar FPS e frametime com o PresentMon (opcional)",
            IsChecked = false,
            Foreground = (Brush)FindResource("TextPrimary"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 8),
            ToolTip = "Inicia o PresentMon escolhido para ler apresentações do processo selecionado. A captura pode exigir acesso ETW do Windows."
        };
        frameCaptureRow.Children.Add(_overlayPresentMonEnabledCheckBox);
        var choosePresentMon = new Button
        {
            Content = "Selecionar PresentMon…",
            Style = (Style)FindResource("SecondaryBtn"),
            Margin = new Thickness(0, 0, 8, 8)
        };
        choosePresentMon.Click += (_, _) => SelectPresentMonExecutable();
        frameCaptureRow.Children.Add(choosePresentMon);
        WorkspacePanel.Children.Add(frameCaptureRow);

        var controls = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        var refresh = new Button
        {
            Content = "Atualizar programas abertos",
            Style = (Style)FindResource("SecondaryBtn"),
            Margin = new Thickness(0, 0, 8, 8)
        };
        refresh.Click += (_, _) => RefreshOverlayProcessPicker();
        controls.Children.Add(refresh);

        controls.Children.Add(new TextBlock
        {
            Text = "Opacidade",
            Foreground = (Brush)FindResource("TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 8, 8)
        });
        _overlayOpacitySlider = new Slider
        {
            Minimum = 0.35,
            Maximum = 1.0,
            Value = 0.88,
            Width = 150,
            TickFrequency = 0.05,
            IsSnapToTickEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 8),
            ToolTip = "Ajusta a opacidade do cartão da sobreposição."
        };
        _overlayOpacitySlider.ValueChanged += (_, args) =>
        {
            _gameOverlay?.SetOpacity(args.NewValue);
        };
        controls.Children.Add(_overlayOpacitySlider);

        controls.Children.Add(new TextBlock
        {
            Text = "Posição",
            Foreground = (Brush)FindResource("TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 8, 8)
        });
        _overlayPositionPicker = new ComboBox
        {
            Width = 190,
            Margin = new Thickness(0, 0, 12, 8),
            ToolTip = "Escolhe em qual canto da janela do jogo o cartão será posicionado."
        };
        _overlayPositionPicker.Items.Add(new ComboBoxItem { Content = "Superior esquerdo", Tag = OverlayAnchor.TopLeft });
        _overlayPositionPicker.Items.Add(new ComboBoxItem { Content = "Superior direito", Tag = OverlayAnchor.TopRight });
        _overlayPositionPicker.Items.Add(new ComboBoxItem { Content = "Inferior esquerdo", Tag = OverlayAnchor.BottomLeft });
        _overlayPositionPicker.Items.Add(new ComboBoxItem { Content = "Inferior direito", Tag = OverlayAnchor.BottomRight });
        _overlayPositionPicker.SelectedIndex = 0;
        controls.Children.Add(_overlayPositionPicker);

        var start = new Button
        {
            Content = "Iniciar sobreposição",
            Style = (Style)FindResource("PrimaryBtn"),
            Margin = new Thickness(0, 0, 8, 8)
        };
        start.Click += (_, _) => StartGameOverlay();
        controls.Children.Add(start);

        var stop = new Button
        {
            Content = "Parar sobreposição",
            Style = (Style)FindResource("SecondaryBtn"),
            Margin = new Thickness(0, 0, 8, 8)
        };
        stop.Click += (_, _) => StopGameOverlay();
        controls.Children.Add(stop);
        WorkspacePanel.Children.Add(controls);

        _overlayStatusText = new TextBlock
        {
            Text = _gameOverlay is null ? "Sobreposição parada." : "Sobreposição ativa; volte ao programa escolhido para exibi-la.",
            Foreground = (Brush)FindResource("TextMuted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        WorkspacePanel.Children.Add(_overlayStatusText);

        AddExpandableSection("Limites de compatibilidade",
            "Projetada para janelas e jogos sem borda em janela.",
            "O posicionamento segue os limites da janela selecionada, inclusive ao movê-la para outro monitor, usando coordenadas físicas do Windows. O modo de tela cheia exclusivo pode ocultar a sobreposição ou impedir sua apresentação; isto não é garantido para todos os jogos. O atalho global Ctrl+Shift+O pode estar ocupado por outro aplicativo; os botões desta página continuam disponíveis.");
    }

    private void RefreshOverlayProcessPicker()
    {
        if (_overlayProcessPicker is null) return;
        int? previousId = (_overlayProcessPicker.SelectedItem as ComboBoxItem)?.Tag is ValueTuple<int, string, long> previous
            ? previous.Item1 : null;
        _overlayProcessPicker.Items.Clear();
        var choices = new List<(int Id, string Name, string Title, long CreationTimeFileTimeUtc)>();
        foreach (Process process in Process.GetProcesses())
        {
            try
            {
                if (process.Id == Environment.ProcessId) continue;
                string name = process.ProcessName;
                if (name.Equals("System", StringComparison.OrdinalIgnoreCase) || name.Equals("Idle", StringComparison.OrdinalIgnoreCase)) continue;
                if (process.MainWindowHandle == IntPtr.Zero) continue;
                long creationTimeFileTimeUtc = process.StartTime.ToUniversalTime().ToFileTimeUtc();
                choices.Add((process.Id, name, process.MainWindowTitle, creationTimeFileTimeUtc));
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // A process can exit or become inaccessible while the list is refreshed.
            }
            finally { process.Dispose(); }
        }

        foreach (var choice in choices.OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase)
                     .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            string label = string.IsNullOrWhiteSpace(choice.Title)
                ? $"{choice.Name}.exe · PID {choice.Id}"
                : $"{choice.Title} ({choice.Name}.exe) · PID {choice.Id}";
            _overlayProcessPicker.Items.Add(new ComboBoxItem
            {
                Content = label,
                Tag = (choice.Id, choice.Name, choice.CreationTimeFileTimeUtc)
            });
        }
        _overlayProcessPicker.SelectedItem = _overlayProcessPicker.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => item.Tag is ValueTuple<int, string, long> value && value.Item1 == previousId)
            ?? _overlayProcessPicker.Items.OfType<ComboBoxItem>().FirstOrDefault();
        if (choices.Count == 0)
            _overlayProcessPicker.Items.Add(new ComboBoxItem
            {
                Content = "Nenhum programa com janela acessível; abra o jogo e atualize a lista.",
                IsEnabled = false
            });
    }

    private void StartGameOverlay()
    {
        if (_overlayProcessPicker?.SelectedItem is not ComboBoxItem selected ||
            selected.Tag is not ValueTuple<int, string, long> target)
        {
            MessageBox.Show(this, "Abra o jogo ou programa, atualize a lista e selecione sua janela.",
                "My Tali — sobreposição", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            using Process process = Process.GetProcessById(target.Item1);
            process.Refresh();
            if (process.MainWindowHandle == IntPtr.Zero ||
                !process.ProcessName.Equals(target.Item2, StringComparison.OrdinalIgnoreCase) ||
                process.StartTime.ToUniversalTime().ToFileTimeUtc() != target.Item3)
            {
                MessageBox.Show(this, "A janela selecionada mudou ou não está mais disponível. Atualize a lista e tente novamente.",
                    "My Tali — sobreposição", MessageBoxButton.OK, MessageBoxImage.Information);
                RefreshOverlayProcessPicker();
                return;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, "O programa selecionado foi fechado. Atualize a lista e tente novamente.",
                "My Tali — sobreposição", MessageBoxButton.OK, MessageBoxImage.Information);
            RefreshOverlayProcessPicker();
            return;
        }

        bool captureFrames = _overlayPresentMonEnabledCheckBox?.IsChecked == true;
        if (captureFrames && _presentMonCaptureRunning)
        {
            MessageBox.Show(this, "Finalize a captura PresentMon aberta no Laboratório antes de usar a captura ao vivo da sobreposição.",
                "My Tali — sobreposição", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        PresentMonLiveCaptureOptions? liveCaptureOptions = null;
        if (captureFrames)
        {
            if (string.IsNullOrWhiteSpace(_presentMonExecutablePath))
            {
                MessageBox.Show(this, "Selecione primeiro o executável PresentMon obtido da fonte oficial.",
                    "My Tali — sobreposição", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            liveCaptureOptions = new PresentMonLiveCaptureOptions(
                _presentMonExecutablePath,
                target.Item1,
                target.Item2,
                target.Item3);
            try { PresentMonLiveCaptureService.Validate(liveCaptureOptions); }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                MessageBox.Show(this, $"O PresentMon selecionado não pode ser usado ({ex.GetType().Name}). Selecione uma cópia obtida da fonte oficial.",
                    "My Tali — sobreposição", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        string captureExplanation = captureFrames
            ? "\n\nO My Tali abrirá o PresentMon selecionado para transmitir FPS aproximados por apresentações e frametime. A coleta usa ETW do Windows, pode ser recusada por permissões e será encerrada ao parar a sobreposição ou fechar o jogo. O My Tali não solicitará elevação."
            : "\n\nA captura de FPS e frametime está desligada; CPU/RAM e sensores disponíveis continuarão no overlay.";
        MessageBoxResult confirmation = MessageBox.Show(this,
            "A sobreposição mostra CPU/RAM e sensores de GPU disponíveis, não injeta código e deixa o mouse/teclado passarem para o jogo. Ela foi projetada para janela sem borda; tela cheia exclusiva pode não funcionar." + captureExplanation + "\n\nContinuar?",
            "My Tali — iniciar sobreposição", MessageBoxButton.OKCancel, MessageBoxImage.Information);
        if (confirmation != MessageBoxResult.OK) return;

        StopGameOverlay();
        OverlayAnchor anchor = (_overlayPositionPicker?.SelectedItem as ComboBoxItem)?.Tag is OverlayAnchor selectedAnchor
            ? selectedAnchor : OverlayAnchor.TopLeft;
        _gameOverlay = new GamePerformanceOverlayWindow(target.Item1, target.Item2, target.Item3,
            _overlayOpacitySlider?.Value ?? 0.88, anchor, ReadOverlayHardwareSensorsAsync, status => Dispatcher.Invoke(() =>
            {
                if (_overlayStatusText is { IsLoaded: true }) _overlayStatusText.Text = status;
            }), liveCaptureOptions);
        _gameOverlay.Start();
        if (_overlayStatusText is not null)
            _overlayStatusText.Text = "Sobreposição ativa; volte ao programa escolhido para exibi-la. Atalho: Ctrl+Shift+O.";
        AppendLog($"[PerfLab] Sobreposição local iniciada para {target.Item2} (PID {target.Item1}); sem injeção no processo.");
    }

    private async Task<HardwareSensorSnapshot?> ReadOverlayHardwareSensorsAsync()
    {
        if (_windowClosing)
            return null;

        // The sensors page already samples this shared collector once per second. Reuse its
        // latest data there; elsewhere the overlay requests one real sample from the same instance.
        if (_activeSection == "perflab" && _labSubTab == "sensors")
            return _latestHardwareSensors;

        try
        {
            return await Task.Run<HardwareSensorSnapshot?>(() => ReadHardwareSensors());
        }
        catch (Exception ex)
        {
            return new HardwareSensorSnapshot(DateTimeOffset.UtcNow, false,
                $"Leitura dos sensores indisponível ({ex.GetType().Name}).", Array.Empty<HardwareSensorReading>());
        }
    }

    private void StopGameOverlay()
    {
        if (_gameOverlay is not null)
        {
            _gameOverlay.Close();
            _gameOverlay = null;
        }
        if (_overlayStatusText is not null) _overlayStatusText.Text = "Sobreposição parada.";
    }

    private void RenderPresentMonCaptureControls()
    {
        AddSectionCard("Capturar uma sessão real",
            "Escolha um programa aberto e capture seus quadros por 1, 3 ou 5 minutos, ou informe outra duração. A captura grava um CSV local e não altera o jogo. O PresentMon é externo e deve vir do projeto oficial; ele só é executado após sua seleção e confirmação. O My Tali não inclui nem valida a assinatura desse arquivo. A captura pode exigir acesso à coleta ETW do Windows.");

        var executableRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        string exeStatus = _presentMonExecutablePath is null
            ? "Ferramenta PresentMon: não selecionada"
            : $"Ferramenta PresentMon: {Path.GetFileName(_presentMonExecutablePath)}";
        executableRow.Children.Add(new TextBlock
        {
            Text = exeStatus,
            Foreground = (Brush)FindResource("TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 8)
        });
        var chooseExecutable = new Button
        {
            Content = "Selecionar PresentMon…",
            Style = (Style)FindResource("SecondaryBtn"),
            Margin = new Thickness(0, 0, 8, 8)
        };
        chooseExecutable.Click += (_, _) => SelectPresentMonExecutable();
        executableRow.Children.Add(chooseExecutable);
        WorkspacePanel.Children.Add(executableRow);

        _presentMonProcessPicker = new ComboBox
        {
            Width = 560,
            MaxDropDownHeight = 360,
            Margin = new Thickness(0, 0, 0, 2)
        };
        RefreshPresentMonProcessPicker();
        _presentMonDurationPicker = CreatePicker(
            ["1 minuto (60 s)", "3 minutos (180 s)", "5 minutos (300 s)", "Personalizado"],
            "1 minuto (60 s)", 210);
        _presentMonCustomDurationInput = CreateTextInput("60", 100);
        _presentMonGroupPicker = CreatePicker(["Antes", "Depois"], "Antes", 130);

        var fields = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        AddStabilityField(fields, "Programa em execução", _presentMonProcessPicker, 580);
        AddStabilityField(fields, "Tempo de captura", _presentMonDurationPicker);
        AddStabilityField(fields, "Segundos personalizados", _presentMonCustomDurationInput);
        AddStabilityField(fields, "Grupo para comparar", _presentMonGroupPicker);
        WorkspacePanel.Children.Add(fields);

        var actionRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        var refreshProcesses = new Button
        {
            Content = "Atualizar programas abertos",
            Style = (Style)FindResource("SecondaryBtn"),
            Margin = new Thickness(0, 0, 8, 8)
        };
        refreshProcesses.Click += (_, _) => RefreshPresentMonProcessPicker();
        actionRow.Children.Add(refreshProcesses);

        var capture = new Button
        {
            Content = "Iniciar captura",
            Style = (Style)FindResource("PrimaryBtn"),
            Margin = new Thickness(0, 0, 8, 8)
        };
        BindAsyncButton(capture, "Captura PresentMon", StartPresentMonCaptureAsync);
        actionRow.Children.Add(capture);

        _presentMonCancelButton = new Button
        {
            Content = "Cancelar captura",
            Style = (Style)FindResource("SecondaryBtn"),
            IsEnabled = _presentMonCaptureRunning,
            Margin = new Thickness(0, 0, 8, 8)
        };
        _presentMonCancelButton.Click += (_, _) => _presentMonCaptureCts?.Cancel();
        actionRow.Children.Add(_presentMonCancelButton);
        WorkspacePanel.Children.Add(actionRow);

        _presentMonCaptureStatusText = new TextBlock
        {
            Text = _presentMonCaptureRunning ? "Captura em andamento…" : _presentMonCaptureLastStatus ?? "Nenhuma captura em andamento.",
            Foreground = (Brush)FindResource("TextMuted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        WorkspacePanel.Children.Add(_presentMonCaptureStatusText);
    }

    private void SelectPresentMonExecutable()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Selecione o executável de console PresentMon obtido do projeto oficial",
            Filter = "Executável PresentMon (*.exe)|*.exe|Todos os executáveis (*.exe)|*.exe",
            CheckFileExists = true,
            InitialDirectory = AppContext.BaseDirectory
        };
        if (dialog.ShowDialog(this) != true) return;

        _presentMonExecutablePath = Path.GetFullPath(dialog.FileName);
        AppendLog("[PerfLab] Executável PresentMon selecionado; confira se veio da distribuição oficial antes de iniciar uma captura.");
        RenderActiveSection();
    }

    private void RefreshPresentMonProcessPicker()
    {
        if (_presentMonProcessPicker is null) return;
        int? previousSelection = (_presentMonProcessPicker.SelectedItem as ComboBoxItem)?.Tag is ValueTuple<int, string> selected ? selected.Item1 : null;
        _presentMonProcessPicker.Items.Clear();
        var choices = new List<(int Id, string Name, string Title)>();
        foreach (Process process in Process.GetProcesses())
        {
            try
            {
                if (process.Id == Environment.ProcessId) continue;
                string name = process.ProcessName;
                if (name.Equals("System", StringComparison.OrdinalIgnoreCase) || name.Equals("Idle", StringComparison.OrdinalIgnoreCase)) continue;
                IntPtr window = process.MainWindowHandle;
                if (window == IntPtr.Zero) continue;
                string title = process.MainWindowTitle;
                choices.Add((process.Id, name, title));
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // The process may exit or be inaccessible while the list is collected.
            }
            finally { process.Dispose(); }
        }

        foreach (var choice in choices.OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase)
                     .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            string label = string.IsNullOrWhiteSpace(choice.Title)
                ? $"{choice.Name}.exe · PID {choice.Id}"
                : $"{choice.Title} ({choice.Name}.exe) · PID {choice.Id}";
            _presentMonProcessPicker.Items.Add(new ComboBoxItem { Content = label, Tag = (choice.Id, choice.Name) });
        }

        _presentMonProcessPicker.SelectedItem = _presentMonProcessPicker.Items
            .OfType<ComboBoxItem>().FirstOrDefault(x => x.Tag is ValueTuple<int, string> value && value.Item1 == previousSelection)
            ?? _presentMonProcessPicker.Items.OfType<ComboBoxItem>().FirstOrDefault();
        if (choices.Count == 0)
        {
            _presentMonProcessPicker.Items.Add(new ComboBoxItem
            {
                Content = "Nenhum programa com janela acessível; abra e atualize a lista.",
                IsEnabled = false
            });
            _presentMonCaptureStatusText?.SetCurrentValue(TextBlock.TextProperty,
                "Nenhum programa com janela acessível foi encontrado. Abra o jogo ou programa e atualize a lista.");
        }
    }

    private async Task StartPresentMonCaptureAsync()
    {
        if (_presentMonCaptureRunning) return;
        if (_gameOverlay?.IsLivePresentMonCaptureActive == true)
        {
            MessageBox.Show(this, "Encerre a captura ao vivo do overlay antes de iniciar outra captura PresentMon.",
                "Captura PresentMon em uso", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (string.IsNullOrWhiteSpace(_presentMonExecutablePath))
        {
            MessageBox.Show(this, "Selecione o executável PresentMon obtido do projeto oficial antes de capturar.",
                "PresentMon não selecionado", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_presentMonProcessPicker?.SelectedItem is not ComboBoxItem selectedProcess || selectedProcess.Tag is not ValueTuple<int, string> processSelection)
        {
            MessageBox.Show(this, "Abra o programa que deseja medir e atualize a lista de programas abertos.",
                "Nenhum programa selecionado", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        int processId = processSelection.Item1;
        string processName = processSelection.Item2;
        int seconds = _presentMonDurationPicker?.SelectedItem?.ToString() switch
        {
            "1 minuto (60 s)" => 60,
            "3 minutos (180 s)" => 180,
            "5 minutos (300 s)" => 300,
            _ when int.TryParse(_presentMonCustomDurationInput?.Text, out int customSeconds) => customSeconds,
            _ => 0
        };
        if (seconds is < 1 or > PresentMonCaptureService.MaximumDurationSeconds)
        {
            MessageBox.Show(this, $"Informe uma duração inteira entre 1 e {PresentMonCaptureService.MaximumDurationSeconds} segundos (30 minutos).",
                "Duração inválida", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string group = _presentMonGroupPicker?.SelectedItem?.ToString() == "Depois" ? "Depois" : "Antes";
        string safeProcessName = processName;
        foreach (char invalid in Path.GetInvalidFileNameChars()) safeProcessName = safeProcessName.Replace(invalid, '_');
        var saveDialog = new SaveFileDialog
        {
            Title = "Salvar captura CSV do PresentMon neste computador",
            Filter = "Arquivo CSV (*.csv)|*.csv",
            DefaultExt = ".csv",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"MyTali-{safeProcessName}-{group}-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (saveDialog.ShowDialog(this) != true) return;

        var options = new PresentMonCaptureOptions(
            _presentMonExecutablePath,
            processId,
            Path.GetFullPath(saveDialog.FileName),
            TimeSpan.FromSeconds(seconds));
        try { PresentMonCaptureService.Validate(options); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "Não foi possível iniciar a captura", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show(this,
                $"O My Tali executará este programa externo com as permissões da sua conta:\n\n{options.ExecutablePath}\n\nDurante a captura, o app também fará amostras locais aproximadas de CPU/RAM e sensores de GPU disponíveis, em torno de uma vez por segundo. Esses dados são globais, não são enviados e não identificam o processo do jogo.\n\nUse somente uma cópia PresentMon obtida da fonte oficial. O My Tali não valida a assinatura deste executável e não solicitará elevação.",
                "Confirmar ferramenta externa", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        // Prime the Windows CPU counter so the first capture sample can be a real delta.
        try { await Task.Run(_liveMetricsCollector.Read); }
        catch { /* The capture continues; unavailable metrics remain null. */ }
        _presentMonResourceSamples.Clear();
        _presentMonCaptureCts?.Dispose();
        _presentMonCaptureCts = new CancellationTokenSource();
        _presentMonCaptureRunning = true;
        _presentMonResourceSampling = true;
        if (_presentMonCaptureStatusText is not null)
            _presentMonCaptureStatusText.Text = $"Capturando {selectedProcess.Content} por até {seconds} segundos. A captura pode ser cancelada; o My Tali encerrará apenas o PresentMon iniciado nesta tela.";
        if (_presentMonCancelButton is not null) _presentMonCancelButton.IsEnabled = true;

        try
        {
            PresentMonCaptureResult result = await PresentMonCaptureService.CaptureAsync(options, _presentMonCaptureCts.Token);
            _presentMonResourceSampling = false;
            ResourceContextSummary resourceContext = ResourceContextTelemetry.Summarize(_presentMonResourceSamples);
            string status = result.Canceled
                ? "Captura interrompida pelo usuário."
                : result.ExitCode == 0
                    ? "Captura concluída pelo PresentMon."
                    : $"PresentMon encerrou com código {result.ExitCode?.ToString() ?? "desconhecido"}.";

            if (File.Exists(result.OutputCsvPath) && new FileInfo(result.OutputCsvPath).Length > 0)
            {
                try
                {
                    FrameRunStats stats = PresentMonCsvParser.Parse(File.ReadAllText(result.OutputCsvPath), Path.GetFileName(result.OutputCsvPath));
                    if (stats.ProcessName is not null && !string.Equals(Path.GetFileNameWithoutExtension(stats.ProcessName), processName, StringComparison.OrdinalIgnoreCase))
                        AppendLog($"[PerfLab] A captura foi iniciada para PID {processId}; o CSV identificou {stats.ProcessName}.");
                    if (_unassignedPerformanceRuns.Concat(_baselineRuns).Concat(_candidateRuns)
                        .Any(x => string.Equals(x.SourceSha256, stats.SourceSha256, StringComparison.OrdinalIgnoreCase)))
                    {
                        status += " O CSV já estava no histórico e não foi duplicado.";
                    }
                    else
                    {
                    AddPresentMonRun(stats with
                    {
                        GroupName = group,
                        ResourceContext = resourceContext.SampleCount > 0 ? resourceContext : null
                    });
                        status += $" {stats.FrameCount:N0} quadros válidos, {stats.AvgFps:0.##} FPS médios, 1% low {stats.OnePercentLowFps:0.##}, 0,1% low {stats.PointOnePercentLowFps:0.##} FPS.";
                    if (resourceContext.SampleCount > 0)
                        status += $" {resourceContext.SampleCount} amostras de contexto local.";
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or FormatException or IOException or UnauthorizedAccessException)
                {
                    status += $" O arquivo foi mantido, mas não pôde ser resumido ({ex.Message}).";
                }
            }
            else if (!string.IsNullOrWhiteSpace(result.StandardError))
            {
                string errorLine = result.StandardError.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                status += $" {errorLine}";
            }

            AppendLog($"[PerfLab] {status} CSV local: {Path.GetFileName(result.OutputCsvPath)}.");
            _presentMonCaptureLastStatus = status;
            if (_presentMonCaptureStatusText is not null) _presentMonCaptureStatusText.Text = status;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            string message = $"A captura não foi concluída ({ex.GetType().Name}). Nenhuma configuração do jogo foi alterada.";
            AppendLog($"[PerfLab] {message}");
            _presentMonCaptureLastStatus = message;
            if (_presentMonCaptureStatusText is not null) _presentMonCaptureStatusText.Text = message;
        }
        finally
        {
            _presentMonResourceSampling = false;
            _presentMonCaptureRunning = false;
            _presentMonCaptureCts?.Dispose();
            _presentMonCaptureCts = null;
            if (_presentMonCancelButton is not null) _presentMonCancelButton.IsEnabled = false;
            if (!_windowClosing) RenderActiveSection();
        }
    }

    private void AddPresentMonRun(FrameRunStats stats)
    {
        if (stats.GroupName == "Depois") _candidateRuns.Add(stats);
        else if (stats.GroupName == "Antes") _baselineRuns.Add(stats);
        else _unassignedPerformanceRuns.Add(stats);

        if (_performanceHistoryError is null)
        {
            try { BenchmarkHistoryStore.SaveRuns(_unassignedPerformanceRuns.Concat(_baselineRuns).Concat(_candidateRuns).OrderBy(x => x.CapturedAtUtc).ToArray()); }
            catch (Exception ex) { _performanceHistoryError = $"Captura analisada, mas o histórico local não pôde ser salvo ({ex.GetType().Name})."; }
        }
        _manualBenchmarkConditionConfirmed = false;
        _lastComparison = null;
    }

    private void RenderStabilityTestArea()
    {
        AddSectionCard("Antes de iniciar",
            "O teste mantém carga no processador ou grava e confere padrões somente em memória alocada pelo My Tali. Pode aquecer o computador e afetar outros programas. É obrigatório haver leitura atual de temperatura da CPU; o ensaio para se o sensor sumir, atingir o limite escolhido ou a reserva de memória ficar baixa. Nenhuma proteção térmica do hardware é alterada.");

        var fields = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        _stabilityKindPicker = CreatePicker(["CPU", "Memória RAM"], "CPU", 170);
        _stabilityDurationInput = CreateTextInput("3", 110);
        _stabilityThreadsPicker = CreatePicker(
            Enumerable.Range(1, Math.Max(1, Environment.ProcessorCount)).Select(x => x.ToString()).ToArray(),
            Math.Max(1, Environment.ProcessorCount).ToString(), 130);
        _stabilityIntensityPicker = CreatePicker(["25%", "50%", "75%", "100%"], "100%", 130);
        _stabilityMemoryPercentPicker = CreatePicker(["40%", "60%", "80% (avançado)"], "40%", 170);
        _stabilityTemperatureLimitInput = CreateTextInput("85", 110);

        AddStabilityField(fields, "Tipo de teste", _stabilityKindPicker);
        AddStabilityField(fields, "Duração (minutos, até 30)", _stabilityDurationInput);
        AddStabilityField(fields, "Threads da CPU", _stabilityThreadsPicker);
        AddStabilityField(fields, "Intensidade da CPU", _stabilityIntensityPicker);
        AddStabilityField(fields, "Uso de RAM", _stabilityMemoryPercentPicker);
        AddStabilityField(fields, "Limite térmico da CPU (°C)", _stabilityTemperatureLimitInput);
        WorkspacePanel.Children.Add(fields);

        _stabilityLimitedThermalModeCheck = new CheckBox
        {
            Content = new TextBlock
            {
                Text = "Autorizo modo limitado sem sensor térmico: somente CPU, até 2 min, 2 threads e 50% de intensidade; não há proteção térmica medida.",
                TextWrapping = TextWrapping.Wrap
            },
            IsChecked = false,
            IsThreeState = false,
            Margin = new Thickness(0, 0, 0, 10),
            Foreground = (Brush)FindResource("TextPrimary")
        };
        _stabilityLimitedThermalModeCheck.Checked += (_, _) =>
        {
            if (_stabilityKindPicker?.SelectedItem?.ToString() != "CPU") return;
            if (_stabilityDurationInput is not null) _stabilityDurationInput.Text = "2";
            if (_stabilityThreadsPicker is not null)
                _stabilityThreadsPicker.SelectedItem = Math.Min(2, Math.Max(1, Environment.ProcessorCount)).ToString();
            if (_stabilityIntensityPicker is not null) _stabilityIntensityPicker.SelectedItem = "50%";
            if (_stabilitySummaryText is not null)
                _stabilitySummaryText.Text = "Modo limitado: sem leitura térmica não há watchdog de temperatura. O teste fica restrito a 2 minutos, no máximo 2 threads e 50% de intensidade; você deve parar se notar aquecimento anormal.";
        };
        WorkspacePanel.Children.Add(_stabilityLimitedThermalModeCheck);

        _stabilitySummaryText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("TextMuted"),
            Margin = new Thickness(0, 0, 0, 10)
        };
        WorkspacePanel.Children.Add(_stabilitySummaryText);

        _stabilityKindPicker.SelectionChanged += (_, _) =>
        {
            if (_stabilityKindPicker.SelectedItem?.ToString() != "CPU" && _stabilityLimitedThermalModeCheck is not null)
                _stabilityLimitedThermalModeCheck.IsChecked = false;
            UpdateStabilityModeInputs();
            RefreshStabilityMemoryPreview();
        };
        _stabilityMemoryPercentPicker.SelectionChanged += (_, _) => RefreshStabilityMemoryPreview();
        UpdateStabilityModeInputs();
        RefreshStabilityMemoryPreview();

        var buttons = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        _stabilityStartButton = new Button
        {
            Content = "Iniciar teste de estabilidade",
            Style = (Style)FindResource("PrimaryBtn"),
            Margin = new Thickness(0, 0, 8, 8)
        };
        System.Windows.Automation.AutomationProperties.SetName(_stabilityStartButton, "Iniciar teste de estabilidade de CPU ou memória");
        _stabilityCancelButton = new Button
        {
            Content = "Cancelar teste",
            Style = (Style)FindResource("SecondaryBtn"),
            Margin = new Thickness(0, 0, 8, 8),
            IsEnabled = false
        };
        _stabilityStartButton.Click += async (_, _) => await StartStabilityTestAsync();
        _stabilityCancelButton.Click += (_, _) => _stabilityTestCts?.Cancel();
        buttons.Children.Add(_stabilityStartButton);
        buttons.Children.Add(_stabilityCancelButton);
        WorkspacePanel.Children.Add(buttons);

        _stabilityStatusText = new TextBlock
        {
            Text = _stabilityTestRunning ? "Teste em andamento…" : "Nenhum teste em andamento.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("TextPrimary"),
            Margin = new Thickness(0, 0, 0, 10)
        };
        WorkspacePanel.Children.Add(_stabilityStatusText);
        AddStabilityChart("Temperatura máxima da CPU (°C)", out _stabilityTemperatureCanvas);
        AddStabilityChart("Uso global da CPU (%)", out _stabilityCpuLoadCanvas);
        DrawStabilityCharts();
        SetStabilityControlState(!_stabilityTestRunning);
    }

    private async Task StartStabilityTestAsync()
    {
        if (_stabilityTestRunning || _stabilityKindPicker is null || _stabilityDurationInput is null ||
            _stabilityThreadsPicker is null || _stabilityIntensityPicker is null || _stabilityMemoryPercentPicker is null ||
            _stabilityTemperatureLimitInput is null || _stabilityLimitedThermalModeCheck is null)
            return;

        StabilityTestKind kind = _stabilityKindPicker.SelectedItem?.ToString() == "Memória RAM"
            ? StabilityTestKind.Memory
            : StabilityTestKind.Cpu;
        if (!int.TryParse(_stabilityDurationInput.Text, out int durationMinutes) || durationMinutes is < 1 or > 30 ||
            !int.TryParse(_stabilityThreadsPicker.SelectedItem?.ToString(), out int threads) ||
            !int.TryParse(_stabilityIntensityPicker.SelectedItem?.ToString()?.TrimEnd('%'), out int intensity) ||
            !int.TryParse(_stabilityMemoryPercentPicker.SelectedItem?.ToString()?.Split('%')[0], out int memoryPercent) ||
            !double.TryParse(_stabilityTemperatureLimitInput.Text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.CurrentCulture, out double maximumTemperature))
        {
            MessageBox.Show(this, "Confira duração, threads, intensidade, memória e limite térmico.",
                "My Tali — valores inválidos", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var options = new StabilityTestOptions(kind, TimeSpan.FromMinutes(durationMinutes), threads, intensity,
            memoryPercent, maximumTemperature, TimeSpan.FromSeconds(1))
        {
            LimitedThermalModeConfirmed = _stabilityLimitedThermalModeCheck.IsChecked == true
        };
        string? validation = StabilityTestEngine.Validate(options, Environment.ProcessorCount);
        if (validation is not null)
        {
            MessageBox.Show(this, validation, "My Tali — teste não iniciado", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        HardwareSensorSnapshot thermalPreflight;
        try
        {
            thermalPreflight = await Task.Run(() => ReadHardwareSensors());
            _latestHardwareSensors = thermalPreflight;
        }
        catch (Exception ex)
        {
            string message = $"O teste de CPU/RAM não começou porque a leitura térmica falhou ({ex.GetType().Name}). Nenhum trabalho de estresse foi iniciado.";
            AppendLog($"[PerfLab] {message}");
            MessageBox.Show(this, message, "My Tali — temperatura indisponível", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        StabilityThermalStartCheck thermalCheck = StabilityTestEngine.CheckThermalStart(thermalPreflight,
            maximumTemperature, options.LimitedThermalModeConfirmed);
        if (!thermalCheck.CanStart)
        {
            string? diagnostic = WindowsSensorSupportDiagnostics.DescribeCpuTemperature(thermalPreflight);
            string message = thermalCheck.Message + (string.IsNullOrWhiteSpace(diagnostic) ? string.Empty : $"\n\n{diagnostic}") +
                "\n\nNenhuma carga foi iniciada.";
            AppendLog($"[PerfLab] Teste {(kind == StabilityTestKind.Cpu ? "CPU" : "RAM")} bloqueado antes da confirmação: {thermalCheck.StopReason}.");
            MessageBox.Show(this, message, "My Tali — teste não iniciado", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        StabilityMemoryBudget? memoryBudget = null;
        if (kind == StabilityTestKind.Memory)
        {
            LiveSystemMetrics current = new WindowsPerformanceMetricsCollector().Read();
            if (current.TotalPhysicalBytes is not ulong total || current.AvailablePhysicalBytes is not ulong available)
            {
                MessageBox.Show(this, "O Windows não forneceu os dados de memória livre. O teste não será iniciado.",
                    "My Tali — teste de memória indisponível", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            memoryBudget = StabilityTestEngine.CalculateMemoryBudget(total, available, memoryPercent);
            if (!memoryBudget.IsSafe)
            {
                MessageBox.Show(this, memoryBudget.Explanation, "My Tali — memória insuficiente para teste seguro",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
        }

        string modeDescription = kind == StabilityTestKind.Cpu
            ? $"CPU: {threads} thread(s), intensidade {intensity}%, por {durationMinutes} minuto(s)."
            : $"RAM: até {MemoryMetrics.FormatBytes(memoryBudget!.RequestedBytes)} em buffers próprios, por {durationMinutes} minuto(s). Reserva mantida: {MemoryMetrics.FormatBytes(memoryBudget.ReserveBytes)}.";
        string thermalSafety = thermalCheck.LimitedMode
            ? "Sem sensor térmico, o My Tali não consegue detectar superaquecimento. O teste terminará em até 2 minutos, mas interrompa manualmente se notar aquecimento anormal."
            : "O teste será cancelado se a leitura térmica ficar indisponível ou alcançar o limite configurado.";
        MessageBoxResult confirmation = MessageBox.Show(this,
            $"{modeDescription}\n\n{thermalCheck.Message} O teste pode aumentar temperatura, ruído e consumo e deixar outros programas mais lentos. {thermalSafety} Nenhuma configuração do Windows será alterada.\n\nDeseja iniciar?",
            "My Tali — confirmar teste de estabilidade", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes) return;

        _stabilityTestCts?.Dispose();
        _stabilityTestCts = new CancellationTokenSource();
        _stabilityTestRunning = true;
        _stabilitySamples.Clear();
        SetStabilityControlState(false);
        if (_stabilityStatusText is not null) _stabilityStatusText.Text = "Conferindo temperatura e iniciando o teste…";

        var resourceCollector = new WindowsPerformanceMetricsCollector();
        var progress = new Progress<StabilityTestSample>(PublishStabilitySample);
        DateTimeOffset stabilityStartedAtUtc = DateTimeOffset.UtcNow;
        try
        {
            StabilityTestResult result = await new StabilityTestEngine().RunAsync(
                options,
                () => ReadHardwareSensors(),
                () =>
                {
                    LiveSystemMetrics metrics = resourceCollector.Read();
                    return new StabilitySystemResources(metrics.CpuBusyPercent, metrics.TotalPhysicalBytes, metrics.AvailablePhysicalBytes);
                },
                progress,
                _stabilityTestCts.Token);
            StabilityEventDiagnostics eventDiagnostics = await Task.Run(() =>
                WindowsStabilityEventDiagnostics.ReadSince(stabilityStartedAtUtc));
            string eventSummary = eventDiagnostics.ToPortugueseSummary();
            if (_stabilityStatusText is not null)
                _stabilityStatusText.Text = $"{StabilityStopReasonLabel(result.StopReason)} · {result.Summary} {eventSummary}";
            if (_stabilitySummaryText is not null)
                _stabilitySummaryText.Text = $"{FormatStabilityResult(result)}\n\n{eventSummary}";
            AppendLog($"[Laboratório] Teste {(kind == StabilityTestKind.Cpu ? "CPU" : "RAM")}: {StabilityStopReasonLabel(result.StopReason)} · {result.Elapsed.TotalSeconds:0.#} s · {result.ErrorCount} erro(s). {eventSummary}");
        }
        catch (Exception ex)
        {
            if (_stabilityStatusText is not null)
                _stabilityStatusText.Text = $"O teste foi interrompido ({ex.GetType().Name}). Consulte o histórico para detalhes.";
            AppendLog($"[Laboratório] Teste de estabilidade interrompido ({ex.GetType().Name}).");
        }
        finally
        {
            _stabilityTestRunning = false;
            _stabilityTestCts?.Dispose();
            _stabilityTestCts = null;
            SetStabilityControlState(true);
        }
    }

    private void PublishStabilitySample(StabilityTestSample sample)
    {
        _stabilitySamples.Add(sample);
        DateTimeOffset cutoff = sample.CapturedAtUtc - TimeSpan.FromMinutes(5);
        _stabilitySamples.RemoveAll(x => x.CapturedAtUtc < cutoff);
        if (_stabilityStatusText is not null)
        {
            string temperature = sample.CpuTemperatureC is double temp ? $"{temp:0.#} °C" : "Indisponível";
            string maximumTemperature = sample.MaxCpuTemperatureC is double maxTemp ? $"{maxTemp:0.#} °C" : "Indisponível";
            string averageTemperature = sample.AverageCpuTemperatureC is double averageTemp ? $"{averageTemp:0.#} °C" : "Indisponível";
            string load = sample.CpuBusyPercent is double busy ? $"{busy:0.#}%" : "Indisponível";
            string clock = sample.CpuClockMHz is double mhz ? $"{mhz:0} MHz" : "Indisponível";
            string power = sample.CpuPowerWatts is double watts ? $"{watts:0.#} W" : "Indisponível";
            string memory = sample.AvailablePhysicalBytes is ulong free ? MemoryMetrics.FormatBytes(free) : "Indisponível";
            string verified = sample.VerifiedBytes > 0 ? MemoryMetrics.FormatBytes(sample.VerifiedBytes) : "0 B";
            _stabilityStatusText.Text = $"{sample.ProgressPercent}% · {sample.Elapsed:mm\\:ss} · CPU atual {temperature} · máx. {maximumTemperature} · média {averageTemperature}, uso {load}, clock {clock}, consumo {power} · RAM livre {memory} · dados conferidos {verified} · erros {sample.ErrorCount}";
        }
        DrawStabilityCharts();
    }

    private void RefreshStabilityMemoryPreview()
    {
        if (_stabilitySummaryText is null) return;
        if (_stabilityKindPicker?.SelectedItem?.ToString() != "Memória RAM")
        {
            _stabilitySummaryText.Text = "O teste de CPU usa threads e intensidade configuráveis e é encerrado automaticamente ao perder o sensor térmico ou alcançar o limite definido.";
            return;
        }
        if (_stabilityMemoryPercentPicker?.SelectedItem is not string selected || !int.TryParse(selected.Split('%')[0], out int percent))
        {
            _stabilitySummaryText.Text = "Selecione uma porcentagem válida de memória.";
            return;
        }

        LiveSystemMetrics current = new WindowsPerformanceMetricsCollector().Read();
        if (current.TotalPhysicalBytes is not ulong total || current.AvailablePhysicalBytes is not ulong available)
        {
            _stabilitySummaryText.Text = "Memória disponível: indisponível. O teste de RAM ficará bloqueado sem um valor confiável.";
            return;
        }
        StabilityMemoryBudget budget = StabilityTestEngine.CalculateMemoryBudget(total, available, percent);
        _stabilitySummaryText.Text = budget.IsSafe
            ? $"Limite calculado agora: {MemoryMetrics.FormatBytes(budget.RequestedBytes)} · reserva para o Windows: {MemoryMetrics.FormatBytes(budget.ReserveBytes)}. O valor será recalculado antes do início. {budget.Explanation}"
            : budget.Explanation;
    }

    private void UpdateStabilityModeInputs()
    {
        bool cpu = _stabilityKindPicker?.SelectedItem?.ToString() == "CPU";
        if (_stabilityThreadsPicker is not null) _stabilityThreadsPicker.IsEnabled = cpu && !_stabilityTestRunning;
        if (_stabilityIntensityPicker is not null) _stabilityIntensityPicker.IsEnabled = cpu && !_stabilityTestRunning;
        if (_stabilityMemoryPercentPicker is not null) _stabilityMemoryPercentPicker.IsEnabled = !cpu && !_stabilityTestRunning;
    }

    private void SetStabilityControlState(bool enabled)
    {
        if (_stabilityStartButton is not null) _stabilityStartButton.IsEnabled = enabled;
        if (_stabilityCancelButton is not null) _stabilityCancelButton.IsEnabled = !enabled;
        if (_stabilityKindPicker is not null) _stabilityKindPicker.IsEnabled = enabled;
        if (_stabilityDurationInput is not null) _stabilityDurationInput.IsEnabled = enabled;
        if (_stabilityTemperatureLimitInput is not null) _stabilityTemperatureLimitInput.IsEnabled = enabled;
        UpdateStabilityModeInputs();
    }

    private void RenderGpuStressArea()
    {
        AddSectionCard("Teste de carga da placa de vídeo",
            "O My Tali desenha uma cena própria com Direct3D 11 para carregar a GPU. O ensaio pode elevar temperatura, ruído e consumo. Só inicia com leitura recente de temperatura de pelo menos uma GPU; para com o limite térmico, perda de leitura, falha gráfica, duração ou Esc. O dispositivo Direct3D 11 escolhido pelo Windows é usado; a associação exata entre o adaptador gráfico e os sensores depende do driver.");

        var fields = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        _gpuStressResolutionPicker = CreatePicker(["720p", "1080p", "1440p", "Tela cheia"], "1080p", 130);
        _gpuStressMsaaPicker = CreatePicker(["Off (1x)", "4x", "8x"], "Off (1x)", 110);
        _gpuStressPresetPicker = CreatePicker(["Normal", "Alta", "Extrema"], "Normal", 130);
        _gpuStressDurationInput = CreateTextInput("60", 100);
        _gpuStressTemperatureLimitInput = CreateTextInput("85", 100);
        AddStabilityField(fields, "Resolução do desenho", _gpuStressResolutionPicker, 155);
        AddStabilityField(fields, "MSAA (se suportado)", _gpuStressMsaaPicker, 145);
        AddStabilityField(fields, "Carga geométrica e de shader", _gpuStressPresetPicker, 200);
        AddStabilityField(fields, "Duração (segundos, 10–1800)", _gpuStressDurationInput, 190);
        AddStabilityField(fields, "Parar ao atingir (65–90 °C)", _gpuStressTemperatureLimitInput, 175);
        WorkspacePanel.Children.Add(fields);

        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        _gpuStressStartButton = new Button
        {
            Content = "Iniciar teste de GPU",
            Style = (Style)FindResource("PrimaryBtn"),
            Margin = new Thickness(0, 0, 8, 8)
        };
        System.Windows.Automation.AutomationProperties.SetName(_gpuStressStartButton, "Iniciar teste de carga Direct3D 11 da placa de vídeo");
        _gpuStressStartButton.Click += async (_, _) => await StartGpuStressTestAsync();
        actions.Children.Add(_gpuStressStartButton);
        WorkspacePanel.Children.Add(actions);

        AddExpandableSection("Como a execução é protegida",
            "O limite de temperatura e a leitura do sensor são obrigatórios.",
            "A leitura térmica precisa ser atualizada aproximadamente a cada segundo. A carga é interrompida quando a temperatura chega ao limite escolhido ou quando não há leitura atual por alguns segundos. MSAA 4x/8x é conferido no adaptador Direct3D ativo e recusado se não houver suporte. Esc, o botão Parar, a perda do dispositivo ou o tempo máximo encerram o desenho. A GPU não será usada em teste automaticamente ao abrir o aplicativo.");
    }

    private async Task StartGpuStressTestAsync()
    {
        if (_gpuStressWindow?.IsRunning == true || _gpuStressStartButton is null ||
            _gpuStressResolutionPicker is null || _gpuStressMsaaPicker is null || _gpuStressPresetPicker is null ||
            _gpuStressDurationInput is null || _gpuStressTemperatureLimitInput is null)
            return;

        GpuStressResolution resolution = _gpuStressResolutionPicker.SelectedItem?.ToString() switch
        {
            "720p" => GpuStressResolution.P720,
            "1080p" => GpuStressResolution.P1080,
            "1440p" => GpuStressResolution.P1440,
            "Tela cheia" => GpuStressResolution.Fullscreen,
            _ => GpuStressResolution.P1080
        };
        int samples = _gpuStressMsaaPicker.SelectedItem?.ToString() switch
        {
            "4x" => 4,
            "8x" => 8,
            _ => 1
        };
        GpuStressPreset preset = _gpuStressPresetPicker.SelectedItem?.ToString() switch
        {
            "Alta" => GpuStressPreset.High,
            "Extrema" => GpuStressPreset.Extreme,
            _ => GpuStressPreset.Normal
        };

        if (!int.TryParse(_gpuStressDurationInput.Text, out int durationSeconds) ||
            !double.TryParse(_gpuStressTemperatureLimitInput.Text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.CurrentCulture, out double maxTemperature))
        {
            MessageBox.Show(this, "Informe duração e limite de temperatura válidos.", "Teste de GPU", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var options = new GpuStressOptions(resolution, samples, preset, TimeSpan.FromSeconds(durationSeconds), maxTemperature);
        IReadOnlyList<string> validation = GpuStressPolicy.Validate(options, new HashSet<int> { 1, 4, 8 });
        if (validation.Count > 0)
        {
            MessageBox.Show(this, string.Join(Environment.NewLine, validation), "Opções do teste", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _gpuStressStartButton.IsEnabled = false;
        try
        {
            HardwareSensorSnapshot sensors = await Task.Run(() => ReadHardwareSensors());
            _latestHardwareSensors = sensors;
            double? currentTemperature = GpuStressPolicy.MaximumGpuTemperature(sensors, DateTimeOffset.UtcNow);
            if (currentTemperature is null)
            {
                MessageBox.Show(this,
                    "Não há uma leitura recente e válida de temperatura da GPU. O teste foi bloqueado para evitar uma carga sem monitoramento térmico.",
                    "Sensor de GPU indisponível", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (currentTemperature >= maxTemperature)
            {
                MessageBox.Show(this,
                    $"A temperatura atual da GPU ({currentTemperature:0.#} °C) já está no limite escolhido ({maxTemperature:0.#} °C) ou acima dele. Aguarde o resfriamento ou ajuste o limite antes de iniciar.",
                    "GPU precisa esfriar", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            MessageBoxResult confirmation = MessageBox.Show(this,
                $"O teste manterá uma carga gráfica por até {durationSeconds} segundos.\n\n" +
                $"Temperatura observada: {currentTemperature:0.#} °C · limite de parada: {maxTemperature:0.#} °C\n" +
                $"Resolução: {_gpuStressResolutionPicker.SelectedItem} · MSAA: {_gpuStressMsaaPicker.SelectedItem} · nível: {_gpuStressPresetPicker.SelectedItem}\n\n" +
                "Risco: aquecimento, ruído, maior consumo e travamento do driver em um sistema instável. Salve seu trabalho. O teste pode ser parado com Esc a qualquer momento. Deseja continuar?",
                "Confirmar carga da GPU", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirmation != MessageBoxResult.Yes) return;

            var window = new GpuBurnWindow(options, sensors, () => ReadHardwareSensors()) { Owner = this };
            _gpuStressWindow = window;
            _ = window.ShowDialog();
            GpuStressRunResult? result = window.Result;
            if (result is not null)
            {
                string summary = $"GPU stress: {result.Reason} · {result.FramesRendered:N0} quadros · {result.Elapsed:mm\\:ss} · temp. máx. {HardwareSensorPresentation.FormatValue(result.MaximumTemperatureC, "°C")} · média {HardwareSensorPresentation.FormatValue(result.AverageTemperatureC, "°C")} ({TemperatureSampleSummaryPolicy.FormatSampleCount(result.TemperatureSampleCount)}). {result.Detail}";
                AppendLog($"[PerfLab] {summary}");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            string message = $"Não foi possível preparar o teste de GPU ({ex.GetType().Name}). Nenhuma alteração persistente foi feita.";
            AppendLog($"[PerfLab] {message}");
            MessageBox.Show(this, message, "Teste de GPU", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _gpuStressWindow = null;
            if (!_windowClosing) _gpuStressStartButton.IsEnabled = true;
        }
    }

    private void AddStabilityField(WrapPanel destination, string label, Control control, double width = 190)
    {
        var field = new StackPanel { Width = width, Margin = new Thickness(0, 0, 10, 8) };
        field.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = (Brush)FindResource("TextMuted"),
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 0, 4),
            TextWrapping = TextWrapping.Wrap
        });
        field.Children.Add(control);
        destination.Children.Add(field);
    }

    private ComboBox CreatePicker(IEnumerable<string> items, string selected, double width)
    {
        var picker = new ComboBox { Width = width, Margin = new Thickness(0, 0, 0, 2) };
        foreach (string item in items) picker.Items.Add(item);
        picker.SelectedItem = selected;
        return picker;
    }

    private TextBox CreateTextInput(string value, double width) => new()
    {
        Text = value,
        Width = width,
        HorizontalAlignment = HorizontalAlignment.Left,
        Style = (Style)FindResource("ModernTextBox")
    };

    private void AddStabilityChart(string title, out Canvas canvas)
    {
        var border = new Border
        {
            Background = (Brush)FindResource("BgPanel"),
            BorderBrush = (Brush)FindResource("BorderSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = (Brush)FindResource("TextPrimary"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 5)
        });
        canvas = new Canvas { Height = 96, MinHeight = 96, Background = Brushes.Transparent, ClipToBounds = true };
        canvas.SizeChanged += (_, _) => DrawStabilityCharts();
        content.Children.Add(canvas);
        border.Child = content;
        WorkspacePanel.Children.Add(border);
    }

    private void DrawStabilityCharts()
    {
        DrawStabilityChart(_stabilityTemperatureCanvas, x => x.CpuTemperatureC, 20, 100);
        DrawStabilityChart(_stabilityCpuLoadCanvas, x => x.CpuBusyPercent, 0, 100);
    }

    private void DrawStabilityChart(Canvas? canvas, Func<StabilityTestSample, double?> select, double minimum, double maximum)
    {
        if (canvas is null) return;
        canvas.Children.Clear();
        double width = canvas.ActualWidth;
        double height = canvas.ActualHeight;
        if (width < 8 || height < 8) return;

        Brush gridBrush = (Brush)FindResource("BorderSubtle");
        for (int step = 0; step <= 4; step++)
        {
            double y = step * (height - 1) / 4;
            canvas.Children.Add(new Line { X1 = 0, X2 = width, Y1 = y, Y2 = y, Stroke = gridBrush, StrokeThickness = 0.5 });
        }

        StabilityTestSample[] plotted = _stabilitySamples
            .Where(x => select(x) is double value && double.IsFinite(value))
            .OrderBy(x => x.CapturedAtUtc)
            .ToArray();
        if (plotted.Length == 0) return;
        DateTimeOffset first = plotted[0].CapturedAtUtc;
        DateTimeOffset last = plotted[^1].CapturedAtUtc;
        double seconds = Math.Max(0.001, (last - first).TotalSeconds);
        var line = new Polyline { Stroke = (Brush)FindResource("AccentPrimary"), StrokeThickness = 2 };
        foreach (StabilityTestSample point in plotted)
        {
            double value = Math.Clamp(select(point)!.Value, minimum, maximum);
            double x = plotted.Length == 1 ? width / 2 : (point.CapturedAtUtc - first).TotalSeconds / seconds * (width - 2) + 1;
            double y = (maximum - value) / (maximum - minimum) * (height - 2) + 1;
            line.Points.Add(new Point(x, y));
        }
        canvas.Children.Add(line);
    }

    private static string StabilityStopReasonLabel(StabilityTestStopReason reason) => reason switch
    {
        StabilityTestStopReason.Completed => "Concluído",
        StabilityTestStopReason.Cancelled => "Cancelado",
        StabilityTestStopReason.InvalidOptions => "Parâmetros inválidos",
        StabilityTestStopReason.CpuTemperatureUnavailable => "Temperatura indisponível",
        StabilityTestStopReason.TemperatureLimitReached => "Limite térmico atingido",
        StabilityTestStopReason.MemoryBudgetUnavailable => "Margem de memória insuficiente",
        StabilityTestStopReason.MemoryHeadroomReached => "Reserva de memória protegida",
        StabilityTestStopReason.MemoryAllocationFailed => "Reserva de RAM falhou",
        StabilityTestStopReason.MemoryDataMismatch => "Erro de conferência da RAM",
        StabilityTestStopReason.CpuWorkerHashMismatch => "Divergência na conferência de workers da CPU",
        StabilityTestStopReason.SensorReadFailed => "Leitura de segurança falhou",
        StabilityTestStopReason.WorkloadFailed => "Falha no teste",
        _ => "Interrompido"
    };

    private static string FormatStabilityResult(StabilityTestResult result)
    {
        string details = result.Kind == StabilityTestKind.Cpu
            ? $"Threads: {result.CpuThreads} · iterações de cálculo inteiro/ponto flutuante: {result.CpuOperations:N0}"
            : $"Memória reservada pelo My Tali: {MemoryMetrics.FormatBytes(result.AllocatedBytes)} · bytes lidos e conferidos: {MemoryMetrics.FormatBytes(result.VerifiedBytes)}";
        string maxTemperature = result.MaxCpuTemperatureC is double temperature ? $" · temperatura máxima: {temperature:0.#} °C" : " · temperatura máxima: indisponível";
        string averageTemperature = result.AverageCpuTemperatureC is double average ? $" · média: {average:0.#} °C" : " · média: indisponível";
        int temperatureSamples = result.Samples.Count(sample => sample.CpuTemperatureC.HasValue);
        string workerHashes = result.CpuWorkerHashesAgree switch
        {
            true => $" · hash comum dos workers: {result.CpuWorkerVerificationHash}",
            false => " · hashes dos workers divergiram",
            _ => string.Empty
        };
        string thermalMode = result.ThermalMonitoringLimited ? " · modo limitado sem leitura térmica" : string.Empty;
        return $"{details}{maxTemperature}{averageTemperature} ({temperatureSamples} amostras){workerHashes}{thermalMode} · duração: {result.Elapsed:mm\\:ss} · erros: {result.ErrorCount}. Resultados descrevem somente esta execução e não certificam a estabilidade do computador.";
    }

    private void RenderHardwareSensorsArea()
    {
        AddSectionCard("Leitura ao vivo do hardware",
            "Valores fornecidos por LibreHardwareMonitor. A coleta é somente leitura, roda em segundo plano e fica ativa apenas enquanto esta tela está aberta. Para temperaturas, máxima e média usam as últimas até 60 amostras reais; leituras ausentes ou inválidas não entram no cálculo. Compatibilidade varia conforme o dispositivo, o driver e as permissões do Windows; valores ausentes aparecem como “Indisponível”. My Tali não estima temperaturas, clocks, consumo ou ventoinhas.");

        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        _sensorHardwareFilter = CreateSensorFilter("Componente", 230);
        _sensorTypeFilter = CreateSensorFilter("Tipo de leitura", 170);
        _sensorGraphPicker = CreateSensorFilter("Gráfico", 280);
        _sensorHardwareFilter.SelectionChanged += (_, _) => { if (!_updatingSensorFilters) UpdateHardwareSensorView(); };
        _sensorTypeFilter.SelectionChanged += (_, _) => { if (!_updatingSensorFilters) UpdateHardwareSensorView(); };
        _sensorGraphPicker.SelectionChanged += (_, _) =>
        {
            if (_updatingSensorFilters) return;
            _selectedSensorId = _sensorGraphPicker.SelectedValue as string;
            DrawSelectedSensorHistory();
        };
        AddSensorFieldLabel(filters, "Componente");
        filters.Children.Add(_sensorHardwareFilter);
        AddSensorFieldLabel(filters, "Tipo de leitura");
        filters.Children.Add(_sensorTypeFilter);
        AddSensorFieldLabel(filters, "Gráfico");
        filters.Children.Add(_sensorGraphPicker);
        WorkspacePanel.Children.Add(filters);

        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        var refresh = new Button
        {
            Content = "Atualizar sensores agora",
            Style = (Style)FindResource("SecondaryBtn"),
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "Tenta reabrir a biblioteca e coletar uma nova leitura."
        };
        refresh.Click += async (_, _) =>
        {
            refresh.IsEnabled = false;
            try { await RefreshHardwareSensorsNowAsync(retry: true); }
            finally { refresh.IsEnabled = true; }
        };
        actions.Children.Add(refresh);
        WorkspacePanel.Children.Add(actions);

        var statusBorder = new Border
        {
            Background = (Brush)FindResource("BgPanel"),
            BorderBrush = (Brush)FindResource("BorderSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 10)
        };
        _sensorStatusText = new TextBlock
        {
            Text = "Aguardando a primeira leitura. Nenhum valor foi inferido.",
            Foreground = (Brush)FindResource("TextPrimary"),
            TextWrapping = TextWrapping.Wrap
        };
        statusBorder.Child = _sensorStatusText;
        WorkspacePanel.Children.Add(statusBorder);

        AddHeader("Histórico recente", "A linha mostra até 60 amostras reais do sensor escolhido.");
        _sensorGraphSummaryText = new TextBlock
        {
            Text = "Selecione um sensor com valores disponíveis para ver o histórico.",
            Foreground = (Brush)FindResource("TextMuted"),
            Margin = new Thickness(0, 0, 0, 6),
            TextWrapping = TextWrapping.Wrap
        };
        WorkspacePanel.Children.Add(_sensorGraphSummaryText);
        _sensorHistoryCanvas = new Canvas
        {
            Height = 150,
            MinWidth = 420,
            Background = (Brush)FindResource("BgPanel"),
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 0, 14)
        };
        _sensorHistoryCanvas.SizeChanged += (_, _) => DrawSelectedSensorHistory();
        WorkspacePanel.Children.Add(_sensorHistoryCanvas);

        AddHeader("Leituras detectadas", "Os dados incluem origem e horário da amostra.");
        _sensorReadingsPanel = new StackPanel();
        WorkspacePanel.Children.Add(_sensorReadingsPanel);
        UpdateHardwareSensorView();
    }

    private ComboBox CreateSensorFilter(string tooltip, double width) => new()
    {
        Width = width,
        MinHeight = 34,
        Margin = new Thickness(0, 0, 12, 6),
        Padding = new Thickness(8, 4, 8, 4),
        Background = (Brush)FindResource("BgPanel"),
        Foreground = (Brush)FindResource("TextPrimary"),
        BorderBrush = (Brush)FindResource("BorderSubtle"),
        BorderThickness = new Thickness(1),
        ToolTip = tooltip
    };

    private void AddSensorFieldLabel(Panel panel, string label) => panel.Children.Add(new TextBlock
    {
        Text = label,
        Foreground = (Brush)FindResource("TextMuted"),
        FontSize = 11,
        Margin = new Thickness(0, 0, 6, 0),
        VerticalAlignment = VerticalAlignment.Center
    });

    private async Task RefreshHardwareSensorsNowAsync(bool retry)
    {
        if (_hardwareSensorsBusy || _windowClosing) return;
        _hardwareSensorsBusy = true;
        try
        {
            _latestHardwareSensors = await Task.Run(() => ReadHardwareSensors(retry));
            RecordSensorHistory(_latestHardwareSensors);
            UpdateHardwareSensorView();
        }
        catch (Exception ex)
        {
            _latestHardwareSensors = new HardwareSensorSnapshot(DateTimeOffset.UtcNow, false,
                $"A leitura de sensores falhou ({ex.GetType().Name}). Nenhum valor foi estimado.", Array.Empty<HardwareSensorReading>());
            UpdateHardwareSensorView();
        }
        finally
        {
            _hardwareSensorsBusy = false;
        }
    }

    private void RecordSensorHistory(HardwareSensorSnapshot snapshot)
    {
        foreach (HardwareSensorReading reading in snapshot.Readings)
        {
            if (string.Equals(reading.SensorType, "Temperature", StringComparison.OrdinalIgnoreCase) &&
                StorageTemperatureMatcher.IsTemperatureThresholdReading(reading))
                continue;
            _sensorHistoryMetadata[reading.Id] = reading;
            if (reading.Value is not double value || !double.IsFinite(value)) continue;
            if (!_sensorHistory.TryGetValue(reading.Id, out Queue<(DateTimeOffset CapturedAtUtc, double Value)>? samples))
                _sensorHistory[reading.Id] = samples = new Queue<(DateTimeOffset CapturedAtUtc, double Value)>();
            samples.Enqueue((reading.CapturedAtUtc, value));
            while (samples.Count > 60) samples.Dequeue();
        }
    }

    private SystemReportSensorSample[] BuildSensorReportHistory()
    {
        var samples = new List<SystemReportSensorSample>();
        foreach ((string sensorId, Queue<(DateTimeOffset CapturedAtUtc, double Value)> history) in _sensorHistory)
        {
            if (!_sensorHistoryMetadata.TryGetValue(sensorId, out HardwareSensorReading? metadata))
                continue;
            if (string.Equals(metadata.SensorType, "Temperature", StringComparison.OrdinalIgnoreCase) &&
                StorageTemperatureMatcher.IsTemperatureThresholdReading(metadata))
                continue;

            foreach ((DateTimeOffset capturedAtUtc, double value) in history)
            {
                if (!double.IsFinite(value)) continue;
                samples.Add(new SystemReportSensorSample(capturedAtUtc, sensorId, metadata.HardwareName,
                    metadata.HardwareType, metadata.SensorName, metadata.SensorType, value, metadata.Unit, metadata.Source));
            }
        }

        foreach ((string diskId, TemperatureSampleAccumulator history) in _storageTemperatureHistory)
        {
            StorageDiskInfo? disk = _snapshot?.Disks.FirstOrDefault(item =>
                item.Id.Equals(diskId, StringComparison.OrdinalIgnoreCase));
            foreach (TemperatureAccumulatorSample sample in history.SnapshotSamples())
            {
                samples.Add(new SystemReportSensorSample(sample.CapturedAtUtc, $"storage:{diskId}",
                    disk?.Model ?? "Disco", "Disk", "Temperatura", "Temperature", sample.TemperatureC,
                    "°C", sample.Source ?? "Windows Storage / SMART"));
            }
        }

        return samples.OrderBy(sample => sample.CapturedAtUtc).TakeLast(5000).ToArray();
    }

    private void UpdateHardwareSensorView()
    {
        if (_sensorStatusText is null || _sensorReadingsPanel is null) return;
        HardwareSensorSnapshot? snapshot = _latestHardwareSensors;
        _sensorStatusText.Text = snapshot?.Status ?? "Aguardando a primeira leitura. Nenhum valor foi inferido.";
        if (snapshot is { Diagnostics.Count: > 0 })
            _sensorStatusText.Text += Environment.NewLine + string.Join(Environment.NewLine, snapshot.Diagnostics.Take(3));
        if (snapshot is not null && WindowsSensorSupportDiagnostics.DescribeCpuTemperature(snapshot) is string cpuDiagnostic)
            _sensorStatusText.Text += Environment.NewLine + cpuDiagnostic;
        if (snapshot is null)
        {
            _sensorReadingsPanel.Children.Clear();
            AddSensorNotice("Aguardando sensores", "A coleta começa automaticamente e não bloqueia a interface.");
            return;
        }

        string selectedHardware = _sensorHardwareFilter?.SelectedItem as string ?? "Todos";
        string selectedTypeLabel = _sensorTypeFilter?.SelectedItem as string ?? "Todos";
        var hardwareOptions = new[] { "Todos" }.Concat(snapshot.Readings.Select(x => x.HardwareName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)).ToArray();
        var typeOptions = new[] { "Todos" }.Concat(snapshot.Readings.Select(x => x.SensorType).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => HardwareSensorPresentation.SensorTypeLabel(x), StringComparer.CurrentCultureIgnoreCase)
            .Select(HardwareSensorPresentation.SensorTypeLabel)).ToArray();
        _updatingSensorFilters = true;
        try
        {
            SetSensorOptions(_sensorHardwareFilter, hardwareOptions, selectedHardware);
            SetSensorOptions(_sensorTypeFilter, typeOptions, selectedTypeLabel);
        }
        finally { _updatingSensorFilters = false; }
        selectedHardware = _sensorHardwareFilter?.SelectedItem as string ?? "Todos";
        selectedTypeLabel = _sensorTypeFilter?.SelectedItem as string ?? "Todos";
        string? rawType = selectedTypeLabel == "Todos"
            ? null
            : snapshot.Readings.FirstOrDefault(x => HardwareSensorPresentation.SensorTypeLabel(x.SensorType) == selectedTypeLabel)?.SensorType;
        IReadOnlyList<HardwareSensorReading> filtered = HardwareSensorPresentation.Filter(snapshot, selectedHardware, rawType);

        var graphOptions = filtered.Where(x => x.Value is double value && double.IsFinite(value))
            .Select(x => new SensorGraphOption(x.Id, $"{HardwareSensorPresentation.HardwareTypeLabel(x.HardwareType)} · {x.HardwareName} · {HardwareSensorPresentation.SensorTypeLabel(x.SensorType)}: {x.SensorName}"))
            .ToArray();
        _updatingSensorFilters = true;
        try
        {
            string? graphId = _selectedSensorId ?? (_sensorGraphPicker?.SelectedValue as string);
            if (_sensorGraphPicker is not null)
            {
                _sensorGraphPicker.ItemsSource = graphOptions;
                _sensorGraphPicker.DisplayMemberPath = nameof(SensorGraphOption.Label);
                _sensorGraphPicker.SelectedValuePath = nameof(SensorGraphOption.Id);
                if (graphOptions.Length > 0)
                {
                    if (!graphOptions.Any(x => x.Id == graphId)) graphId = graphOptions[0].Id;
                    _sensorGraphPicker.SelectedValue = graphId;
                }
                else
                {
                    _sensorGraphPicker.SelectedIndex = -1;
                    graphId = null;
                }
            }
            _selectedSensorId = graphId;
        }
        finally { _updatingSensorFilters = false; }

        _sensorReadingsPanel.Children.Clear();
        if (filtered.Count == 0)
        {
            AddSensorNotice("Nenhuma leitura neste filtro", snapshot.Readings.Count == 0
                ? "O provedor não encontrou sensores. Consulte o status acima; ausência de leitura não confirma saúde do hardware."
                : "Tente outro componente ou tipo de leitura. Os sensores ausentes não recebem valores estimados.");
        }
        else
        {
            foreach (HardwareSensorReading reading in filtered)
            {
                var rowContent = new StackPanel();
                rowContent.Children.Add(new TextBlock
                {
                    Text = $"{reading.SensorName} · {HardwareSensorPresentation.SensorTypeLabel(reading.SensorType)}",
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("TextPrimary"),
                    TextWrapping = TextWrapping.Wrap
                });
                rowContent.Children.Add(new TextBlock
                {
                    Text = $"{HardwareSensorPresentation.FormatValue(reading.Value, reading.Unit)} · {reading.HardwareName} · {reading.Source} · {reading.CapturedAtUtc.ToLocalTime():HH:mm:ss}",
                    Foreground = (Brush)FindResource("TextMuted"),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap
                });
                if (string.Equals(reading.SensorType, "Temperature", StringComparison.OrdinalIgnoreCase) &&
                    reading.Value is double currentTemperature &&
                    _sensorHistory.TryGetValue(reading.Id, out Queue<(DateTimeOffset CapturedAtUtc, double Value)>? temperatureHistory) &&
                    TemperatureSampleSummaryPolicy.Summarize(temperatureHistory.Select(sample => sample.Value), currentTemperature) is TemperatureSampleSummary temperatureSummary)
                {
                    rowContent.Children.Add(new TextBlock
                    {
                        Text = $"Máxima {temperatureSummary.MaximumC:0.#} {reading.Unit} · média {temperatureSummary.AverageC:0.#} {reading.Unit} · {TemperatureSampleSummaryPolicy.FormatSampleCount(temperatureSummary.SampleCount)} reais (janela de até 60 s)",
                        Foreground = (Brush)FindResource("TextMuted"),
                        FontSize = 11,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                if (!string.IsNullOrWhiteSpace(reading.QualityNote))
                {
                    rowContent.Children.Add(new TextBlock
                    {
                        Text = reading.QualityNote,
                        Foreground = (Brush)FindResource("WarningBrush"),
                        FontSize = 11,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                var row = new Button
                {
                    Content = rowContent,
                    Style = (Style)FindResource("SecondaryBtn"),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 0, 0, 6),
                    Padding = new Thickness(10),
                    ToolTip = "Selecionar este sensor para o gráfico de histórico."
                };
                row.Click += (_, _) =>
                {
                    _selectedSensorId = reading.Id;
                    if (_sensorGraphPicker is not null) _sensorGraphPicker.SelectedValue = reading.Id;
                    DrawSelectedSensorHistory();
                };
                _sensorReadingsPanel.Children.Add(row);
            }
        }
        DrawSelectedSensorHistory();
    }

    private static void SetSensorOptions(ComboBox? combo, IReadOnlyList<string> options, string? selected)
    {
        if (combo is null) return;
        bool same = combo.Items.Count == options.Count && combo.Items.Cast<object>().Select(x => x.ToString()).SequenceEqual(options);
        if (!same) combo.ItemsSource = options;
        combo.SelectedItem = selected is not null && options.Contains(selected) ? selected : options.FirstOrDefault();
    }

    private void AddSensorNotice(string title, string body)
    {
        if (_sensorReadingsPanel is null) return;
        var border = new Border
        {
            Background = (Brush)FindResource("BgPanel"),
            BorderBrush = (Brush)FindResource("BorderSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 8)
        };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("AccentPrimary"), Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(new TextBlock { Text = body, Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap });
        border.Child = panel;
        _sensorReadingsPanel.Children.Add(border);
    }

    private void DrawSelectedSensorHistory()
    {
        if (_sensorHistoryCanvas is null || _sensorGraphSummaryText is null) return;
        Canvas canvas = _sensorHistoryCanvas;
        canvas.Children.Clear();
        Queue<(DateTimeOffset CapturedAtUtc, double Value)>? history = null;
        bool hasHistory = !string.IsNullOrEmpty(_selectedSensorId) && _sensorHistory.TryGetValue(_selectedSensorId, out history);
        if (!hasHistory || history is null || history.Count < 2)
        {
            _sensorGraphSummaryText.Text = history is { Count: 1 }
                ? "1 amostra disponível; aguardando outra leitura real para desenhar a linha."
                : "Selecione um sensor com valores disponíveis. O histórico começa ao abrir esta tela e não inclui dados anteriores.";
            return;
        }

        HardwareSensorReading? selected = _latestHardwareSensors?.Readings.FirstOrDefault(x => x.Id == _selectedSensorId);
        var samples = history.ToArray();
        HardwareSensorGraphRange? graphRange = HardwareSensorPresentation.CreateGraphRange(
            samples.Select(sample => sample.Value), selected?.SensorType ?? string.Empty);
        if (graphRange is not HardwareSensorGraphRange range)
        {
            _sensorGraphSummaryText.Text = "Valores não finitos; o gráfico foi ocultado para não mostrar dados inválidos.";
            return;
        }

        if (string.Equals(selected?.SensorType, "Temperature", StringComparison.OrdinalIgnoreCase) &&
            TemperatureSampleSummaryPolicy.Summarize(samples.Select(sample => sample.Value), samples[^1].Value) is TemperatureSampleSummary temperatureSummary)
        {
            _sensorGraphSummaryText.Text = $"{selected?.SensorName ?? "Sensor"} · atual {temperatureSummary.CurrentC:0.#} {selected?.Unit} · máxima {temperatureSummary.MaximumC:0.#} {selected?.Unit} · média {temperatureSummary.AverageC:0.#} {selected?.Unit} · {TemperatureSampleSummaryPolicy.FormatSampleCount(temperatureSummary.SampleCount)} reais";
        }
        else
        {
            _sensorGraphSummaryText.Text = $"{selected?.SensorName ?? "Sensor"} · mín. {HardwareSensorPresentation.FormatValue(range.DataMinimum, selected?.Unit ?? string.Empty)} · máx. {HardwareSensorPresentation.FormatValue(range.DataMaximum, selected?.Unit ?? string.Empty)} · {samples.Length} amostras reais";
        }
        double width = canvas.ActualWidth > 100 ? canvas.ActualWidth : Math.Max(420, WorkspacePanel.ActualWidth - 40);
        double height = canvas.ActualHeight > 50 ? canvas.ActualHeight : 150;
        const double horizontalPadding = 10;
        const double verticalPadding = 12;
        for (int line = 1; line <= 3; line++)
        {
            double y = verticalPadding + (height - (verticalPadding * 2)) * line / 4d;
            canvas.Children.Add(new Line { X1 = horizontalPadding, X2 = width - horizontalPadding, Y1 = y, Y2 = y, Stroke = (Brush)FindResource("BorderSubtle"), StrokeThickness = 1 });
        }
        var points = new PointCollection();
        for (int i = 0; i < samples.Length; i++)
        {
            double x = horizontalPadding + (width - horizontalPadding * 2) * i / Math.Max(1, samples.Length - 1);
            double y = height - verticalPadding - (samples[i].Value - range.AxisMinimum) /
                (range.AxisMaximum - range.AxisMinimum) * (height - verticalPadding * 2);
            points.Add(new Point(x, y));
        }
        canvas.Children.Add(new Polyline { Points = points, Stroke = (Brush)FindResource("AccentPrimary"), StrokeThickness = 2, SnapsToDevicePixels = true });
    }

    private sealed record SensorGraphOption(string Id, string Label);

    private ConsultationPerformanceEvidence? GetLatestConsultationPerformanceEvidence()
    {
        FrameRunStats? run = _candidateRuns.Concat(_baselineRuns).Concat(_unassignedPerformanceRuns)
            .OrderByDescending(candidate => candidate.CapturedAtUtc).FirstOrDefault();
        if (run is null) return null;

        BottleneckAssessment assessment = BottleneckAnalyzer.AnalyzePresentMon(run);
        return new ConsultationPerformanceEvidence(run.CapturedAtUtc, run.ProcessName ?? run.FileName,
            assessment.Classification, assessment.Confidence, assessment.Evidence,
            assessment.Recommendation, assessment.Limitation);
    }

    private void RenderAiSpecialistView(SystemSnapshot snap)
    {
        AddHeader("Consultor local",
            "Orientações por regras locais e dados deste computador. Não é IA generativa, não usa servidor e não altera o Windows.");
        WorkspacePanel.Children.Add(new TextBlock
        {
            Text = "Sua pergunta",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimary"),
            Margin = new Thickness(0, 0, 0, 5)
        });

        var txtQ = new TextBox
        {
            Text = _aiQuestion,
            Style = (Style)FindResource("ModernTextBox"),
            MinHeight = 58,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 0, 0, 8)
        };
        WorkspacePanel.Children.Add(txtQ);
        txtQ.TextChanged += (_, _) =>
        {
            _aiQuestion = txtQ.Text;
            _aiFocusItemId = null;
            _aiReport = null;
            _aiError = null;
        };

        async Task RunConsultationAsync()
        {
            _aiQuestion = txtQ.Text.Trim();
            if (_aiQuestion.Length == 0)
            {
                _aiReport = null;
                _aiError = "Escreva uma pergunta para iniciar a consulta.";
            }
            else
            {
                bool needsSensors = new[] { "gargalo", "temperatura", "sensor", "fps", "desempenho", "upgrade", "cpu", "gpu" }
                    .Any(term => _aiQuestion.Contains(term, StringComparison.OrdinalIgnoreCase));
                if (needsSensors && (_latestHardwareSensors is null || DateTimeOffset.UtcNow - _latestHardwareSensors.CapturedAtUtc > TimeSpan.FromSeconds(15)))
                    await RefreshHardwareSensorsNowAsync(retry: false);

                try
                {
                    _aiReport = IntelligenceEngine.ConsultHardwareSpecialist(snap, _aiQuestion, _aiFocusItemId, _memorySnapshot,
                        _latestHardwareSensors, GetLatestConsultationPerformanceEvidence());
                    _aiError = null;
                    AppendLog("[Consultor local] Análise concluída com o inventário deste computador; nenhuma alteração foi feita.");
                }
                catch (Exception ex)
                {
                    _aiReport = null;
                    _aiError = "Não foi possível concluir a consulta. Atualize o inventário e tente novamente.";
                    AppendLog($"[Consultor local] Consulta não concluída ({ex.GetType().Name}).");
                }
            }
            RenderActiveSection();
        }

        txtQ.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                e.Handled = true;
                await RunConsultationAsync();
            }
        };

        var btnAsk = new Button
        {
            Content = "Consultar",
            Style = (Style)FindResource("PrimaryBtn"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 14),
            ToolTip = "Gera uma orientação usando apenas o inventário local."
        };
        btnAsk.Click += async (_, _) => await RunConsultationAsync();
        WorkspacePanel.Children.Add(btnAsk);

        var suggestedQuestions = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (string sampleQuestion in new[]
        {
            "Meu PC tem algum gargalo?",
            "Como testo CPU e placa de vídeo?",
            "A memória RAM pode limitar meus jogos?",
            "Como verifico temperaturas e clocks?",
            "Como comparo FPS e travamentos?",
            "Qual peça devo atualizar primeiro?",
            "Meu disco informa saúde ou temperatura?",
            "Por que um sensor não aparece?",
            "Meu PC demora para iniciar, o que posso verificar?",
            "Como investigar travamentos e tela azul?"
        })
        {
            var suggestion = new Button
            {
                Content = sampleQuestion,
                Style = (Style)FindResource("SecondaryBtn"),
                Margin = new Thickness(0, 0, 6, 6)
            };
            suggestion.Click += async (_, _) =>
            {
                txtQ.Text = sampleQuestion;
                _aiFocusItemId = null;
                await RunConsultationAsync();
            };
            suggestedQuestions.Children.Add(suggestion);
        }
        WorkspacePanel.Children.Add(suggestedQuestions);

        IntelligenceEngine.AiConsultationReport report;
        try
        {
            report = _aiReport ?? IntelligenceEngine.ConsultHardwareSpecialist(snap, _aiQuestion, _aiFocusItemId, _memorySnapshot,
                _latestHardwareSensors, GetLatestConsultationPerformanceEvidence());
        }
        catch (Exception ex)
        {
            _aiError ??= "Não foi possível ler as recomendações locais. Atualize o inventário e tente novamente.";
            AppendLog($"[Consultor local] Falha ao montar a análise ({ex.GetType().Name}).");
            report = new IntelligenceEngine.AiConsultationReport(
                "Consulta indisponível.", "", "", Array.Empty<IntelligenceEngine.AiCommandBreakdown>(),
                Array.Empty<string>(), Array.Empty<string>(), Array.Empty<IntelligenceEngine.AiHardwareFinding>());
        }

        string response = _aiError ?? report.Summary;
        if (_aiError is null && !string.IsNullOrWhiteSpace(_aiQuestion))
            response = $"Pergunta: {_aiQuestion}\n\n{response}";
        AddSectionCard("Resposta", response);

        if (_aiError is null)
        {
            foreach (var finding in report.HardwareFindings)
            {
                AddSectionCard(finding.Title, finding.Observation);
                AddExpandableSection("Como testar com segurança",
                    "Faça uma comparação repetível e mude uma variável por vez.",
                    finding.HowToTest);
            }

            foreach (var item in report.CommandBreakdowns)
            {
                AddSectionCard(item.DisplayTitle,
                    $"{item.WhatItDoes}\n\nBenefício possível: {item.ExpectedBenefit}\n" +
                    $"Ponto de atenção: {item.Risks}\nCompatibilidade: {item.CompatibilityWithThisPc}");
                AddExpandableSection("Ver detalhes técnicos e como desfazer",
                    "Essas informações ficam recolhidas para deixar a orientação mais simples.",
                    $"Configuração: {item.CommandOrKey}\nO que muda: {item.WhatItModifies}\n" +
                    $"Evidência: {item.EvidenceAndBasis}\nComo desfazer: {item.HowToRevert}");
            }

            AddExpandableSection("Próximos passos e o que evitar",
                "Orientações gerais para este computador.",
                "Sugestões:\n" + string.Join("\n", report.RecommendedNextSteps.Select(s => $"• {s}")) +
                "\n\nEvite:\n" + string.Join("\n", report.AvoidList.Select(s => $"• {s}")));
            AddExpandableSection("Como a análise foi feita",
                "O consultor usa regras locais e não executa alterações.",
                $"{report.ScientificVsHypothesisNote}\n\n{report.SafetyBoundaryNotice}");
        }
    }

    private static string FormatComparisonSummary(ComparisonReport comparison)
    {
        if (comparison.Blocked)
        {
            return $"Comparação bloqueada: {comparison.BlockReason ?? "as condições não permitem comparar estes grupos."}";
        }

        const int minimumRuns = StatisticalComparator.MinimumRunsPerMetric;
        var lines = comparison.Metrics.Select(metric =>
        {
            if (metric.SampleCountA < minimumRuns || metric.SampleCountB < minimumRuns)
            {
                return $"• {metric.MetricName}: resultado inconclusivo; N A={metric.SampleCountA}, N B={metric.SampleCountB} (mínimo {minimumRuns} em cada grupo).";
            }

            return $"• {metric.MetricName}: A={metric.BaselineMedian} {metric.Unit} → B={metric.CandidateMedian} {metric.Unit} " +
                   $"(Δ {metric.DeltaPercent:0.##}%) | IC95=[{metric.Ci95Lower?.ToString("0.###") ?? "-"}, {metric.Ci95Upper?.ToString("0.###") ?? "-"}] → {metric.Classification}";
        });

        string summary = $"Veredito global: {comparison.OverallVerdict}\n" + string.Join("\n", lines);
        if (comparison.Warnings.Count > 0)
        {
            summary += "\nAvisos: " + string.Join(" · ", comparison.Warnings);
        }

        return summary;
    }

    private static string ComparisonResultForPeople(ComparisonReport comparison)
    {
        if (comparison.Blocked)
            return $"Não foi possível comparar estas capturas. {comparison.BlockReason ?? "Confira os grupos e as condições de teste."}";

        return comparison.OverallVerdict switch
        {
            "Ganho comprovado" => "As medições indicam melhora consistente nas métricas comparadas. Isso não prova que uma única alteração causou o resultado.",
            "Ganho provável / borderline" => "Há um sinal de melhora, mas a variação ainda pede cautela. Repita as capturas antes de decidir.",
            "Sem diferença relevante" => "As medições não mostram diferença relevante neste conjunto de testes.",
            "Amostra insuficiente" => "Ainda não há capturas válidas suficientes em cada grupo para concluir.",
            _ => $"Resultado: {comparison.OverallVerdict}. Confira os detalhes antes de tirar uma conclusão."
        };
    }

    private void ImportPresentMonCsv(List<FrameRunStats> targetList, string groupName)
    {
        var dlg = new OpenFileDialog
        {
            Title = $"Selecionar CSV(s) PresentMon — {groupName}",
            Filter = "Arquivos CSV (*.csv)|*.csv",
            Multiselect = true
        };
        if (dlg.ShowDialog() != true) return;
        _manualBenchmarkConditionConfirmed = false;
        _lastComparison = null;

        foreach (string file in dlg.FileNames)
        {
            try
            {
                var stats = PresentMonCsvParser.Parse(File.ReadAllText(file), Path.GetFileName(file));
                var allSavedRuns = _unassignedPerformanceRuns.Concat(_baselineRuns).Concat(_candidateRuns);
                if (allSavedRuns.Any(x => string.Equals(x.SourceSha256, stats.SourceSha256, StringComparison.OrdinalIgnoreCase)))
                {
                    AppendLog($"[PerfLab] {Path.GetFileName(file)} não foi importado: esta captura já está no histórico.");
                    continue;
                }
                var grouped = stats with { GroupName = groupName };
                targetList.Add(grouped);
                if (_performanceHistoryError is null)
                {
                    try { BenchmarkHistoryStore.SaveRuns(_unassignedPerformanceRuns.Concat(_baselineRuns).Concat(_candidateRuns).OrderBy(x => x.CapturedAtUtc).ToArray()); }
                    catch (Exception saveEx) { _performanceHistoryError = $"Medição carregada, mas o histórico não foi salvo ({saveEx.GetType().Name})."; }
                }
                AppendLog($"[PerfLab] {groupName}: {stats.FileName} — {stats.AvgFps} FPS médios, 1% Low {stats.OnePercentLowFps} FPS, 0,1% Low {stats.PointOnePercentLowFps} FPS, Stutter {stats.StutterPct}%");
            }
            catch (Exception ex)
            {
                AppendLog($"[Erro CSV] {Path.GetFileName(file)}: {ex.Message}");
            }
        }
        RenderActiveSection();
    }

    private void ExportPerformanceHistory()
    {
        var runs = _unassignedPerformanceRuns.Concat(_baselineRuns).Concat(_candidateRuns)
            .OrderBy(x => x.CapturedAtUtc).ToArray();
        if (runs.Length == 0)
        {
            AppendLog("[PerfLab] Não há medições PresentMon para exportar.");
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "Exportar medições PresentMon",
            Filter = "Arquivo CSV (*.csv)|*.csv",
            FileName = $"ProjectThalita-desempenho-{DateTime.Now:yyyyMMdd-HHmm}.csv"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, PresentMonHistoryCsvExporter.Serialize(runs), new UTF8Encoding(false));
            AppendLog("[PerfLab] Medições PresentMon exportadas em CSV.");
        }
        catch (Exception ex)
        {
            AppendLog($"[Erro PerfLab] Não foi possível exportar as medições ({ex.GetType().Name}).");
        }
    }

    private void AddSubTabBar((string Id, string Label)[] tabs, string current, Action<string> onSelect)
    {
        var bar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        foreach (var (id, label) in tabs)
        {
            var btn = new Button
            {
                Content = T(label),
                Style = (Style)FindResource(current == id ? "PrimaryBtn" : "SecondaryBtn"),
                Margin = new Thickness(0, 0, 6, 6)
            };
            btn.Click += (_, _) => onSelect(id);
            bar.Children.Add(btn);
        }
        WorkspacePanel.Children.Add(bar);
    }

    private void AddHeader(string title, string subtitle)
    {
        WorkspacePanel.Children.Add(new TextBlock
        {
            Text = T(title),
            FontSize = 19,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextPrimary"),
            Margin = new Thickness(0, 0, 0, 4)
        });
        WorkspacePanel.Children.Add(new TextBlock
        {
            Text = T(subtitle),
            FontSize = 12.5,
            Foreground = (Brush)FindResource("TextMuted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14)
        });
    }

    private void AddExpandableSection(string title, string summary, string details) =>
        AddExpandableSection(title, summary, new TextBlock
        {
            Text = T(details),
            FontSize = 12,
            Foreground = (Brush)FindResource("TextPrimary"),
            TextWrapping = TextWrapping.Wrap
        });

    private void AddExpandableSection(string title, string summary, UIElement details)
    {
        var border = new Border
        {
            Background = (Brush)FindResource("BgPanel"),
            BorderBrush = (Brush)FindResource("BorderSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(14),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = T(title),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4)
        });
        stack.Children.Add(new TextBlock
        {
            Text = T(summary),
            FontSize = 12,
            Foreground = (Brush)FindResource("TextMuted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        });
        var expander = new Expander
        {
            Header = T("Entender detalhes"),
            IsExpanded = false,
            Foreground = (Brush)FindResource("TextMuted"),
            Content = new Border
            {
                Background = (Brush)FindResource("BgDeep"),
                BorderBrush = (Brush)FindResource("BorderSubtle"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 6, 0, 0),
                Child = details
            }
        };
        stack.Children.Add(expander);
        border.Child = stack;
        WorkspacePanel.Children.Add(border);
    }

    private void AddExpandableActionCard(string title, string summary, string details, string buttonText, Func<Task>? onClick)
    {
        var border = new Border
        {
            Background = (Brush)FindResource("BgPanel"),
            BorderBrush = (Brush)FindResource("BorderSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(14),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4)
        });
        stack.Children.Add(new TextBlock
        {
            Text = summary, FontSize = 12, Foreground = (Brush)FindResource("TextMuted"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6)
        });
        stack.Children.Add(new Expander
        {
            Header = "Entender riscos e detalhes",
            IsExpanded = false,
            Foreground = (Brush)FindResource("TextMuted"),
            Content = new Border
            {
                Background = (Brush)FindResource("BgDeep"),
                BorderBrush = (Brush)FindResource("BorderSubtle"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12), Margin = new Thickness(0, 6, 0, 8),
                Child = new TextBlock
                {
                    Text = details, FontSize = 12,
                    Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap
                }
            }
        });
        var button = new Button
        {
            Content = buttonText,
            Style = (Style)FindResource(onClick is null ? "SecondaryBtn" : "PrimaryBtn"),
            IsEnabled = onClick is not null,
            HorizontalAlignment = HorizontalAlignment.Left,
            ToolTip = onClick is null ? "Esta ação não está disponível nesta versão ou neste computador." : null
        };
        if (onClick is not null) BindAsyncButton(button, buttonText, onClick);
        stack.Children.Add(button);
        border.Child = stack;
        WorkspacePanel.Children.Add(border);
    }

    private static string GoalProfileLabel(GoalProfile profile) => profile switch
    {
        GoalProfile.ProdutividadeEstavel => "Trabalho estável",
        GoalProfile.MaximumFps => "Priorizar FPS",
        GoalProfile.CompetitiveLowLatency => "Reduzir latência",
        GoalProfile.CompetitiveVrr => "Equilibrar fluidez e VRR",
        _ => profile.ToString()
    };

    private static GoalProfile GetGoalProfile(WizardGoal goal) => goal switch
    {
        WizardGoal.GamingCompetitivo => GoalProfile.MaximumFps,
        WizardGoal.BaixaLatencia => GoalProfile.CompetitiveLowLatency,
        WizardGoal.Equilibrado => GoalProfile.CompetitiveVrr,
        _ => GoalProfile.ProdutividadeEstavel
    };

    private static string WizardGoalLabel(WizardGoal goal) => goal switch
    {
        WizardGoal.GamingCompetitivo => "Jogos competitivos",
        WizardGoal.BaixaLatencia => "Menor latência",
        WizardGoal.Equilibrado => "Uso equilibrado",
        WizardGoal.ProdutividadeEstavel => "Produtividade e estabilidade",
        WizardGoal.LimpezaSeguro => "Limpeza segura",
        _ => goal.ToString()
    };

    private static string PreflightSeverityLabel(PreflightSeverity severity) => severity switch
    {
        PreflightSeverity.Normal => "Sem alertas detectados",
        PreflightSeverity.Attention => "Atenção necessária",
        PreflightSeverity.Critical => "Risco crítico detectado",
        PreflightSeverity.Threat => "Ameaça ativa detectada",
        _ => "Estado desconhecido"
    };

    private static string NetworkProfileLabel(IntelligenceEngine.NetworkContextProfile profile) => profile switch
    {
        IntelligenceEngine.NetworkContextProfile.JogosCompetitivosCabo => "Jogos competitivos no cabo",
        IntelligenceEngine.NetworkContextProfile.JogosWifi => "Jogos no Wi-Fi",
        IntelligenceEngine.NetworkContextProfile.StreamingUpload => "Transmissão ao vivo",
        IntelligenceEngine.NetworkContextProfile.DownloadEstabilidade => "Downloads estáveis",
        IntelligenceEngine.NetworkContextProfile.BaixaLatencia => "Investigar latência",
        IntelligenceEngine.NetworkContextProfile.DiagnosticoProblema => "Diagnosticar problema",
        _ => profile.ToString()
    };

    private static string FormatLatency(double? milliseconds) =>
        !milliseconds.HasValue || !double.IsFinite(milliseconds.Value) || milliseconds.Value < 0
            ? "indisponível"
            : milliseconds.Value < 1
                ? "<1"
                : milliseconds.Value.ToString("0.0");

    private static string FormatOptionalPercent(double? value) =>
        value.HasValue ? $"{value.Value:0.0}%" : "indisponível";

    private static string OptionalOnOff(bool? value) => value switch
    {
        true => "ativada",
        false => "desativada",
        null => "indisponível"
    };

    private void AddSectionCard(string title, string body)
    {
        var border = new Border
        {
            Background = (Brush)FindResource("BgPanel"),
            BorderBrush = (Brush)FindResource("BorderSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock
        {
            Text = T(title),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("AccentPrimary"),
            Margin = new Thickness(0, 0, 0, 6)
        });
        sp.Children.Add(new TextBlock
        {
            Text = T(body),
            FontSize = 12.5,
            Foreground = (Brush)FindResource("TextPrimary"),
            TextWrapping = TextWrapping.Wrap
        });
        border.Child = sp;
        WorkspacePanel.Children.Add(border);
    }

    private void AddSectionCardWithButton(string title, string body, string btnText, Func<Task>? onClick)
    {
        var border = new Border
        {
            Background = (Brush)FindResource("BgPanel"),
            BorderBrush = (Brush)FindResource("BorderSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = T(title), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("TextPrimary"), Margin = new Thickness(0, 0, 0, 4) });
        sp.Children.Add(new TextBlock { Text = T(body), FontSize = 12, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });

        var btn = new Button
        {
            Content = T(btnText),
            Style = (Style)FindResource(onClick is null ? "SecondaryBtn" : "PrimaryBtn"),
            IsEnabled = onClick is not null,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        if (onClick is not null) BindAsyncButton(btn, btnText, onClick);
        sp.Children.Add(btn);
        border.Child = sp;
        WorkspacePanel.Children.Add(border);
    }

    private void AddActionButton(string label, Action onClick)
    {
        var btn = new Button
        {
            Content = T(label),
            Style = (Style)FindResource("PrimaryBtn"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 10)
        };
        btn.Click += (_, _) =>
        {
            if (!btn.IsEnabled) return;
            btn.IsEnabled = false;
            try { onClick(); }
            catch (Exception ex)
            {
                AppendLog($"[Erro] {label}: {ex}");
                TxtLockStatus.Text = $"Não foi possível concluir “{label}”. Consulte o histórico.";
            }
            finally
            {
                if (WorkspacePanel.Children.Contains(btn)) btn.IsEnabled = true;
            }
        };
        WorkspacePanel.Children.Add(btn);
    }

    private void AddAsyncActionButton(string label, Func<Task> onClick)
    {
        var btn = new Button
        {
            Content = T(label),
            Style = (Style)FindResource("PrimaryBtn"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 10)
        };
        BindAsyncButton(btn, label, onClick);
        WorkspacePanel.Children.Add(btn);
    }

    private void BindAsyncButton(Button btn, string label, Func<Task> onClick)
    {
        btn.Click += async (_, _) =>
        {
            if (!btn.IsEnabled) return;
            btn.IsEnabled = false;
            try { await onClick(); }
            catch (Exception ex)
            {
                AppendLog($"[Erro] {label}: {ex}");
                TxtLockStatus.Text = $"Não foi possível concluir “{label}”. Consulte o histórico.";
            }
            finally { btn.IsEnabled = true; }
        };
    }
}

