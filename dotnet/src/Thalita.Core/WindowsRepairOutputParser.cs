namespace Thalita.Core;

/// <summary>Outcome categories for a Windows repair command. Never inferred from exit code alone.</summary>
public enum RepairOutcome
{
    /// <summary>Something was restored/repaired.</summary>
    Reparado,
    /// <summary>Checked and nothing needed repair / nothing to repair.</summary>
    NadaAReparar,
    /// <summary>Repair attempted/failed or could not be confirmed.</summary>
    NaoReparado,
    /// <summary>Operation completed but Windows requires a restart to finish.</summary>
    PrecisaReiniciar,
    /// <summary>Read-only check ran; integrity OK (no mutation).</summary>
    VerificadoOk
}

/// <summary>Parsed result of sfc / DISM output. Raw output retained separately for collapsed "detalhes".</summary>
public sealed record RepairCommandResult(
    string CommandLabel,
    RepairOutcome Outcome,
    string Headline,
    IReadOnlyList<string> RepairedItems,
    string? RestartNote,
    string RawOutput,
    int? ExitCode,
    string? Detail);

/// <summary>
/// Parses sfc (/scannow, /verifyonly) and DISM (/RestoreHealth, /CheckHealth) output (EN + PT-BR variants)
/// into a short, clear summary. Never trusts "operation completed successfully" alone; never dumps raw log in headline.
/// </summary>
public static class WindowsRepairOutputParser
{
    public static RepairCommandResult Parse(string commandLabel, string rawOutput, int? exitCode)
    {
        string raw = rawOutput ?? string.Empty;
        string norm = raw.ToLowerInvariant();
        var repairedItems = new List<string>();

        bool nothing = ContainsAny(norm,
            // sfc EN
            "found no integrity violations", "no integrity violations",
            // sfc PT
            "não encontrou violações de integridade", "nao encontrou violacoes de integridade", "não encontrou arquivos corrompidos",
            // DISM EN
            "no component store corruption detected", "no corruption", "nothing to repair",
            // DISM PT
            "nenhuma corrupção", "nenhuma corrupcao", "não foi detectada corrupção", "nada a reparar");

        bool repairedFlag = ContainsAny(norm,
            // sfc EN
            "found corrupt files and successfully repaired them", "successfully repaired", "repaired successfully",
            // sfc PT
            "reparou com sucesso", "reparados com sucesso", "arquivos corrompidos e reparou",
            // DISM EN
            "the restore operation completed successfully", "repair completed successfully",
            // DISM PT
            "restauração foi concluída com êxito", "restauracao foi concluida com exito", "operação de restauração concluída com êxito");

        bool failed = ContainsAny(norm,
            // sfc EN
            "unable to fix", "could not perform the requested operation", "windows resource protection found corrupt files but was unable",
            // sfc PT
            "não pôde reparar", "nao pode reparar", "não foi possível executar a operação solicitada",
            // DISM EN
            "cannot be repaired", "source files could not be found", "0x800f081f", "failed", "error:",
            // DISM PT
            "não pode ser reparado", "nao pode ser reparado", "não foram encontrados", "falha");

        bool restart = ContainsAny(norm,
            "restart windows", "restart the computer", "reinici", "reinicializ", "pending restart", "restart your computer");

        // "operation completed successfully" alone => success of the command, not proof of repair.
        bool commandSucceeded = ContainsAny(norm, "the operation completed successfully", "operação foi concluída com êxito", "operacao foi concluida com exito");

        // Capture short repaired-item lines (CBS / sfc "Repairing file..." / component lines), bounded.
        foreach (string line in raw.Split('\n', '\r'))
        {
            string t = line.Trim();
            if (t.Length is 0 or > 240) continue;
            string n = t.ToLowerInvariant();
            if (ContainsAny(n, "repairing", "repaired", "reparando", "reparado", "restoring", "restored", "restaurando", "restaurado"))
            {
                if (!repairedItems.Contains(t)) repairedItems.Add(t);
                if (repairedItems.Count >= 8) break;
            }
        }

        RepairOutcome outcome;
        string headline;
        if (failed && !repairedFlag)
        {
            outcome = RepairOutcome.NaoReparado;
            headline = "Não foi possível reparar tudo. Veja os detalhes; considere ponto de restauração/backup.";
        }
        else if (repairedFlag)
        {
            outcome = restart ? RepairOutcome.PrecisaReiniciar : RepairOutcome.Reparado;
            headline = restart
                ? "Reparos aplicados; é necessário reiniciar o Windows."
                : "Tudo bem: o Windows reparou o que precisava.";
        }
        else if (nothing)
        {
            outcome = commandLabel.Contains("verify", StringComparison.OrdinalIgnoreCase) || commandLabel.Contains("CheckHealth", StringComparison.OrdinalIgnoreCase)
                ? RepairOutcome.VerificadoOk
                : RepairOutcome.NadaAReparar;
            headline = "Tudo bem: nada precisou ser reparado.";
        }
        else if (restart)
        {
            outcome = RepairOutcome.PrecisaReiniciar;
            headline = "Concluído; é necessário reiniciar o Windows.";
        }
        else if (commandSucceeded)
        {
            outcome = nothing ? RepairOutcome.NadaAReparar : RepairOutcome.VerificadoOk;
            headline = "Tudo bem: comando concluído sem sinal de corrupção.";
        }
        else if (exitCode is int code && code != 0)
        {
            outcome = RepairOutcome.NaoReparado;
            headline = $"Não confirmado (código {code}). Veja os detalhes.";
        }
        else
        {
            outcome = RepairOutcome.VerificadoOk;
            headline = "Concluído; nenhum problema reportado.";
        }

        string? restartNote = restart ? "Reinício necessário para concluir." : null;
        return new RepairCommandResult(
            commandLabel, outcome, headline, repairedItems, restartNote,
            RawOutput: raw, ExitCode: exitCode,
            Detail: $"saída {raw.Length} caracteres" + (exitCode is int c ? $", código {c}" : ""));
    }

    /// <summary>Combine several repair commands into one short summary + list; raw kept collapsed.</summary>
    public static string Summarize(IReadOnlyList<RepairCommandResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var sb = new System.Text.StringBuilder();
        bool anyRestart = results.Any(r => r.Outcome == RepairOutcome.PrecisaReiniciar || r.RestartNote is not null);
        bool anyFailed = results.Any(r => r.Outcome == RepairOutcome.NaoReparado);
        bool anyRepaired = results.Any(r => r.Outcome == RepairOutcome.Reparado);
        bool allNothing = results.All(r => r.Outcome is RepairOutcome.NadaAReparar or RepairOutcome.VerificadoOk);

        string top = anyFailed ? "Não reparado: houve falha; veja detalhes."
            : anyRestart ? "Reparado/concluído; precisa reiniciar."
            : anyRepaired ? "Tudo bem: reparos aplicados."
            : allNothing ? "Tudo bem: nada a reparar."
            : "Concluído.";
        sb.Append(top).Append('\n');
        foreach (RepairCommandResult r in results)
        {
            sb.Append("• ").Append(r.CommandLabel).Append(": ").Append(r.Headline);
            if (r.RepairedItems.Count > 0)
                sb.Append(" (").Append(string.Join("; ", r.RepairedItems.Take(4))).Append(r.RepairedItems.Count > 4 ? "; …" : "").Append(')');
            sb.Append('\n');
        }
        if (anyRestart) sb.Append("⚠ Reinicie o Windows para concluir.\n");
        return sb.ToString().TrimEnd();
    }

    private static bool ContainsAny(string norm, params string[] needles) =>
        needles.Any(n => norm.Contains(n.ToLowerInvariant(), StringComparison.Ordinal));
}
