using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using Thalita.Core;
using Thalita.PerformanceLab;
using Vortice;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice.Wpf;

namespace Thalita.UI;

public sealed record GpuStressRunResult(
    GpuStressStopReason Reason,
    string Detail,
    long FramesRendered,
    double? MaximumTemperatureC,
    double? AverageTemperatureC,
    int TemperatureSampleCount,
    TimeSpan Elapsed);

public partial class GpuBurnWindow : Window
{
    private readonly GpuStressOptions _options;
    private readonly GpuStressProfile _profile;
    private readonly Func<HardwareSensorSnapshot> _sensorReader;
    private readonly TemperatureSampleAccumulator _temperatureSamples = new(maximumSamples: 1800);
    private GpuBurnRenderer? _renderer;
    private GpuStressWatchdog? _watchdog;
    private CancellationTokenSource? _sensorMonitorCts;
    private HardwareSensorSnapshot? _latestSensors;
    private DateTimeOffset _startedAtUtc;
    private bool _finished;
    private bool _initialized;
    private GpuStressRunResult? _result;

    public GpuBurnWindow(GpuStressOptions options, HardwareSensorSnapshot initialSensors, Func<HardwareSensorSnapshot> sensorReader)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _sensorReader = sensorReader ?? throw new ArgumentNullException(nameof(sensorReader));
        _profile = GpuStressPolicy.ProfileFor(options.Preset);
        _latestSensors = initialSensors;
        InitializeComponent();

        if (options.Resolution == GpuStressResolution.Fullscreen)
        {
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
        }
        else
        {
            (Width, Height) = options.Resolution switch
            {
                GpuStressResolution.P720 => (1280, 720),
                GpuStressResolution.P1080 => (1600, 900),
                GpuStressResolution.P1440 => (1920, 1080),
                _ => (1280, 800)
            };
        }

        GpuSurface.LoadContent += Surface_LoadContent;
        GpuSurface.UnloadContent += Surface_UnloadContent;
        GpuSurface.Draw += Surface_Draw;
        Closing += Window_Closing;
    }

    public bool IsRunning => _initialized && !_finished;
    public GpuStressRunResult? Result => _result;

    public void UpdateSensors(HardwareSensorSnapshot snapshot)
    {
        Volatile.Write(ref _latestSensors, snapshot);
        RecordTemperatureSample(snapshot);
        if (!_initialized || _finished || _watchdog is null) return;
        EvaluateWatchdog();
    }

    private void Surface_LoadContent(object? sender, DrawingSurfaceEventArgs e)
    {
        try
        {
            // DrawingSurface.LoadContent fires after Vortice has started D3D and
            // registered Window.Closed. Keep that cleanup path and detach the
            // duplicate Unloaded callback, which can dispose the same context twice.
            if (!VorticeWpfLifecycleGuard.DetachUnloadedCleanup(GpuSurface))
            {
                Finish(GpuStressStopReason.DeviceFailure,
                    "O encerramento seguro do Vortice.Wpf não pôde ser confirmado; o teste de GPU não foi iniciado.");
                return;
            }

            _renderer = new GpuBurnRenderer(e.Device, _options, _profile);
            _startedAtUtc = DateTimeOffset.UtcNow;
            _watchdog = new GpuStressWatchdog(_options, _startedAtUtc);
            _initialized = true;
            RecordTemperatureSample(Volatile.Read(ref _latestSensors));
            _sensorMonitorCts = new CancellationTokenSource();
            _ = MonitorSensorsAsync(_sensorMonitorCts.Token);
            StatusText.Text = $"Em execução · {_options.Preset} · {_options.MsaaSamples}x MSAA · limite {_options.MaximumTemperatureC:0} °C. Pressione Esc ou Parar para encerrar.";
        }
        catch (Exception ex)
        {
            Finish(GpuStressStopReason.DeviceFailure,
                $"Não foi possível iniciar o Direct3D 11 ({ex.GetType().Name}). Nenhuma carga foi mantida.");
        }
    }

    private void Surface_UnloadContent(object? sender, DrawingSurfaceEventArgs e)
    {
        _renderer?.Dispose();
        _renderer = null;
    }

    private void Surface_Draw(object? sender, DrawEventArgs e)
    {
        if (_finished || _renderer is null) return;
        try
        {
            _renderer.Draw(e);
            long frameCount = _renderer.FrameCount;
            HardwareSensorSnapshot? currentSensors = Volatile.Read(ref _latestSensors);
            double? temp = GpuStressPolicy.MaximumGpuTemperature(currentSensors, DateTimeOffset.UtcNow);
            string power = FindSensorValue(currentSensors, "Power");
            string load = FindSensorValue(currentSensors, "Load");
            MetricsText.Text = $"Desenhos enviados/s: {_renderer.DrawsPerSecond:0.#} · quadros enviados: {frameCount:N0} · {FormatTemperatureMetrics(temp)} · uso: {load} · consumo: {power}";
        }
        catch (Exception ex)
        {
            Finish(GpuStressStopReason.DeviceFailure,
                $"O dispositivo gráfico interrompeu a execução ({ex.GetType().Name}: {CompactExceptionMessage(ex.Message)}).");
        }
    }

    private async Task MonitorSensorsAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                HardwareSensorSnapshot snapshot;
                try
                {
                    Task<HardwareSensorSnapshot> readTask = Task.Run(_sensorReader, cancellationToken);
                    snapshot = await readTask.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    snapshot = new HardwareSensorSnapshot(DateTimeOffset.UtcNow, false,
                        "A leitura da GPU excedeu o tempo esperado.", Array.Empty<HardwareSensorReading>());
                }

                Volatile.Write(ref _latestSensors, snapshot);
                RecordTemperatureSample(snapshot);
                GpuStressStopReason reason = _watchdog?.Evaluate(DateTimeOffset.UtcNow, snapshot) ?? GpuStressStopReason.DeviceFailure;
                if (reason == GpuStressStopReason.Running) continue;

                string detail = reason switch
                {
                    GpuStressStopReason.Completed => "Duração configurada concluída.",
                    GpuStressStopReason.TemperatureLimit => $"Carga encerrada ao atingir o limite de {_options.MaximumTemperatureC:0} °C.",
                    GpuStressStopReason.TemperatureSensorLost => "Carga encerrada porque a leitura atual de temperatura da GPU ficou indisponível.",
                    _ => "O ensaio foi interrompido."
                };
                _renderer?.RequestStop();
                await Dispatcher.InvokeAsync(() => Finish(reason, detail));
                return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A janela está sendo fechada ou o usuário encerrou o teste.
        }
        catch (Exception ex)
        {
            _renderer?.RequestStop();
            await Dispatcher.InvokeAsync(() => Finish(GpuStressStopReason.DeviceFailure,
                $"A leitura de segurança falhou ({ex.GetType().Name}); a carga foi parada."));
        }
    }

    private void EvaluateWatchdog()
    {
        if (_watchdog is null || _finished) return;
        GpuStressStopReason reason = _watchdog.Evaluate(DateTimeOffset.UtcNow, _latestSensors);
        if (reason == GpuStressStopReason.Running) return;
        string detail = reason switch
        {
            GpuStressStopReason.Completed => "Duração configurada concluída.",
            GpuStressStopReason.TemperatureLimit => $"Carga encerrada ao atingir o limite de {_options.MaximumTemperatureC:0} °C.",
            GpuStressStopReason.TemperatureSensorLost => "Carga encerrada porque a leitura atual de temperatura da GPU ficou indisponível.",
            _ => "O ensaio foi interrompido."
        };
        Finish(reason, detail);
    }

    private void Finish(GpuStressStopReason reason, string detail)
    {
        if (_finished) return;
        _finished = true;
        _sensorMonitorCts?.Cancel();
        _renderer?.RequestStop();
        GpuSurface.AlwaysRefresh = false;
        TimeSpan elapsed = _initialized ? DateTimeOffset.UtcNow - _startedAtUtc : TimeSpan.Zero;
        TemperatureSampleSummary? temperatureSummary = _temperatureSamples.Summarize();
        _result = new GpuStressRunResult(reason, detail, _renderer?.FrameCount ?? 0,
            temperatureSummary?.MaximumC, temperatureSummary?.AverageC, temperatureSummary?.SampleCount ?? 0, elapsed);
        StatusText.Text = detail;
        if (_initialized)
            MetricsText.Text = $"Teste encerrado · {_result.FramesRendered:N0} quadros enviados · temperatura máxima: {FormatTemperature(_result.MaximumTemperatureC)} · média: {FormatTemperature(_result.AverageTemperatureC)} · {TemperatureSampleSummaryPolicy.FormatSampleCount(_result.TemperatureSampleCount)} · duração: {_result.Elapsed:mm\\:ss}";
        IsEnabled = true;
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (!_finished) Finish(GpuStressStopReason.Cancelled, "Teste cancelado pelo usuário.");
        else Close();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (!_finished) Finish(GpuStressStopReason.Cancelled, "Teste cancelado pelo usuário.");
        else Close();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_finished) Finish(GpuStressStopReason.Cancelled, "Teste cancelado ao fechar a janela.");
        _sensorMonitorCts?.Cancel();
    }

    private static string FormatTemperature(double? value) => value is double number
        ? $"{number:0.#} °C"
        : "Indisponível";

    private static string CompactExceptionMessage(string message)
    {
        string compact = string.Join(' ', message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return compact.Length <= 180 ? compact : compact[..180] + "…";
    }

    private static string FindSensorValue(HardwareSensorSnapshot? snapshot, string type)
    {
        if (snapshot is null) return "Indisponível";
        double? value = snapshot.Readings
            .Where(x => x.HardwareType is "GpuNvidia" or "GpuAmd" or "GpuIntel")
            .Where(x => string.Equals(x.SensorType, type, StringComparison.OrdinalIgnoreCase))
            .Where(x => x.Value is double number && double.IsFinite(number))
            .Select(x => x.Value)
            .Max();
        return value is double measured ? $"{measured:0.#}{(type == "Load" ? "%" : type == "Power" ? " W" : string.Empty)}" : "Indisponível";
    }

    private string FormatTemperatureMetrics(double? currentTemperature)
    {
        TemperatureSampleSummary? summary = _temperatureSamples.Summarize(currentTemperature);
        return $"temperatura GPU atual {FormatTemperature(summary?.CurrentC)} · máxima {FormatTemperature(summary?.MaximumC)} · média {FormatTemperature(summary?.AverageC)} · {summary?.SampleCount ?? 0} amostras";
    }

    private void RecordTemperatureSample(HardwareSensorSnapshot? snapshot)
    {
        if (snapshot is null) return;
        double? temperature = GpuStressPolicy.MaximumGpuTemperature(snapshot, DateTimeOffset.UtcNow);
        if (temperature is not double value) return;
        _temperatureSamples.TryAdd(snapshot.CapturedAtUtc, value);
    }
}

internal sealed class GpuBurnRenderer : IDisposable
{
    private readonly ID3D11Device1 _device;
    private readonly GpuStressOptions _options;
    private readonly GpuStressProfile _profile;
    private ID3D11Buffer? _vertexBuffer;
    private ID3D11Buffer? _indexBuffer;
    private ID3D11VertexShader? _vertexShader;
    private ID3D11PixelShader? _pixelShader;
    private ID3D11VertexShader? _presentVertexShader;
    private ID3D11PixelShader? _presentPixelShader;
    private ID3D11InputLayout? _inputLayout;
    private ID3D11BlendState? _blendState;
    private ID3D11RasterizerState? _rasterizerState;
    private ID3D11Texture2D? _multisampleColor;
    private ID3D11RenderTargetView? _multisampleColorView;
    private ID3D11Texture2D? _multisampleDepth;
    private ID3D11DepthStencilView? _multisampleDepthView;
    private ID3D11Texture2D? _singleSampleColor;
    private ID3D11RenderTargetView? _singleSampleColorView;
    private ID3D11ShaderResourceView? _singleSampleColorResourceView;
    private readonly int _indexCount;
    private readonly Stopwatch _fpsClock = Stopwatch.StartNew();
    private long _frameCount;
    private long _fpsFrameStart;
    private double _framesPerSecond;
    private int _width;
    private int _height;
    private volatile bool _stopRequested;

    public GpuBurnRenderer(ID3D11Device1 device, GpuStressOptions options, GpuStressProfile profile)
    {
        _device = device;
        _options = options;
        _profile = profile;
        try
        {
            (Vertex[] vertices, uint[] indices) = GpuStressSceneBuilder.Build(profile);
            _vertexBuffer = device.CreateBuffer(vertices.AsSpan(), BindFlags.VertexBuffer);
            _indexBuffer = device.CreateBuffer(indices.AsSpan(), BindFlags.IndexBuffer);
            _indexCount = indices.Length;

            string shaderPath = Path.Combine(AppContext.BaseDirectory, "Assets", "GpuBurn.hlsl");
            ReadOnlyMemory<byte> vsBytecode = Compiler.CompileFromFile(shaderPath, "VSMain", "vs_4_0");
            string pixelEntry = options.Preset switch
            {
                GpuStressPreset.Normal => "PSNormal",
                GpuStressPreset.High => "PSHigh",
                _ => "PSExtreme"
            };
            ReadOnlyMemory<byte> psBytecode = Compiler.CompileFromFile(shaderPath, pixelEntry, "ps_4_0");
            ReadOnlyMemory<byte> presentVsBytecode = Compiler.CompileFromFile(shaderPath, "VSFullscreen", "vs_4_0");
            ReadOnlyMemory<byte> presentPsBytecode = Compiler.CompileFromFile(shaderPath, "PSPresent", "ps_4_0");
            _vertexShader = device.CreateVertexShader(vsBytecode.Span);
            _pixelShader = device.CreatePixelShader(psBytecode.Span);
            _presentVertexShader = device.CreateVertexShader(presentVsBytecode.Span);
            _presentPixelShader = device.CreatePixelShader(presentPsBytecode.Span);
            _inputLayout = device.CreateInputLayout(
            [
                new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0),
                new InputElementDescription("COLOR", 0, Format.R32G32B32A32_Float, 12, 0)
            ], vsBytecode.Span);
            _blendState = device.CreateBlendState(BlendDescription.AlphaBlend);
            _rasterizerState = device.CreateRasterizerState(RasterizerDescription.CullNone);
            _fpsFrameStart = 0;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public long FrameCount => Interlocked.Read(ref _frameCount);
    public double DrawsPerSecond => Volatile.Read(ref _framesPerSecond);
    public void RequestStop() => _stopRequested = true;

    public void Draw(DrawEventArgs e)
    {
        if (_stopRequested) return;
        if (_vertexBuffer is null || _indexBuffer is null || _inputLayout is null || _vertexShader is null ||
            _pixelShader is null || _presentVertexShader is null || _presentPixelShader is null ||
            _blendState is null || _rasterizerState is null)
            throw new InvalidOperationException("Os recursos do renderizador Direct3D 11 foram liberados.");

        int outputWidth = e.Surface.TextureWidth;
        int outputHeight = e.Surface.TextureHeight;
        if (outputWidth < 1 || outputHeight < 1 || e.Surface.ColorTexture is null || e.Surface.ColorTextureView is null)
            throw new InvalidOperationException("A superfície Direct3D 11 não possui um destino de desenho.");
        (int renderWidth, int renderHeight) = GetRenderSize(outputWidth, outputHeight);
        if (renderWidth != _width || renderHeight != _height)
            RecreateTargets(renderWidth, renderHeight);
        // Os alvos de desenho são criados sob demanda no primeiro quadro; não podem
        // fazer parte da validação dos recursos-base executada antes de RecreateTargets.
        if (_singleSampleColor is null || _singleSampleColorView is null || _singleSampleColorResourceView is null)
            throw new InvalidOperationException("Os alvos de desenho Direct3D 11 não foram inicializados.");

        ID3D11RenderTargetView target = _options.MsaaSamples == 1 ? _singleSampleColorView! : _multisampleColorView!;
        ID3D11DepthStencilView? depth = _multisampleDepthView;
        e.Context.OMSetRenderTargets(target, depth);
        e.Context.OMSetBlendState(_blendState, new Color4(0, 0, 0, 0), uint.MaxValue);
        e.Context.RSSetState(_rasterizerState);
        e.Context.ClearRenderTargetView(target, new Color4(0.035f, 0.025f, 0.06f, 1.0f));
        if (depth is not null)
            e.Context.ClearDepthStencilView(depth, DepthStencilClearFlags.Depth, 1.0f, 0);
        e.Context.RSSetViewport(0, 0, renderWidth, renderHeight);
        e.Context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        e.Context.IASetInputLayout(_inputLayout);
        e.Context.IASetVertexBuffer(0, _vertexBuffer, (uint)Marshal.SizeOf<Vertex>());
        e.Context.IASetIndexBuffer(_indexBuffer, Format.R32_UInt, 0);
        e.Context.VSSetShader(_vertexShader);
        e.Context.PSSetShader(_pixelShader);
        for (int pass = 0; pass < _profile.OverdrawPasses; pass++)
        {
            if (pass > 0 && depth is not null)
                e.Context.ClearDepthStencilView(depth, DepthStencilClearFlags.Depth, 1.0f, 0);
            e.Context.DrawIndexed((uint)_indexCount, 0, 0);
        }

        if (_options.MsaaSamples > 1)
            e.Context.ResolveSubresource(_singleSampleColor!, 0, _multisampleColor!, 0, Format.B8G8R8A8_UNorm);

        e.Context.OMSetRenderTargets(e.Surface.ColorTextureView, (ID3D11DepthStencilView?)null);
        e.Context.OMSetBlendState(null);
        e.Context.RSSetViewport(0, 0, outputWidth, outputHeight);
        e.Context.IASetInputLayout(null);
        e.Context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        e.Context.VSSetShader(_presentVertexShader);
        e.Context.PSSetShader(_presentPixelShader);
        e.Context.PSSetShaderResource(0, _singleSampleColorResourceView);
        e.Context.Draw(3, 0);
        e.Context.PSSetShaderResource(0, null!);
        Interlocked.Increment(ref _frameCount);
        double elapsed = _fpsClock.Elapsed.TotalSeconds;
        if (elapsed >= 1)
        {
            long current = FrameCount;
            Volatile.Write(ref _framesPerSecond, (current - _fpsFrameStart) / elapsed);
            _fpsFrameStart = current;
            _fpsClock.Restart();
        }
    }

    private (int Width, int Height) GetRenderSize(int outputWidth, int outputHeight) => _options.Resolution switch
    {
        GpuStressResolution.P720 => (1280, 720),
        GpuStressResolution.P1080 => (1920, 1080),
        GpuStressResolution.P1440 => (2560, 1440),
        _ => (outputWidth, outputHeight)
    };

    private void RecreateTargets(int width, int height)
    {
        _multisampleColorView?.Dispose();
        _multisampleColor?.Dispose();
        _multisampleDepthView?.Dispose();
        _multisampleDepth?.Dispose();
        _singleSampleColorResourceView?.Dispose();
        _singleSampleColorView?.Dispose();
        _singleSampleColor?.Dispose();
        uint colorQuality = _options.MsaaSamples > 1
            ? _device.CheckMultisampleQualityLevels(Format.B8G8R8A8_UNorm, (uint)_options.MsaaSamples)
            : 1;
        uint depthQuality = _options.MsaaSamples > 1
            ? _device.CheckMultisampleQualityLevels(Format.D32_Float, (uint)_options.MsaaSamples)
            : 1;
        if (colorQuality == 0 || depthQuality == 0)
            throw new NotSupportedException($"O adaptador ativo não oferece MSAA {_options.MsaaSamples}x para cor e profundidade.");
        uint qualityIndex = Math.Min(colorQuality, depthQuality) - 1;

        var singleSampleDescription = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None
        };
        _singleSampleColor = _device.CreateTexture2D(singleSampleDescription);
        _singleSampleColorView = _device.CreateRenderTargetView(_singleSampleColor);
        _singleSampleColorResourceView = _device.CreateShaderResourceView(_singleSampleColor);

        var depthDescription = singleSampleDescription;
        depthDescription.Format = Format.D32_Float;
        depthDescription.BindFlags = BindFlags.DepthStencil;
        if (_options.MsaaSamples > 1)
        {
            var colorDescription = singleSampleDescription;
            colorDescription.SampleDescription = new SampleDescription((uint)_options.MsaaSamples, qualityIndex);
            colorDescription.BindFlags = BindFlags.RenderTarget;
            _multisampleColor = _device.CreateTexture2D(colorDescription);
            _multisampleColorView = _device.CreateRenderTargetView(_multisampleColor);
            depthDescription.SampleDescription = new SampleDescription((uint)_options.MsaaSamples, qualityIndex);
            _multisampleDepth = _device.CreateTexture2D(depthDescription);
            _multisampleDepthView = _device.CreateDepthStencilView(_multisampleDepth);
        }
        else
        {
            _multisampleDepth = _device.CreateTexture2D(depthDescription);
            _multisampleDepthView = _device.CreateDepthStencilView(_multisampleDepth);
        }
        _width = width;
        _height = height;
    }

    public void Dispose()
    {
        _multisampleColorView?.Dispose();
        _multisampleColor?.Dispose();
        _multisampleDepthView?.Dispose();
        _multisampleDepth?.Dispose();
        _singleSampleColorResourceView?.Dispose();
        _singleSampleColorView?.Dispose();
        _singleSampleColor?.Dispose();
        _blendState?.Dispose();
        _rasterizerState?.Dispose();
        _inputLayout?.Dispose();
        _presentPixelShader?.Dispose();
        _presentVertexShader?.Dispose();
        _pixelShader?.Dispose();
        _vertexShader?.Dispose();
        _indexBuffer?.Dispose();
        _vertexBuffer?.Dispose();
    }
}

internal static class GpuStressSceneBuilder
{
    public static (Vertex[] Vertices, uint[] Indices) Build(GpuStressProfile profile)
    {
        const int majorSegments = 96;
        const int minorSegments = 48;
        const float majorRadius = 0.57f;
        const float minorRadius = 0.23f;
        var vertices = new List<Vertex>(majorSegments * minorSegments + profile.HairStrands * 4);
        var indices = new List<uint>(majorSegments * minorSegments * 6 + profile.HairStrands * 6);

        for (int uIndex = 0; uIndex <= majorSegments; uIndex++)
        {
            float u = uIndex * (MathF.Tau / majorSegments);
            for (int vIndex = 0; vIndex <= minorSegments; vIndex++)
            {
                float v = vIndex * (MathF.Tau / minorSegments);
                Vector3 position = TorusPosition(u, v, majorRadius, minorRadius);
                float shade = 0.45f + 0.45f * (0.5f + 0.5f * MathF.Sin(u * 3f + v * 2f));
                vertices.Add(new Vertex(position, new Vector4(shade, 0.35f + shade * 0.4f, 0.95f, 1f)));
            }
        }

        int stride = minorSegments + 1;
        for (int u = 0; u < majorSegments; u++)
        for (int v = 0; v < minorSegments; v++)
        {
            uint a = (uint)(u * stride + v);
            uint b = a + (uint)stride;
            uint c = b + 1;
            uint d = a + 1;
            indices.AddRange([a, b, c, a, c, d]);
        }

        for (int strand = 0; strand < profile.HairStrands; strand++)
        {
            float u = RadicalInverse(strand + 1) * MathF.Tau;
            float v = RadicalInverse(strand + 1, 3) * MathF.Tau;
            Vector3 root = TorusPosition(u, v, majorRadius, minorRadius);
            Vector3 normal = Vector3.Normalize(new Vector3(MathF.Cos(v) * MathF.Cos(u), MathF.Cos(v) * MathF.Sin(u), MathF.Sin(v)));
            Vector3 side = Vector3.Normalize(new Vector3(-MathF.Sin(u), MathF.Cos(u), 0f)) * 0.0017f;
            float layer = (strand % Math.Max(1, profile.HairLayers)) / (float)Math.Max(1, profile.HairLayers - 1);
            float length = 0.018f + 0.045f * layer;
            Vector3 tip = root + normal * length;
            Vector4 color = new(0.72f + 0.25f * layer, 0.55f + 0.4f * layer, 0.95f, 0.27f + 0.18f * layer);
            uint first = (uint)vertices.Count;
            vertices.Add(new Vertex(root - side, color));
            vertices.Add(new Vertex(root + side, color));
            vertices.Add(new Vertex(tip + side * 0.2f, color));
            vertices.Add(new Vertex(tip - side * 0.2f, color));
            indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
        }

        return (vertices.ToArray(), indices.ToArray());
    }

    private static Vector3 TorusPosition(float u, float v, float majorRadius, float minorRadius)
    {
        float ring = majorRadius + minorRadius * MathF.Cos(v);
        return new Vector3(ring * MathF.Cos(u), ring * MathF.Sin(u), 0.50f + minorRadius * MathF.Sin(v));
    }

    private static float RadicalInverse(int value, int radix = 2)
    {
        float inverse = 1f / radix;
        float result = 0;
        while (value > 0)
        {
            result += value % radix * inverse;
            value /= radix;
            inverse /= radix;
        }
        return result;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal readonly struct Vertex(Vector3 position, Vector4 color)
{
    public readonly Vector3 Position = position;
    public readonly Vector4 Color = color;
}
