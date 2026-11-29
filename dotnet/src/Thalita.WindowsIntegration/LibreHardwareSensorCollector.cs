using LibreHardwareMonitor.Hardware;
using Thalita.Core;

namespace Thalita.WindowsIntegration;

/// <summary>Reads hardware telemetry through LibreHardwareMonitor. It does not change device settings.</summary>
public sealed class LibreHardwareSensorCollector : IDisposable
{
    public const string SourceLabel = "LibreHardwareMonitorLib 0.9.7-pre785";

    private readonly object _gate = new();
    private readonly bool _storageOnly;
    private Computer? _computer;
    private bool _openAttempted;
    private bool _disposed;
    private string? _openFailure;
    private int _consecutiveOpenFailures;
    private DateTimeOffset _nextOpenRetryUtc;

    public LibreHardwareSensorCollector(bool storageOnly = false) => _storageOnly = storageOnly;

    /// <summary>Reads storage sensors once in an isolated collector, without keeping a second sensor loop alive.</summary>
    public static HardwareSensorSnapshot ReadStorageOnce()
    {
        using var collector = new LibreHardwareSensorCollector(storageOnly: true);
        return collector.Read();
    }

    public HardwareSensorSnapshot Read()
    {
        lock (_gate)
        {
            if (_disposed)
                return Unavailable("A leitura de sensores foi encerrada.");

            if (_computer is null && (!_openAttempted || DateTimeOffset.UtcNow >= _nextOpenRetryUtc))
            {
                _openAttempted = true;
                try
                {
                    _computer = new Computer
                    {
                        IsCpuEnabled = !_storageOnly,
                        IsGpuEnabled = !_storageOnly,
                        IsMemoryEnabled = !_storageOnly,
                        IsMotherboardEnabled = !_storageOnly,
                        IsStorageEnabled = true,
                        IsControllerEnabled = false,
                        IsNetworkEnabled = false,
                        IsBatteryEnabled = false,
                        IsPsuEnabled = false,
                        IsPowerMonitorEnabled = false
                    };
                    _computer.Open();
                    _openFailure = null;
                    _consecutiveOpenFailures = 0;
                    _nextOpenRetryUtc = DateTimeOffset.MinValue;
                }
                catch (Exception ex)
                {
                    _openFailure = ex.GetType().Name;
                    _consecutiveOpenFailures = Math.Min(_consecutiveOpenFailures + 1, 6);
                    int retrySeconds = Math.Min(120, 5 * (1 << (_consecutiveOpenFailures - 1)));
                    _nextOpenRetryUtc = DateTimeOffset.UtcNow.AddSeconds(retrySeconds);
                    CloseComputer();
                    return Unavailable($"A biblioteca de sensores não conseguiu iniciar ({_openFailure}). Tentaremos novamente automaticamente em {retrySeconds} s; use a atualização manual para tentar agora.");
                }
            }

            if (_computer is null)
            {
                int seconds = Math.Max(1, (int)Math.Ceiling((_nextOpenRetryUtc - DateTimeOffset.UtcNow).TotalSeconds));
                return Unavailable($"Leitura de sensores indisponível ({_openFailure ?? "falha de inicialização"}). Nova tentativa automática em aproximadamente {seconds} s.");
            }

            try
            {
                var failedHardware = new HashSet<IHardware>(ReferenceEqualityComparer.Instance);
                var diagnostics = new List<string>();
                int collectionErrors = 0;
                foreach (IHardware hardware in _computer.Hardware)
                    UpdateHardware(hardware, failedHardware, diagnostics, ref collectionErrors);

                DateTimeOffset capturedAt = DateTimeOffset.UtcNow;
                var readings = new List<HardwareSensorReading>();
                foreach (IHardware hardware in _computer.Hardware)
                    CollectReadings(hardware, readings, capturedAt, failedHardware, diagnostics, ref collectionErrors);

                HardwareSensorQualityEvaluation quality = HardwareSensorQualityPolicy.Evaluate(readings);
                readings = quality.Readings.ToList();
                diagnostics.AddRange(quality.Diagnostics);

                if (readings.Count == 0)
                    return new HardwareSensorSnapshot(capturedAt, false,
                        collectionErrors > 0
                            ? "Alguns componentes recusaram a leitura nesta amostra. Não há valores disponíveis agora; a próxima atualização tentará novamente."
                            : "A biblioteca não encontrou sensores para exibir neste equipamento. Isso não confirma que o hardware esteja saudável ou com defeito.", readings)
                    {
                        Diagnostics = diagnostics.Distinct(StringComparer.Ordinal).Take(12).ToArray()
                    };

                bool hasValue = readings.Any(x => x.Value.HasValue);
                int availableCount = readings.Count(x => x.Value.HasValue);
                string status = collectionErrors > 0
                    ? $"{availableCount} leitura(s) com valor · {collectionErrors} falha(s) isolada(s); os outros componentes continuam visíveis e serão consultados novamente na próxima amostra."
                    : hasValue
                        ? $"{availableCount} leitura(s) disponível(is) · atualizada a cada segundo enquanto esta tela estiver aberta."
                        : "Sensores reconhecidos, mas sem valores nesta leitura. A compatibilidade, o driver ou as permissões podem limitar os dados; isso não indica saúde nem falha.";
                return new HardwareSensorSnapshot(capturedAt, hasValue,
                    status,
                    readings)
                {
                    Diagnostics = diagnostics.Distinct(StringComparer.Ordinal).Take(12).ToArray()
                };
            }
            catch (Exception ex)
            {
                return Unavailable($"Esta amostra de sensores falhou ({ex.GetType().Name}). A próxima atualização tentará novamente; use “Atualizar sensores agora” para reiniciar a leitura.");
            }
        }
    }

    public HardwareSensorSnapshot Retry()
    {
        lock (_gate)
        {
            if (_disposed) return Unavailable("A leitura de sensores foi encerrada.");
            CloseComputer();
            _openAttempted = false;
            _openFailure = null;
            _consecutiveOpenFailures = 0;
            _nextOpenRetryUtc = DateTimeOffset.MinValue;
        }
        return Read();
    }

    private static void UpdateHardware(IHardware hardware, ISet<IHardware> failedHardware, ICollection<string> diagnostics, ref int errors)
    {
        try { hardware.Update(); }
        catch (Exception ex)
        {
            failedHardware.Add(hardware);
            errors++;
            diagnostics.Add($"{hardware.HardwareType} · {ShortName(hardware.Name)}: atualização falhou ({ex.GetType().Name}).");
        }

        try
        {
            foreach (IHardware child in hardware.SubHardware)
                UpdateHardware(child, failedHardware, diagnostics, ref errors);
        }
        catch (Exception ex)
        {
            errors++;
            diagnostics.Add($"{hardware.HardwareType} · {ShortName(hardware.Name)}: enumeração de subcomponentes falhou ({ex.GetType().Name}).");
        }
    }

    private static void CollectReadings(IHardware hardware, ICollection<HardwareSensorReading> destination,
        DateTimeOffset capturedAt, ISet<IHardware> failedHardware, ICollection<string> diagnostics, ref int errors)
    {
        if (!failedHardware.Contains(hardware))
        {
            try
            {
                string hardwareName = string.IsNullOrWhiteSpace(hardware.Name) ? "Dispositivo sem nome" : hardware.Name;
                string hardwareType = hardware.HardwareType.ToString();
                foreach (ISensor sensor in hardware.Sensors)
                {
                    try
                    {
                        double? value = ToFinite(sensor.Value);
                        double? minimum = ToFinite(sensor.Min);
                        double? maximum = ToFinite(sensor.Max);
                        string sensorType = sensor.SensorType.ToString();
                        string sensorName = string.IsNullOrWhiteSpace(sensor.Name) ? sensorType : sensor.Name;
                        string id = $"{hardwareType}|{hardwareName}|{sensorType}|{sensorName}|{sensor.Index}";
                        destination.Add(new HardwareSensorReading(
                            id, hardwareName, hardwareType, sensorName, sensorType, value, minimum, maximum,
                            HardwareSensorPresentation.UnitForSensorType(sensorType), capturedAt, SourceLabel));
                    }
                    catch (Exception ex)
                    {
                        errors++;
                        diagnostics.Add($"{hardwareType} · {ShortName(hardwareName)}: leitura de um sensor falhou ({ex.GetType().Name}).");
                    }
                }
            }
            catch (Exception ex)
            {
                errors++;
                diagnostics.Add($"{hardware.HardwareType} · {ShortName(hardware.Name)}: enumeração de sensores falhou ({ex.GetType().Name}).");
            }
        }

        try
        {
            foreach (IHardware child in hardware.SubHardware)
                CollectReadings(child, destination, capturedAt, failedHardware, diagnostics, ref errors);
        }
        catch (Exception ex)
        {
            errors++;
            diagnostics.Add($"{hardware.HardwareType} · {ShortName(hardware.Name)}: enumeração de subcomponentes falhou ({ex.GetType().Name}).");
        }
    }

    private static string ShortName(string? value)
    {
        string name = string.IsNullOrWhiteSpace(value) ? "dispositivo sem nome" : value.Trim();
        return name.Length <= 100 ? name : name[..100];
    }

    private static double? ToFinite(float? value) => value is float number && float.IsFinite(number) ? number : null;

    private static HardwareSensorSnapshot Unavailable(string message) =>
        new(DateTimeOffset.UtcNow, false, message, Array.Empty<HardwareSensorReading>());

    private void CloseComputer()
    {
        if (_computer is null) return;
        try { _computer.Close(); }
        catch { /* Sensor shutdown is best effort; never block the UI exit. */ }
        _computer = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            CloseComputer();
        }
    }
}
