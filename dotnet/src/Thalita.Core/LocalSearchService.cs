using System.Globalization;
using System.Text;

namespace Thalita.Core;

public sealed record LocalSearchResult(string Title, string Description, string Section, string? Subsection);

/// <summary>Small, offline route index. Search text is never interpreted as a command.</summary>
public static class LocalSearchService
{
    private sealed record Entry(string Title, string Description, string Section, string? Subsection, string[] Terms);

    private static readonly Entry[] Entries =
    [
        new("Visão geral e hardware", "Processador, placa de vídeo, memória, discos e identificação do computador.", "dashboard", null,
            ["inicio", "visao geral", "computador", "pc", "hardware", "processador", "cpu", "gpu", "placa de video", "placa video", "rtx", "radeon", "intel arc", "memoria", "ram", "armazenamento", "ssd", "temperatura"]),
        new("Otimização e assistente", "Recomendações compatíveis, com simulação ativa por padrão.", "optimization", "wizard",
            ["otimizacao", "ajustes", "assistente", "perfil", "trabalho", "competitivo", "xmp", "expo", "clock", "frequencia da ram", "desempenho"]),
        new("Memória e RAM", "Consulte memória física disponível, compromisso do sistema e memória dos principais processos, sob demanda.", "optimization", "memory",
            ["memoria ram", "ram disponivel", "memoria disponivel", "memoria usada", "uso de memoria", "working set", "memoria privada", "commit", "memoria comprometida", "processos usando memoria"]),
        new("Rede", "Diagnóstico local de adaptadores, latência e configurações de rede.", "optimization", "network",
            ["rede", "internet", "ethernet", "wifi", "wi fi", "ping", "latencia", "adaptador", "dns"]),
        new("Limpeza e quarentena", "Confira a prévia de temporários permitidos e o estado da quarentena.", "cleanup", null,
            ["limpeza", "temporario", "temporarios", "quarentena", "liberar espaco", "lixo", "arquivos temporarios"]),
        new("Diagnóstico e segurança", "Consulte proteção do Windows e verificações de integridade.", "diagnostics", "health",
            ["diagnostico", "seguranca", "defender", "microsoft defender", "sfc", "dism", "integridade", "protecao", "hvci", "virus"]),
        new("Cópias e reversão", "Consulte os recursos de recuperação e reversão disponíveis nesta sessão.", "diagnostics", "backups",
            ["restaurar", "restauracao", "reverter", "reversao", "backup", "recuperacao", "desfazer", "voltar atras"]),
        new("Drivers", "Consulte versões identificadas e opções locais de exportação de backup.", "optimization", "hardware",
            ["driver", "drivers", "placa de video", "versao do driver", "backup de drivers", "atualizar driver"]),
        new("Monitores e VRR", "Consulte a frequência ativa detectada e orientações de fluidez.", "optimization", "hardware",
            ["monitor", "tela", "hz", "vrr", "freesync", "g sync", "gsync", "taxa de atualizacao", "resolucao"]),
        new("Laboratório e medições", "Apresente histórico e comparação de medições de desempenho.", "perflab", null,
            ["laboratorio", "benchmark", "presentmon", "fps", "frametime", "1% low", "comparacao", "medicao", "captura"]),
        new("Consultor local", "Orientações técnicas offline; não é um serviço Gemini nem executa comandos.", "aispecialist", null,
            ["consultor", "especialista", "ia", "ajuda", "pergunta", "gemini"]),
        new("Histórico de atividades", "Pesquise e exporte o diário local desta instalação.", "history", null,
            ["historico", "atividade", "atividades", "diario", "registro", "exportar"]),
        new("Preferências", "Altere tema e opções disponíveis nesta versão.", "settings", null,
            ["preferencia", "preferencias", "tema", "claro", "escuro", "automatico", "configuracao", "configuracoes"])
    ];

    public static IReadOnlyList<LocalSearchResult> Search(string? query, int maxResults = 6)
    {
        string normalized = Normalize(query ?? string.Empty);
        if (normalized.Length < 2 || maxResults < 1) return Array.Empty<LocalSearchResult>();

        var queryTerms = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(term => term.Length >= 3)
            .ToArray();
        return Entries
            .Select(entry =>
            {
                string[] terms = entry.Terms.Select(Normalize).ToArray();
                int score = terms.Any(term => term == normalized) ? 100 : 0;
                score += terms.Any(term => term.StartsWith(normalized, StringComparison.Ordinal)) ? 30 : 0;
                score += queryTerms.Count(q => terms.Any(term => term.Split(' ').Any(word => word.StartsWith(q, StringComparison.Ordinal)))) * 10;
                return (Entry: entry, Score: score);
            })
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Entry.Title, StringComparer.CurrentCulture)
            .Take(maxResults)
            .Select(x => new LocalSearchResult(x.Entry.Title, x.Entry.Description, x.Entry.Section, x.Entry.Subsection))
            .ToArray();
    }

    private static string Normalize(string value)
    {
        string decomposed = value.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var result = new StringBuilder(decomposed.Length);
        foreach (char ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            result.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        }
        return string.Join(" ", result.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
