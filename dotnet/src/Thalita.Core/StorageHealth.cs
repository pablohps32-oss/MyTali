using System.Globalization;

namespace Thalita.Core;

public enum StorageAlertSeverity { Information, Warning, Critical }

public sealed record StorageHealthAlert(StorageAlertSeverity Severity, string Title, string Detail);

public sealed record StorageTemperatureReading(double? TemperatureC, string Source);

public static class StorageTemperaturePolicy
{
    /// <summary>Chooses the first valid current reading from highest- to lowest-priority sources.</summary>
    public static StorageTemperatureReading SelectCurrent(params (string Source, double? TemperatureC)[] candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        foreach ((string source, double? temperature) in candidates)
        {
            if (temperature is not double value || !double.IsFinite(value) || value is < -40 or > 150 ||
                string.IsNullOrWhiteSpace(source))
                continue;

            return new StorageTemperatureReading(value, source);
        }

        return new StorageTemperatureReading(null, "");
    }
}

public static class StorageTemperaturePresentation
{
    public static string FormatLiveDetail(StorageTemperatureSample? sample, TemperatureSampleSummary? summary = null)
    {
        if (sample is null)
            return "Leitura ao vivo ainda não consultada nesta sessão.";

        string capturedAt = sample.CapturedAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
        if (sample.TemperatureC is double temperature && double.IsFinite(temperature) && temperature is >= -40 and <= 150)
        {
            summary ??= TemperatureSampleSummaryPolicy.Summarize([temperature], temperature);
            string statistics = summary is null
                ? string.Empty
                : $" · máxima {summary.MaximumC:0.#} °C · média {summary.AverageC:0.#} °C ({TemperatureSampleSummaryPolicy.FormatSampleCount(summary.SampleCount)})";
            return $"Leitura ao vivo confirmada às {capturedAt}: {temperature:0.#} °C · {sample.Source}{statistics}.";
        }

        string status = string.IsNullOrWhiteSpace(sample.Status) ? "Temperatura indisponível nesta amostra." : sample.Status;
        return $"Última tentativa de leitura ao vivo às {capturedAt}: {status}";
    }

    public static string FormatCurrentTemperature(StorageTemperatureSample sample, TemperatureSampleSummary? summary = null)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (sample.TemperatureC is not double temperature || !double.IsFinite(temperature) || temperature is < -40 or > 150)
            return "Temperatura atual indisponível.";

        summary ??= TemperatureSampleSummaryPolicy.Summarize([temperature], temperature);
        string capturedAt = sample.CapturedAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
        string statistics = summary is null
            ? string.Empty
            : $" · máxima {summary.MaximumC:0.#} °C · média {summary.AverageC:0.#} °C ({TemperatureSampleSummaryPolicy.FormatSampleCount(summary.SampleCount)})";
        return $"Temperatura atual às {capturedAt}: {temperature:0.#} °C · {sample.Source}{statistics}.";
    }
}

public static class StorageMetrics
{
    public static double? UsedPercent(ulong? totalBytes, ulong? freeBytes)
    {
        if (totalBytes is not > 0 || freeBytes is null)
            return null;

        ulong boundedFree = Math.Min(freeBytes.Value, totalBytes.Value);
        return Math.Clamp((totalBytes.Value - boundedFree) * 100d / totalBytes.Value, 0d, 100d);
    }

    public static string FormatBytes(ulong? bytes)
    {
        if (bytes is null) return "Indisponível";
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = bytes.Value;
        int unit = 0;
        // Disk capacities in the Windows inventory and drive specifications use decimal GB/TB.
        // Keep the display consistent with those values instead of labeling GiB as GB.
        while (value >= 1000 && unit < units.Length - 1)
        {
            value /= 1000;
            unit++;
        }
        string formatted = unit == 0
            ? value.ToString("0", CultureInfo.CurrentCulture)
            : value.ToString("0.0", CultureInfo.CurrentCulture);
        return $"{formatted} {units[unit]}";
    }

    public static IReadOnlyList<StorageHealthAlert> Assess(StorageDiskInfo disk, StorageReliabilityInfo? counters,
        NvmeSmartHealthInfo? nvmeHealth = null, AtaSmartHealthInfo? ataHealth = null)
    {
        var alerts = new List<StorageHealthAlert>();

        switch (disk.HealthStatus)
        {
            case "Healthy":
                alerts.Add(new(StorageAlertSeverity.Information, "Estado informado pelo Windows: normal",
                    "O provedor de armazenamento reportou Healthy nesta leitura. Isso não substitui SMART bruto nem garante ausência de falhas futuras."));
                break;
            case "Warning":
                alerts.Add(new(StorageAlertSeverity.Warning, "O Windows reportou um aviso para o disco",
                    "O provedor de armazenamento reportou HealthStatus=Warning. Confira os contadores e faça cópia dos arquivos importantes."));
                break;
            case "Unhealthy":
                alerts.Add(new(StorageAlertSeverity.Critical, "O Windows reportou falha no disco",
                    "O provedor de armazenamento reportou HealthStatus=Unhealthy. Priorize uma cópia de segurança e diagnóstico do fabricante."));
                break;
            default:
                alerts.Add(new(StorageAlertSeverity.Information, "Estado de saúde indisponível",
                    "O provedor não forneceu um estado interpretável; o My Tali não presume que o disco esteja saudável."));
                break;
        }

        if (disk.WindowsFailurePredicted == true)
        {
            alerts.Add(new(StorageAlertSeverity.Critical, "O Windows recebeu um alerta de falha do disco",
                "O dispositivo ou driver sinalizou uma falha prevista nesta leitura. Faça backup dos dados importantes e execute o diagnóstico oficial do fabricante."));
        }
        else if (disk.WindowsFailurePredicted == false)
        {
            alerts.Add(new(StorageAlertSeverity.Information, "O Windows não prevê falha nesta leitura",
                "A previsão de falha não sinalizou problema agora. Isso não confirma que o disco esteja saudável e não substitui uma leitura SMART completa."));
        }

        if (counters is null)
        {
            alerts.Add(new(StorageAlertSeverity.Information, "Contadores de confiabilidade indisponíveis",
                "Este driver ou dispositivo não forneceu temperatura, desgaste e contadores detalhados nesta leitura."));
        }
        else
        {
            if (counters.WearPercent is int wear)
            {
                if (wear >= 100)
                    alerts.Add(new(StorageAlertSeverity.Critical, "Limite de desgaste reportado pelo dispositivo atingido", $"O dispositivo reportou desgaste de {wear}%."));
                else if (wear >= 80)
                    alerts.Add(new(StorageAlertSeverity.Warning, "Desgaste reportado próximo ao limite", $"O dispositivo reportou desgaste de {wear}%; 100% representa o limite estimado pelo próprio dispositivo."));
            }

            AddCycleCounterAlert(alerts, "Ciclos ligar/desligar", counters.StartStopCycleCount, counters.StartStopCycleCountMax);
            AddCycleCounterAlert(alerts, "Ciclos carga/descarga", counters.LoadUnloadCycleCount, counters.LoadUnloadCycleCountMax);

            if (counters.TemperatureC is int temperature && counters.TemperatureMaxC is int maxTemperature && temperature > maxTemperature)
                alerts.Add(new(StorageAlertSeverity.Critical, "Temperatura acima do limite informado pelo dispositivo", $"Leitura atual: {temperature} °C; limite informado: {maxTemperature} °C."));

            if (counters.ReadErrorsUncorrected is > 0 || counters.WriteErrorsUncorrected is > 0)
                alerts.Add(new(StorageAlertSeverity.Critical, "Erros não corrigidos reportados", $"Leitura: {counters.ReadErrorsUncorrected?.ToString() ?? "Indisponível"}; gravação: {counters.WriteErrorsUncorrected?.ToString() ?? "Indisponível"}. Os contadores podem ser cumulativos desde a fabricação."));

            if (counters.ReadLatencyMaxMs is > 10_000 || counters.WriteLatencyMaxMs is > 10_000 || counters.FlushLatencyMaxMs is > 10_000)
                alerts.Add(new(StorageAlertSeverity.Warning, "Latência máxima de I/O elevada", "O Windows documenta valores acima de 10.000 ms como possível indicação de problema no disco ou controlador; confirme antes de concluir a causa."));

            if (counters.ReadErrorsCorrected is > 0 || counters.WriteErrorsCorrected is > 0)
                alerts.Add(new(StorageAlertSeverity.Information, "Erros corrigidos reportados", $"Leitura: {counters.ReadErrorsCorrected?.ToString() ?? "Indisponível"}; gravação: {counters.WriteErrorsCorrected?.ToString() ?? "Indisponível"}. O contador é informativo e não confirma sozinho falha ativa."));
        }

        AddNvmeAlerts(alerts, disk, nvmeHealth);
        AddAtaAlerts(alerts, disk, ataHealth);

        return alerts;
    }

    private static void AddAtaAlerts(List<StorageHealthAlert> alerts, StorageDiskInfo disk, AtaSmartHealthInfo? health)
    {
        if (!disk.BusType.Equals("ATA", StringComparison.OrdinalIgnoreCase) &&
            !disk.BusType.Equals("SATA", StringComparison.OrdinalIgnoreCase))
            return;

        if (health is null)
        {
            alerts.Add(new(StorageAlertSeverity.Information, "SMART ATA indisponível",
                "O driver, controlador, ponte USB, permissão ou dispositivo não forneceu dados ATA nesta leitura. A saúde não foi presumida."));
            return;
        }

        if (health.ThresholdExceeded == true)
            alerts.Add(new(StorageAlertSeverity.Critical, "Um atributo SMART ATA atingiu o limite do dispositivo",
                "O próprio disco informou um valor atual igual ou inferior a um limite SMART. Faça backup e confirme no diagnóstico do fabricante."));
        else if (health.ThresholdExceeded == false)
            alerts.Add(new(StorageAlertSeverity.Information, "Limites SMART ATA lidos",
                "Nenhum atributo com limite informado pelo disco atingiu seu limite nesta leitura. Isso não garante que o disco esteja saudável."));
        else
            alerts.Add(new(StorageAlertSeverity.Information, "Dados SMART ATA lidos; limites indisponíveis",
                "Os atributos foram obtidos, mas o dispositivo não forneceu uma tabela de limites interpretável. Nenhuma saúde foi presumida."));

        alerts.Add(new(StorageAlertSeverity.Information, "Atributos ATA são fornecidos pelo fabricante",
            "Valores normalizados, códigos e codificação bruta podem variar entre modelos; o My Tali não converte contadores específicos do fabricante em diagnóstico universal."));
    }

    private static void AddNvmeAlerts(List<StorageHealthAlert> alerts, StorageDiskInfo disk, NvmeSmartHealthInfo? health)
    {
        if (!disk.BusType.Equals("NVMe", StringComparison.OrdinalIgnoreCase))
            return;

        if (health is null)
        {
            alerts.Add(new(StorageAlertSeverity.Information, "SMART/Health NVMe indisponível",
                "O Windows, o controlador ou as permissões não permitiram ler o log NVMe nesta coleta. A saúde não foi presumida."));
            return;
        }

        string observedTemperature = health.TemperatureC is int temperature ? $"Temperatura composta: {temperature} °C." : "Temperatura composta: indisponível.";
        NvmeCriticalWarningBits flags = health.CriticalWarningBits;
        if (flags.HasFlag(NvmeCriticalWarningBits.AvailableSpareBelowThreshold))
            alerts.Add(new(StorageAlertSeverity.Warning, "Reserva NVMe abaixo do limite", $"O log NVMe sinalizou reserva disponível abaixo do limite. Reserva: {FormatPercent(health.AvailableSparePercent)}; limite informado: {FormatPercent(health.AvailableSpareThresholdPercent)}."));
        if (flags.HasFlag(NvmeCriticalWarningBits.TemperatureOutsideThreshold))
            alerts.Add(new(StorageAlertSeverity.Warning, "Temperatura NVMe fora do limite", $"O log NVMe sinalizou temperatura fora dos limites configurados pelo fabricante. {observedTemperature}"));
        if (flags.HasFlag(NvmeCriticalWarningBits.ReliabilityDegraded))
            alerts.Add(new(StorageAlertSeverity.Critical, "Confiabilidade NVMe degradada", $"O dispositivo sinalizou degradação por erros internos ou de mídia. {observedTemperature} Faça backup dos dados importantes e consulte o fabricante."));
        if (flags.HasFlag(NvmeCriticalWarningBits.ReadOnlyMedia))
            alerts.Add(new(StorageAlertSeverity.Critical, "Mídia NVMe em modo somente leitura", "O dispositivo sinalizou que entrou em modo somente leitura. Faça backup dos dados acessíveis imediatamente."));
        if (flags.HasFlag(NvmeCriticalWarningBits.VolatileMemoryBackupFailed))
            alerts.Add(new(StorageAlertSeverity.Critical, "Falha no backup da memória volátil NVMe", "O dispositivo sinalizou falha no subsistema de backup de memória volátil. Consulte a documentação do fabricante."));

        const byte knownWarningMask = (byte)(NvmeCriticalWarningBits.AvailableSpareBelowThreshold |
            NvmeCriticalWarningBits.TemperatureOutsideThreshold | NvmeCriticalWarningBits.ReliabilityDegraded |
            NvmeCriticalWarningBits.ReadOnlyMedia | NvmeCriticalWarningBits.VolatileMemoryBackupFailed);
        byte unknownWarnings = (byte)((byte)flags & ~knownWarningMask);
        if (unknownWarnings != 0)
            alerts.Add(new(StorageAlertSeverity.Warning, "Sinalizadores NVMe desconhecidos ativos", $"O log retornou bits reservados/sem interpretação confirmada (0x{unknownWarnings:X2}); o My Tali preserva o dado e não presume normalidade."));

        if (health.AvailableSparePercent is byte spare && health.AvailableSpareThresholdPercent is byte threshold && spare < threshold &&
            !flags.HasFlag(NvmeCriticalWarningBits.AvailableSpareBelowThreshold))
            alerts.Add(new(StorageAlertSeverity.Warning, "Reserva NVMe abaixo do limite informado", $"Reserva disponível: {spare}%; limite reportado pelo dispositivo: {threshold}%."));

        if (health.PercentageUsed is byte used && used >= 100)
        {
            string displayed = used == byte.MaxValue ? ">254%" : $"{used}%";
            alerts.Add(new(StorageAlertSeverity.Warning, "Estimativa de vida útil NVMe atingiu 100%", $"O fabricante reportou {displayed} de vida útil estimada consumida. É uma estimativa do dispositivo e, isoladamente, não confirma falha."));
        }
        if (health.MediaErrors is System.Numerics.BigInteger mediaErrors && mediaErrors > 0)
            alerts.Add(new(StorageAlertSeverity.Warning, "Erros de mídia NVMe reportados", $"O log informa {mediaErrors:N0} erro(s) de mídia acumulados; confira a tendência e o diagnóstico do fabricante."));
        if (health.CriticalWarningBits == NvmeCriticalWarningBits.None && health.MediaErrors == System.Numerics.BigInteger.Zero)
            alerts.Add(new(StorageAlertSeverity.Information, "Log SMART/Health NVMe lido", $"Nenhum sinalizador crítico NVMe está ativo nesta leitura. Isso descreve somente os campos disponíveis no log; não é garantia contra falha futura. {observedTemperature}"));
    }

    private static string FormatPercent(byte? value) => value is byte percent ? $"{percent}%" : "indisponível";

    private static void AddCycleCounterAlert(List<StorageHealthAlert> alerts, string label, uint? count, uint? reportedMaximum)
    {
        if (count is not uint observed || reportedMaximum is not uint maximum || maximum == 0)
            return;

        double percent = observed * 100d / maximum;
        if (percent < 90d)
            return;

        string comparison = observed > maximum
            ? $"a contagem de {observed:N0} supera a referência de {maximum:N0}"
            : $"a contagem de {observed:N0} atingiu {percent:0.#}% da referência de {maximum:N0}";
        alerts.Add(new(StorageAlertSeverity.Warning, $"{label} próximos ao limite informado",
            $"O provedor reportou {comparison}. A referência é fornecida pelo dispositivo; confirme a interpretação no fabricante antes de concluir desgaste ou falha."));
    }
}
