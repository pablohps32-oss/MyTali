using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Thalita.Core;
using Thalita.PerformanceLab;
using Thalita.WindowsIntegration;

namespace Thalita.UI;

[Flags]
internal enum OverlayReadouts { None = 0, CpuUsage = 1, CpuTemperature = 2, Memory = 4, Gpu = 8 }

internal enum OverlayAnchor { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>A passive, click-through overlay for a selected windowed or borderless app.</summary>
internal sealed class GamePerformanceOverlayWindow : Window
{
    private const int HotkeyId = 0x4D54;
    private const int WmHotkey = 0x0312;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private static readonly IntPtr HwndTopmost = new(-1);

    private readonly int _targetProcessId;
    private readonly string _targetProcessName;
    private readonly long _targetCreationTimeFileTimeUtc;
    private readonly OverlayAnchor _anchor;
    private readonly Action<string>? _statusChanged;
    private readonly Func<Task<HardwareSensorSnapshot?>> _readHardwareSensors;
    private readonly PresentMonLiveCaptureOptions? _liveCaptureOptions;
    private readonly WindowsPerformanceMetricsCollector _metricsCollector = new();
    private readonly Dictionary<string, TemperatureSampleAccumulator> _gpuTemperatureHistory = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly TextBlock _metricsText;
    private readonly TextBlock _cpuTemperatureText;
    private OverlayReadouts _readouts;
    private readonly TextBlock _frameRateText;
    private readonly TextBlock _gpuText;
    private readonly TextBlock _detailText;
    private CancellationTokenSource? _liveCaptureCts;
    private Task? _liveCaptureTask;
    private PresentMonLiveFrameMetrics? _latestLiveFrameMetrics;
    private string? _liveCaptureError;
    private HwndSource? _source;
    private DateTimeOffset _lastMetricsAtUtc;
    private bool _metricsBusy;
    private bool _enabled = true;
    private bool _hotkeyRegistered;
    private bool _closed;
    private bool? _lastShown;
    private string? _lastStatus;

    public GamePerformanceOverlayWindow(int targetProcessId, string targetProcessName, long targetCreationTimeFileTimeUtc, double opacity,
        OverlayAnchor anchor, OverlayReadouts readouts, Func<Task<HardwareSensorSnapshot?>> readHardwareSensors,
        Action<string>? statusChanged = null, PresentMonLiveCaptureOptions? liveCaptureOptions = null)
    {
        _targetProcessId = targetProcessId;
        _targetProcessName = string.IsNullOrWhiteSpace(targetProcessName) ? "Programa selecionado" : targetProcessName;
        _targetCreationTimeFileTimeUtc = targetCreationTimeFileTimeUtc;
        _anchor = anchor;
        _readHardwareSensors = readHardwareSensors ?? throw new ArgumentNullException(nameof(readHardwareSensors));
        _statusChanged = statusChanged;
        _liveCaptureOptions = liveCaptureOptions;

        Title = "My Tali — sobreposição de desempenho";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        Left = -32000;
        Top = -32000;
        SizeToContent = SizeToContent.WidthAndHeight;
        Opacity = Math.Clamp(opacity, 0.35, 1.0);

        _metricsText = new TextBlock
        {
            Text = "CPU do sistema: aguardando · RAM: aguardando",
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            Margin = new Thickness(0, 7, 0, 4)
        };
        _cpuTemperatureText = new TextBlock
        {
            Text = "Temperatura da CPU: aguardando sensor.",
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4)
        };
        _frameRateText = new TextBlock
        {
            Text = liveCaptureOptions is null ? "FPS / frametime: captura desativada" : "FPS / frametime: aguardando PresentMon…",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(233, 226, 250)),
            Margin = new Thickness(0, 0, 0, 4)
        };
        _gpuText = new TextBlock
        {
            Text = "GPU: aguardando leitura de sensores…",
            FontSize = 12.5,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4)
        };
        _detailText = new TextBlock
        {
            Text = "FPS e frametime: indisponíveis nesta sobreposição.",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(221, 213, 242)),
            TextWrapping = TextWrapping.Wrap
        };
        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = $"MY TALI  ·  {_targetProcessName}",
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(197, 174, 255))
        });
        content.Children.Add(_metricsText);
        content.Children.Add(_cpuTemperatureText);
        content.Children.Add(_frameRateText);
        content.Children.Add(_gpuText);
        content.Children.Add(_detailText);
        Content = new Border
        {
            Width = 660,
            Padding = new Thickness(14, 10, 14, 11),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(225, 154, 124, 245)),
            Background = new SolidColorBrush(Color.FromArgb(220, 23, 18, 37)),
            Child = content
        };

        _frameRateText.Visibility = _liveCaptureOptions is null ? Visibility.Collapsed : Visibility.Visible;
        SetReadouts(readouts);
        SourceInitialized += OnSourceInitialized;
        _timer.Tick += OnTimerTick;
    }

    public void Start()
    {
        if (_closed || _timer.IsEnabled) return;
        // Create the HWND and install no-activate/pass-through styles before it can be shown over a game.
        Show();
        Hide();
        if (_source is not null)
        {
            IntPtr style = GetWindowLongPtr(_source.Handle, GwlExStyle);
            SetWindowLongPtr(_source.Handle, GwlExStyle,
                new IntPtr(style.ToInt64() | WsExTransparent | WsExNoActivate | WsExToolWindow));
            _hotkeyRegistered = RegisterHotKey(_source.Handle, HotkeyId, ModControl | ModShift | ModNoRepeat, 0x4F);
        }
        _timer.Start();
        if (_liveCaptureOptions is not null)
        {
            _liveCaptureCts = new CancellationTokenSource();
            _liveCaptureTask = RunLiveCaptureAsync(_liveCaptureOptions, _liveCaptureCts);
        }
        ReportStatus(_hotkeyRegistered
            ? _liveCaptureOptions is null
                ? "Sobreposição iniciada; aguardando o jogo ficar em primeiro plano. Ctrl+Shift+O mostra/oculta."
                : "Sobreposição iniciada com PresentMon; aguardando quadros. Ctrl+Shift+O mostra/oculta."
            : "Sobreposição iniciada; aguardando o jogo. Atalho Ctrl+Shift+O indisponível neste Windows.");
    }

    public void SetOpacity(double opacity) => Opacity = Math.Clamp(opacity, 0.35, 1.0);

    public void SetReadouts(OverlayReadouts readouts)
    {
        _readouts = readouts;
        _metricsText.Visibility = (readouts & (OverlayReadouts.CpuUsage | OverlayReadouts.Memory)) != 0
            ? Visibility.Visible : Visibility.Collapsed;
        _cpuTemperatureText.Visibility = readouts.HasFlag(OverlayReadouts.CpuTemperature) ? Visibility.Visible : Visibility.Collapsed;
        _gpuText.Visibility = readouts.HasFlag(OverlayReadouts.Gpu) ? Visibility.Visible : Visibility.Collapsed;
        _detailText.Visibility = readouts == OverlayReadouts.None ? Visibility.Collapsed : Visibility.Visible;
    }

    public bool IsLivePresentMonCaptureActive => _liveCaptureTask is { IsCompleted: false };

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _timer.Stop();
        _liveCaptureCts?.Cancel();
        if (_hotkeyRegistered && _source is not null) UnregisterHotKey(_source.Handle, HotkeyId);
        if (_source is not null) _source.RemoveHook(WindowProc);
        base.OnClosed(e);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _source?.AddHook(WindowProc);
    }

    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            _enabled = !_enabled;
            if (!_enabled) HideOverlay("Sobreposição oculta pelo atalho.");
            else ReportStatus("Sobreposição reativada; aparecerá quando o jogo estiver em primeiro plano.");
            handled = true;
        }
        return IntPtr.Zero;
    }

    private async void OnTimerTick(object? sender, EventArgs e)
    {
        if (_closed) return;
        IntPtr target = GetTargetWindow();
        bool targetAvailable = target != IntPtr.Zero && IsWindow(target);
        bool minimized = !targetAvailable || IsIconic(target);
        bool foreground = false;
        Rect bounds = default;
        if (targetAvailable && !minimized && GetWindowRect(target, out NativeRect nativeRect))
        {
            bounds = new Rect(nativeRect.Left, nativeRect.Top,
                Math.Max(0, nativeRect.Right - nativeRect.Left), Math.Max(0, nativeRect.Bottom - nativeRect.Top));
            GetWindowThreadProcessId(GetForegroundWindow(), out uint foregroundPid);
            foreground = foregroundPid == (uint)_targetProcessId;
        }

        uint dpi = targetAvailable ? GetDpiForWindow(target) : 96;
        double scale = (dpi == 0 ? 96d : dpi) / 96d;
        int targetWidthDips = (int)Math.Min(int.MaxValue, bounds.Width / scale);
        int targetHeightDips = (int)Math.Min(int.MaxValue, bounds.Height / scale);
        bool shouldShow = OverlayVisibilityPolicy.ShouldShow(
            _enabled, targetAvailable, minimized, foreground, targetWidthDips, targetHeightDips);
        if (!shouldShow)
        {
            string reason = !_enabled ? "oculta pelo atalho" : !targetAvailable ? "janela do programa indisponível"
                : minimized ? "jogo minimizado" : !foreground ? "oculta enquanto outro programa está em primeiro plano"
                : "janela pequena demais para sobrepor";
            HideOverlay($"Sobreposição {reason}.");
            return;
        }

        if (!IsVisible) Show();
        IntPtr overlay = new WindowInteropHelper(this).Handle;
        int margin = (int)Math.Ceiling(12 * scale);
        int width = Math.Min(Math.Max(1, (int)Math.Ceiling(ActualWidth * scale)), Math.Max(1, (int)bounds.Width - margin * 2));
        int height = Math.Min(Math.Max(1, (int)Math.Ceiling(ActualHeight * scale)), Math.Max(1, (int)bounds.Height - margin * 2));
        int x = _anchor is OverlayAnchor.TopRight or OverlayAnchor.BottomRight
            ? (int)bounds.Right - width - margin : (int)bounds.Left + margin;
        int y = _anchor is OverlayAnchor.BottomLeft or OverlayAnchor.BottomRight
            ? (int)bounds.Bottom - height - margin : (int)bounds.Top + margin;
        if (!SetWindowPos(overlay, HwndTopmost, x, y, width, height, SwpNoActivate | SwpShowWindow))
        {
            HideOverlay("não foi possível posicionar a janela nesta tela.");
            return;
        }
        if (_lastShown != true)
        {
            _lastShown = true;
            ReportStatus("Sobreposição visível sobre a janela selecionada. Ctrl+Shift+O mostra/oculta.");
        }

        UpdateFrameRate(DateTimeOffset.UtcNow);
        if (_readouts != OverlayReadouts.None && !_metricsBusy && DateTimeOffset.UtcNow - _lastMetricsAtUtc >= TimeSpan.FromSeconds(1))
        {
            _metricsBusy = true;
            try
            {
                LiveSystemMetrics metrics = await Task.Run(_metricsCollector.Read);
                _lastMetricsAtUtc = metrics.CapturedAtUtc;
                UpdateSystemUsage(metrics);
                if ((_readouts & (OverlayReadouts.CpuTemperature | OverlayReadouts.Gpu)) == 0)
                {
                    _detailText.Text = $"Leitura do Windows · {metrics.CapturedAtUtc.ToLocalTime():HH:mm:ss}";
                    return;
                }

                HardwareSensorSnapshot? sensorSnapshot = await _readHardwareSensors();
                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (sensorSnapshot is not null && now - sensorSnapshot.CapturedAtUtc > TimeSpan.FromSeconds(5))
                    sensorSnapshot = null;
                HardwareSensorReading? cpuTemperature = sensorSnapshot is null
                    ? null : SensorDisplayPolicy.SelectCpuPackageTemperature(sensorSnapshot.Readings, now);
                _cpuTemperatureText.Text = cpuTemperature is null ? "Temperatura da CPU: Indisponível."
                    : $"CPU ({cpuTemperature.SensorName}): {HardwareSensorPresentation.FormatValue(cpuTemperature.Value, cpuTemperature.Unit)}";
                IReadOnlyDictionary<string, TemperatureSampleSummary?> temperatureSummaries =
                    UpdateGpuTemperatureHistory(sensorSnapshot);
                _gpuText.Text = OverlayGpuTelemetry.FormatWithTemperatureSummaries(sensorSnapshot, temperatureSummaries);
                string sensorTime = sensorSnapshot is null
                    ? "indisponível"
                    : sensorSnapshot.CapturedAtUtc.ToLocalTime().ToString("HH:mm:ss");
                _detailText.Text = $"CPU/RAM do Windows e sensores do LibreHardwareMonitor · temperatura de núcleo da GPU · leitura {metrics.CapturedAtUtc.ToLocalTime():HH:mm:ss} / {sensorTime}.";
            }
            catch
            {
                _lastMetricsAtUtc = DateTimeOffset.UtcNow;
                UpdateSystemUsage(null);
                _cpuTemperatureText.Text = "Temperatura da CPU: Indisponível.";
                _gpuText.Text = "GPU: indisponível nesta leitura.";
                _detailText.Text = "O Windows ou o monitor de hardware não forneceu uma leitura nesta amostra.";
            }
            finally { _metricsBusy = false; }
        }
    }

    private void UpdateSystemUsage(LiveSystemMetrics? metrics)
    {
        var usage = new List<string>(2);
        if (_readouts.HasFlag(OverlayReadouts.CpuUsage))
            usage.Add($"CPU do sistema {FormatPercent(metrics?.CpuBusyPercent)}");
        if (_readouts.HasFlag(OverlayReadouts.Memory))
            usage.Add($"RAM {FormatPercent(metrics?.PhysicalMemoryUsedPercent)}");
        _metricsText.Text = string.Join("  ·  ", usage);
    }

    private void UpdateFrameRate(DateTimeOffset now)
    {
        if (_liveCaptureOptions is null) return;

        _frameRateText.Text = _liveCaptureError is not null
            ? $"FPS / frametime indisponíveis · {_liveCaptureError}"
            : _latestLiveFrameMetrics is { } frame && now - frame.CapturedAtUtc <= TimeSpan.FromSeconds(2.5)
                ? $"FPS aprox. {frame.ApproximateFps:0.0} · frametime entre apresentações {frame.LastFrameTimeMs:0.00} ms"
                : "FPS / frametime: aguardando quadros válidos do PresentMon.";
    }

    private IReadOnlyDictionary<string, TemperatureSampleSummary?> UpdateGpuTemperatureHistory(
        HardwareSensorSnapshot? snapshot)
    {
        foreach (HardwareSensorReading reading in OverlayGpuTelemetry.GetTemperatureReadings(snapshot))
        {
            if (reading.Value is not double temperature || !TemperatureSampleSummaryPolicy.IsValid(temperature))
                continue;
            if (!_gpuTemperatureHistory.TryGetValue(reading.Id, out TemperatureSampleAccumulator? history))
                _gpuTemperatureHistory[reading.Id] = history = new TemperatureSampleAccumulator(maximumSamples: Thalita.Core.GpuTemperatureSelector.RecommendedSampleWindow);
            history.TryAdd(reading.CapturedAtUtc, temperature, reading.Source);
        }

        return _gpuTemperatureHistory.ToDictionary(pair => pair.Key, pair => pair.Value.Summarize(),
            StringComparer.OrdinalIgnoreCase);
    }

    private async Task RunLiveCaptureAsync(PresentMonLiveCaptureOptions options, CancellationTokenSource captureCts)
    {
        try
        {
            PresentMonLiveCaptureResult result = await PresentMonLiveCaptureService.CaptureAsync(
                options,
                metrics => PostToUi(() => _latestLiveFrameMetrics = metrics),
                captureCts.Token).ConfigureAwait(false);
            if (!result.Canceled && result.ExitCode != 0)
                PostToUi(() => _liveCaptureError = result.Diagnostic);
            else if (!result.Canceled && result.FramesRead == 0)
                PostToUi(() => _liveCaptureError = "nenhum quadro foi informado; confira se o jogo está apresentando imagens e se ETW está acessível");
            else if (!result.Canceled)
                PostToUi(() => _liveCaptureError = "captura encerrada");
            if (!result.Canceled)
                ReportStatus(result.Diagnostic);
        }
        catch (OperationCanceledException) when (captureCts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            PostToUi(() => _liveCaptureError = $"PresentMon indisponível ({ex.GetType().Name})");
            if (!_closed)
                ReportStatus("FPS/frametime indisponíveis; confira o executável PresentMon e as permissões ETW.");
        }
        finally
        {
            if (ReferenceEquals(_liveCaptureCts, captureCts)) _liveCaptureCts = null;
            captureCts.Dispose();
        }
    }

    private void PostToUi(Action action)
    {
        if (_closed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        try { Dispatcher.BeginInvoke(action); }
        catch (InvalidOperationException) { }
    }

    private IntPtr GetTargetWindow()
    {
        try
        {
            using Process process = Process.GetProcessById(_targetProcessId);
            process.Refresh();
            if (!process.ProcessName.Equals(_targetProcessName, StringComparison.OrdinalIgnoreCase) ||
                process.StartTime.ToUniversalTime().ToFileTimeUtc() != _targetCreationTimeFileTimeUtc)
                return IntPtr.Zero;
            return process.MainWindowHandle;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            return IntPtr.Zero;
        }
    }

    private void HideOverlay(string status)
    {
        if (IsVisible) Hide();
        if (_lastShown != false)
        {
            _lastShown = false;
            ReportStatus(status);
        }
    }

    private void ReportStatus(string status)
    {
        if (string.Equals(_lastStatus, status, StringComparison.Ordinal)) return;
        _lastStatus = status;
        _statusChanged?.Invoke(status);
    }

    private static string FormatPercent(double? value) => value is double number && double.IsFinite(number)
        ? $"{number:0}%" : "indisponível";

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr newValue);
}
