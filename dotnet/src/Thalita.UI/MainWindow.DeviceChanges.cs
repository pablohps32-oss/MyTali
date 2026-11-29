using System.Windows;
using System.Windows.Threading;
using Thalita.WindowsIntegration;

namespace Thalita.UI;

public partial class MainWindow
{
    private readonly DispatcherTimer _deviceChangeDebounceTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(1200)
    };
    private System.Windows.Interop.HwndSource? _deviceChangeSource;
    private bool _deviceChangePending;
    private bool _hardwareRefreshInProgress;
    private string _pendingDeviceChangeDescription = "alteração de hardware";

    private void InitializeDeviceChangeMonitoring()
    {
        _deviceChangeDebounceTimer.Tick += OnDeviceChangeDebounceTick;
        SourceInitialized += OnDeviceChangeSourceInitialized;
        Closed += OnDeviceChangeWindowClosed;
    }

    private void OnDeviceChangeSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        _deviceChangeSource = System.Windows.Interop.HwndSource.FromHwnd(handle);
        _deviceChangeSource?.AddHook(HandleDeviceChangeMessage);
    }

    private IntPtr HandleDeviceChangeMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        long eventCode = wParam.ToInt64();
        if (_windowClosing || !HardwareDeviceChangePolicy.ShouldRefreshHardware(message, eventCode))
            return IntPtr.Zero;

        _deviceChangePending = true;
        _pendingDeviceChangeDescription = eventCode switch
        {
            0x8000 => "dispositivo conectado",
            0x8004 => "dispositivo removido",
            _ => "árvore de dispositivos alterada"
        };

        // Windows can send several notifications for a single plug/unplug action.
        // Coalesce the burst so WMI inventory is collected only once.
        _deviceChangeDebounceTimer.Stop();
        _deviceChangeDebounceTimer.Start();
        return IntPtr.Zero;
    }

    private async void OnDeviceChangeDebounceTick(object? sender, EventArgs e)
    {
        _deviceChangeDebounceTimer.Stop();
        if (!_deviceChangePending || _windowClosing)
            return;

        if (_hardwareRefreshInProgress)
        {
            _deviceChangeDebounceTimer.Start();
            return;
        }

        string description = _pendingDeviceChangeDescription;
        _deviceChangePending = false;
        AppendLog($"[Dispositivo] Detectado {description}; atualizando o inventário automaticamente.");
        await RefreshHardwareAsync(fromDeviceChange: true);
    }

    private void OnDeviceChangeWindowClosed(object? sender, EventArgs e)
    {
        _deviceChangeDebounceTimer.Stop();
        if (_deviceChangeSource is not null)
        {
            _deviceChangeSource.RemoveHook(HandleDeviceChangeMessage);
            _deviceChangeSource = null;
        }
    }
}
