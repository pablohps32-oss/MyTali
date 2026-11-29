namespace Thalita.Core;

public sealed record HardwareSensorReading(
    string Id,
    string HardwareName,
    string HardwareType,
    string SensorName,
    string SensorType,
    double? Value,
    double? Minimum,
    double? Maximum,
    string Unit,
    DateTimeOffset CapturedAtUtc,
    string Source)
{
    /// <summary>Advisory note when the source value is inconsistent with corroborating readings.</summary>
    public string? QualityNote { get; init; }

    /// <summary>Original source value retained when quality checks reject it as a usable measurement.</summary>
    public double? ReportedValue { get; init; }
}

public sealed record HardwareSensorSnapshot(
    DateTimeOffset CapturedAtUtc,
    bool IsAvailable,
    string Status,
    IReadOnlyList<HardwareSensorReading> Readings)
{
    /// <summary>Local component/read errors; values are never synthesized from failed reads.</summary>
    public IReadOnlyList<string> Diagnostics { get; init; } = Array.Empty<string>();
}

public sealed record ConsultationPerformanceEvidence(
    DateTimeOffset CapturedAtUtc,
    string Source,
    string Classification,
    string Confidence,
    string Evidence,
    string Recommendation,
    string Limitation);

public readonly record struct HardwareSensorGraphRange(
    double DataMinimum,
    double DataMaximum,
    double AxisMinimum,
    double AxisMaximum);

public sealed record HardwareSensorQualityEvaluation(
    IReadOnlyList<HardwareSensorReading> Readings,
    IReadOnlyList<string> Diagnostics);

/// <summary>Prevents corroborated-invalid measurements from being consumed as valid values.</summary>
public static class HardwareSensorQualityPolicy
{
    public static HardwareSensorQualityEvaluation Evaluate(IEnumerable<HardwareSensorReading> sourceReadings)
    {
        ArgumentNullException.ThrowIfNull(sourceReadings);
        HardwareSensorReading[] readings = sourceReadings.ToArray();
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);
        var invalidatedMeasurements = new HashSet<string>(StringComparer.Ordinal);
        var diagnostics = new List<string>();

        foreach (IGrouping<string, HardwareSensorReading> cpu in readings
                     .Where(x => string.Equals(x.HardwareType, "Cpu", StringComparison.OrdinalIgnoreCase))
                     .GroupBy(x => x.HardwareName, StringComparer.OrdinalIgnoreCase))
        {
            bool cpuActive = cpu.Any(x => IsTotalCpuLoad(x) && x.Value is double load && double.IsFinite(load) && load > 1d);
            if (!cpuActive) continue;

            const string activeCpuWarning = "A fonte informou zero enquanto havia uso da CPU. Este valor foi marcado como indisponível; confirme com outra fonte.";
            foreach (HardwareSensorReading reading in cpu)
            {
                if (reading.Value is not double value || !double.IsFinite(value) || Math.Abs(value) > 0.000001d)
                    continue;

                string? note = reading.SensorType switch
                {
                    "Temperature" => activeCpuWarning,
                    "Power" => activeCpuWarning,
                    "Clock" when IsAverageEffectiveClock(reading) => activeCpuWarning,
                    "Clock" when IsCoreEffectiveClockActive(reading, cpu) => activeCpuWarning,
                    _ => null
                };
                if (note is null) continue;
                notes[reading.Id] = note;
                invalidatedMeasurements.Add(reading.Id);
                diagnostics.Add($"{reading.HardwareName} · {reading.SensorName}: valor zero em conflito com atividade de CPU; dado bruto preservado como suspeito.");
            }
        }

        foreach (IGrouping<string, HardwareSensorReading> storage in readings
                     .Where(x => string.Equals(x.HardwareType, "Storage", StringComparison.OrdinalIgnoreCase))
                     .GroupBy(x => x.HardwareName, StringComparer.OrdinalIgnoreCase))
        {
            bool zeroSpareAndThreshold = storage.Any(x => IsNamedZero(x, "Available Spare")) &&
                                         storage.Any(x => IsNamedZero(x, "Available Spare Threshold"));
            if (!zeroSpareAndThreshold) continue;

            const string note = "A fonte reportou 0% de reserva e 0% de limite; não dá para concluir o estado por esta leitura isolada. Confirme o SMART completo em outra fonte antes de interpretar. O valor original foi preservado.";
            foreach (HardwareSensorReading reading in storage.Where(x => IsNamedZero(x, "Available Spare")))
                notes[reading.Id] = note;
            diagnostics.Add($"{storage.Key}: reserva e limite de reserva NVMe foram reportados como 0%; confirmar por outra fonte antes de interpretar.");
        }

        HardwareSensorReading[] annotated = readings.Select(reading => notes.TryGetValue(reading.Id, out string? note)
            ? invalidatedMeasurements.Contains(reading.Id)
                ? reading with { Value = null, ReportedValue = reading.Value, QualityNote = note }
                : reading with { QualityNote = note }
            : reading).ToArray();
        return new HardwareSensorQualityEvaluation(annotated, diagnostics.Distinct(StringComparer.Ordinal).Take(12).ToArray());
    }

    private static bool IsTotalCpuLoad(HardwareSensorReading reading) =>
        string.Equals(reading.SensorType, "Load", StringComparison.OrdinalIgnoreCase) &&
        (string.Equals(reading.SensorName, "CPU Total", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(reading.SensorName, "Total CPU", StringComparison.OrdinalIgnoreCase));

    private static bool IsAverageEffectiveClock(HardwareSensorReading reading) =>
        string.Equals(reading.SensorType, "Clock", StringComparison.OrdinalIgnoreCase) &&
        reading.SensorName.Contains("Average Effective", StringComparison.OrdinalIgnoreCase);

    private static bool IsCoreEffectiveClockActive(HardwareSensorReading candidate, IEnumerable<HardwareSensorReading> readings)
    {
        if (!string.Equals(candidate.SensorType, "Clock", StringComparison.OrdinalIgnoreCase) ||
            !candidate.SensorName.Contains("Effective", StringComparison.OrdinalIgnoreCase))
            return false;

        int core = CoreIndex(candidate.SensorName);
        if (core <= 0) return false;
        return readings.Any(reading =>
            string.Equals(reading.SensorType, "Load", StringComparison.OrdinalIgnoreCase) &&
            CoreIndex(reading.SensorName) == core && reading.Value is double load && double.IsFinite(load) && load > 1d);
    }

    private static int CoreIndex(string name)
    {
        int marker = name.IndexOf("Core #", StringComparison.OrdinalIgnoreCase);
        if (marker < 0) return 0;
        marker += "Core #".Length;
        int end = marker;
        while (end < name.Length && char.IsDigit(name[end])) end++;
        return end == marker || !int.TryParse(name[marker..end], out int index) ? 0 : index;
    }

    private static bool IsNamedZero(HardwareSensorReading reading, string name) =>
        string.Equals(reading.SensorName, name, StringComparison.OrdinalIgnoreCase) &&
        reading.Value is double value && double.IsFinite(value) && Math.Abs(value) <= 0.000001d;
}

public static class HardwareSensorPresentation
{
    public static HardwareSensorGraphRange? CreateGraphRange(IEnumerable<double> values, string sensorType)
    {
        ArgumentNullException.ThrowIfNull(values);
        double[] finite = values.Where(double.IsFinite).ToArray();
        if (finite.Length == 0) return null;

        double dataMinimum = finite.Min();
        double dataMaximum = finite.Max();
        double span = dataMaximum - dataMinimum;
        double padding = span > 0 ? Math.Max(span * 0.05, 0.0001) : Math.Max(Math.Abs(dataMinimum) * 0.05, 1d);
        double axisMinimum = dataMinimum - padding;
        double axisMaximum = dataMaximum + padding;

        if (UsesNonNegativeAxis(sensorType))
            axisMinimum = Math.Max(0d, axisMinimum);

        if (!double.IsFinite(axisMinimum)) axisMinimum = dataMinimum;
        if (!double.IsFinite(axisMaximum)) axisMaximum = dataMaximum;
        if (axisMaximum - axisMinimum < 0.0001)
            axisMaximum = axisMinimum + 1d;

        return new HardwareSensorGraphRange(dataMinimum, dataMaximum, axisMinimum, axisMaximum);
    }

    public static IReadOnlyList<HardwareSensorReading> Filter(
        HardwareSensorSnapshot snapshot,
        string? hardwareName = null,
        string? sensorType = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        IEnumerable<HardwareSensorReading> readings = snapshot.Readings
            .Where(reading => !string.Equals(reading.SensorType, "Temperature", StringComparison.OrdinalIgnoreCase) ||
                !StorageTemperatureMatcher.IsTemperatureThresholdReading(reading));
        if (!string.IsNullOrWhiteSpace(hardwareName) && hardwareName != "Todos")
            readings = readings.Where(x => string.Equals(x.HardwareName, hardwareName, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(sensorType) && sensorType != "Todos")
            readings = readings.Where(x => string.Equals(x.SensorType, sensorType, StringComparison.OrdinalIgnoreCase));
        return readings.OrderBy(x => x.HardwareName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.SensorType, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.SensorName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static string FormatValue(double? value, string unit)
    {
        if (value is not double number || !double.IsFinite(number)) return "Indisponível";
        string formatted = number.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
        return string.IsNullOrWhiteSpace(unit) ? formatted : $"{formatted} {unit}";
    }

    public static string UnitForSensorType(string sensorType) => sensorType switch
    {
        "Temperature" => "°C",
        "Clock" => "MHz",
        "Load" or "Control" or "Level" => "%",
        "Voltage" => "V",
        "Power" => "W",
        "Fan" => "RPM",
        "Energy" => "Wh",
        _ => string.Empty
    };

    public static string SensorTypeLabel(string sensorType) => sensorType switch
    {
        "Temperature" => "Temperatura",
        "Clock" => "Clock",
        "Load" => "Uso",
        "Voltage" => "Tensão",
        "Power" => "Consumo",
        "Fan" => "Ventoinha",
        "Flow" => "Fluxo",
        "Control" => "Controle",
        "Level" => "Nível",
        "Factor" => "Fator",
        "Data" => "Dados",
        "SmallData" => "Dados (escala pequena)",
        "Throughput" => "Transferência",
        "Frequency" => "Frequência",
        "TimeSpan" => "Tempo",
        "Energy" => "Energia",
        "Noise" => "Ruído",
        "Conductivity" => "Condutividade",
        _ => sensorType
    };

    public static string HardwareTypeLabel(string hardwareType) => hardwareType switch
    {
        "Cpu" => "Processador",
        "GpuNvidia" or "GpuAmd" or "GpuIntel" => "Placa de vídeo",
        "Memory" => "Memória",
        "Motherboard" => "Placa-mãe",
        "Storage" => "Armazenamento",
        "SuperIO" => "Controlador da placa-mãe",
        "Psu" => "Fonte de alimentação",
        "Battery" => "Bateria",
        _ => hardwareType
    };

    private static bool UsesNonNegativeAxis(string sensorType) => sensorType switch
    {
        "Temperature" or "Noise" => false,
        "Clock" or "Load" or "Control" or "Level" or "Voltage" or "Power" or "Fan" or "Flow" or
            "Energy" or "Factor" or "Data" or "SmallData" or "Throughput" or "Frequency" or "TimeSpan" => true,
        _ => false
    };
}

public static class CpuTemperatureDiagnosticPolicy
{
    public static string? Describe(bool temperatureAvailable, bool applicationElevated, bool? pawnIoDetected)
    {
        if (temperatureAvailable) return null;

        if (!applicationElevated)
        {
            string driver = pawnIoDetected switch
            {
                true => "O PawnIO foi localizado, mas isso não garante que este processador ou driver exponha o sensor.",
                false => "O PawnIO não foi localizado nos registros de instalação consultados; isso não prova que ele seja necessário ou esteja ausente.",
                _ => "O estado do PawnIO não pôde ser confirmado."
            };
            return $"Temperatura da CPU indisponível: o My Tali está rodando como usuário comum e alguns sensores dependem de permissões ou drivers específicos. {driver} A falta da leitura não indica defeito e não eleve o aplicativo apenas para tentar obtê-la.";
        }

        return pawnIoDetected switch
        {
            true => "Temperatura da CPU indisponível: o PawnIO foi localizado, mas o sensor não respondeu. A placa, o firmware ou a versão do driver pode não expor essa leitura.",
            false => "Temperatura da CPU indisponível: o PawnIO não foi localizado nos registros de instalação consultados. O sensor pode depender de outro driver ou não ser compatível; nenhum valor foi estimado.",
            _ => "Temperatura da CPU indisponível: o My Tali não conseguiu confirmar o estado do driver de leitura. O sensor pode não ser compatível; nenhum valor foi estimado."
        };
    }
}
