using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Thalita.Core;
using Thalita.SecurityCore;

namespace Thalita.UI;

internal sealed record SupportPackageData(
    DateTimeOffset CreatedAtUtc,
    string AppVersion,
    string WindowsEdition,
    int WindowsBuild,
    string WindowsRelease,
    string Architecture,
    string CpuVendor,
    int CpuCores,
    int CpuThreads,
    double RamTotalGb,
    int GpuCount,
    string? PreflightSeverity,
    bool? DefenderActive,
    bool? RealTimeProtection,
    int? ActiveThreatCount,
    string HistoryIntegrity,
    string JournalStatus,
    string QuarantineStatus,
    string? HealthCheckSummary,
    IReadOnlyList<LocalActivityEntry> RecentActivity
);

internal static partial class SupportPackageExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string CreatePreview(SupportPackageData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return BuildSummary(data);
    }

    public static void Export(string destinationPath, SupportPackageData data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(data);

        using var file = new FileStream(destinationPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8);
        WriteEntry(archive, "resumo-suporte.txt", BuildSummary(data));

        var sanitizedActivity = data.RecentActivity
            .TakeLast(100)
            .Select(entry => entry with
            {
                Category = SanitizeCategory(entry.Category),
                Message = SanitizeMessage(entry.Message)
            })
            .ToArray();
        WriteEntry(archive, "historico-sanitizado.json", JsonSerializer.Serialize(sanitizedActivity, JsonOptions));
    }

    private static string BuildSummary(SupportPackageData data)
    {
        var lines = new[]
        {
            "MY TALI — PACOTE RÁPIDO DE SUPORTE",
            $"Gerado em UTC: {data.CreatedAtUtc:O}",
            $"Versão do app: {SanitizeField(data.AppVersion)}",
            "",
            "PRIVACIDADE",
            "Este pacote não inclui nome do computador/usuário, número de série, endereço IP/MAC, caminhos locais, nomes de arquivos em quarentena ou identificadores de sessão.",
            "O conteúdo é salvo apenas no local escolhido. O My Tali não envia este pacote pela internet.",
            "",
            "RESUMO DO WINDOWS E HARDWARE",
            $"Windows: {SanitizeField(data.WindowsEdition)} (build {data.WindowsBuild}, versão {SanitizeField(data.WindowsRelease)}, {SanitizeField(data.Architecture)})",
            $"Processador: fabricante {SanitizeField(data.CpuVendor)}, {data.CpuCores} núcleos / {data.CpuThreads} processadores lógicos",
            $"Memória RAM: {data.RamTotalGb:0.#} GB",
            $"GPUs detectadas: {data.GpuCount}",
            "",
            "VERIFICAÇÕES",
            $"Preflight: {SanitizeField(data.PreflightSeverity ?? "não executado nesta sessão")}",
            $"Defender ativo: {FormatNullable(data.DefenderActive)} · Proteção em tempo real: {FormatNullable(data.RealTimeProtection)} · Ameaças ativas reportadas: {data.ActiveThreatCount?.ToString() ?? "não consultado"}",
            $"Integridade do histórico local: {SanitizeField(data.HistoryIntegrity)}",
            $"Diário HMAC: {SanitizeField(data.JournalStatus)}",
            $"Quarentena: {SanitizeField(data.QuarantineStatus)}",
            $"Verificação SFC/DISM e reinicialização: {SanitizeField(data.HealthCheckSummary ?? "não executada nesta sessão")}",
            "",
            "O arquivo historico-sanitizado.json contém até 100 atividades recentes, com caminhos e identificadores de rede removidos."
        };
        return string.Join(Environment.NewLine, lines);
    }

    private static void WriteEntry(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }

    private static string SanitizeCategory(string? value)
    {
        string category = Regex.Replace(SanitizeField(value), @"[^\p{L}\p{N} _-]", string.Empty);
        return category.Length <= 64 ? category : category[..64];
    }

    private static string SanitizeMessage(string? value)
    {
        string text = LogSanitizer.Sanitize(value, maximumLength: 512);
        return SensitiveValueRegex().Replace(text, "$1[removido]");
    }

    private static string SanitizeField(string? value)
    {
        return LogSanitizer.Sanitize(value, maximumLength: 160);
    }

    private static string FormatNullable(bool? value) => value switch
    {
        true => "sim",
        false => "não",
        null => "não consultado"
    };

    [GeneratedRegex(@"(?i)(?:[A-Z]:\\|\\\\)[^,;<>""|]+")]
    private static partial Regex AbsolutePathRegex();

    [GeneratedRegex(@"(?i)\b(?:\d{1,3}\.){3}\d{1,3}\b|\b(?:[0-9a-f]{2}[:-]){5}[0-9a-f]{2}\b")]
    private static partial Regex NetworkAddressRegex();

    [GeneratedRegex(@"(?i)\b(serial(?: number)?|machine guid|ip(?:v4)?|dns|gateway|mac(?: address)?)\s*[:=]\s*[^,;]+")]
    private static partial Regex SensitiveValueRegex();

    [GeneratedRegex(@"\b[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}\b", RegexOptions.IgnoreCase)]
    private static partial Regex GuidRegex();
}
