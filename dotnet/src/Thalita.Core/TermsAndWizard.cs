using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Thalita.Core;

public static class TermsRepository
{
    public const string CurrentVersion = "3.0.0-r4";

    /// <summary>Schema version for terms.json; corrupted/unknown files are treated as "not accepted" (safe default).</summary>
    public const int CurrentSchemaVersion = 1;

    public static IReadOnlyList<TermsSection> Sections { get; } = new[]
    {
        new TermsSection("01", "Natureza técnica da ferramenta",
            "My Tali é uma plataforma de diagnóstico, auditoria e ajuste controlado do Windows 11. Alterações no registro, serviços ou energia são opcionais e exigem confirmação explícita."),
        new TermsSection("02", "Sem promessas artificiais de desempenho",
            "Ganho de FPS, latência ou estabilidade depende de arquitetura de hardware, jogo, driver e rota de rede. Resultados reais devem ser medidos com PresentMon (N >= 5)."),
        new TermsSection("03", "Modo Simulação como padrão seguro",
            "Todas as ações iniciam em Modo Simulação (sem mutação). A Aplicação Real só ocorre quando autorizada via Broker tipado."),
        new TermsSection("04", "Compatibilidade individualizada por hardware",
            "O assistente apresenta o risco e permite aceitar, recusar ou pular ajustes experimentais quando o teste tem implementação e reversão registradas. Incompatibilidades físicas ou bloqueios de segurança conhecidos (ameaça, sistema crítico, dispositivo gerenciado e bloqueio UEFI confirmado) continuam protegidos."),
        new TermsSection("05", "Bloqueios universais preservados (BLK-01 a BLK-24)",
            "Nenhum modo, atalho ou recomendação de IA pode desativar serviços essenciais (RpcSs, Winmgmt, TrustedInstaller), Defender em tempo real ou limpar pastas pessoais/caches de shader indiscriminadamente."),
        new TermsSection("06", "Verificação de integridade recomendada",
            "Antes de aplicar otimizações, o sistema recomenda checar DISM /CheckHealth e sfc /verifyonly. Pular esta etapa é permitido mediante ciência registrada no log auditável, mantendo os bloqueios de segurança rígidos."),
        new TermsSection("07", "Reparos do sistema exigem consentimento",
            "Comandos de reparo como DISM /RestoreHealth e sfc /scannow nunca executam em segundo plano sem sua aprovação explícita."),
        new TermsSection("08", "Reversibilidade transacional HMAC-SHA256",
            "Cada mutação real grava estado anterior exato (BeforeState) em diário encadeado (.jsonl) para reversão idempotente."),
        new TermsSection("09", "Quarentena segura na limpeza (WAL + SHA-256)",
            "Limpeza restringe-se estritamente a temporários de baixo risco e relatórios WER com quarentena recuperável antes de qualquer remoção definitiva."),
        new TermsSection("10", "Privacidade e armazenamento local",
            "Diagnósticos de hardware, termos aceitos e logs de auditoria permanecem localmente em %LocalAppData% e %ProgramData%\\ProjectThalita."),
        new TermsSection("11", "Limites da rede e internet",
            "Ajustes de rede tratam o adaptador e a pilha local do Windows; My Tali não controla rotas externas de operadoras ou servidores de jogos."),
        new TermsSection("12", "Caráter estritamente consultivo da IA",
            "O Especialista em Hardware e Windows integrado apenas explica comandos, riscos, compatibilidade e evidências (A–E). Ele nunca executa alterações por conta própria."),
        new TermsSection("13", "Responsabilidade por reinicialização e backups",
            "Ajustes marcados com reinicialização (ex.: HAGS ou HVCI) só entram em vigor após reiniciar o Windows. Recomenda-se ponto de restauração e backup prévio de drivers."),
        new TermsSection("14", "Validade por versão e reaceite",
            "Alterações estruturais nestes termos incrementam a versão exigindo nova leitura e aceite explícito antes de operações protegidas."),
        new TermsSection("15", "Escolha informada por etapa",
            "Você pode aceitar uma alteração depois de ler o risco, recusá-la sem aplicar ou pular a etapa. Ações reais exigem confirmação do Broker; o My Tali tenta criar e verificar um ponto de restauração antes de mudar configurações do Windows, e algumas mudanças exigem reinicialização. Se o Windows recusar o ponto, o Broker mostra um aviso uma única vez por sessão administrativa. Se você autorizar, ações elegíveis continuam com as confirmações normais, registro HMAC e verificações disponíveis, porém sem a proteção abrangente do ponto. A quarentena usa WAL próprio; a exclusão definitiva não é recuperada pelo System Restore. Isso não substitui backup. A escolha não contorna ameaças ativas, integridade crítica, gerenciamento organizacional, incompatibilidade de hardware ou bloqueio UEFI confirmado.")
    };

    /// <summary>
    /// True on first use on this machine, if not accepted, if the terms version changed, OR if the recorded
    /// terms hash does not match the current terms text. A corrupted/unreadable record counts as not accepted.
    /// </summary>
    public static bool NeedsReacceptance(TermsAcceptanceRecord? record) =>
        record is null || !record.Accepted ||
        !string.Equals(record.Version, CurrentVersion, StringComparison.Ordinal) ||
        !string.Equals(record.TermsHash ?? ComputeTermsHash(), ComputeTermsHash(), StringComparison.OrdinalIgnoreCase);

    /// <summary>SHA-256 of the exact current terms text + version. Changing any term invalidates prior acceptance.</summary>
    public static string ComputeTermsHash()
    {
        var sb = new StringBuilder();
        sb.Append(CurrentVersion).Append('\n');
        foreach (TermsSection s in Sections)
            sb.Append(s.Id).Append('\u001f').Append(s.Title).Append('\u001f').Append(s.Summary).Append('\n');
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static bool CanExecuteProtectedOperation(TermsAcceptanceRecord? record) =>
        !NeedsReacceptance(record);

    /// <summary>Per-user terms path (compat): %LocalAppData%\ProjectThalita\terms.json.</summary>
    public static string GetPersistencePath()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ProjectThalita");
        return Path.Combine(dir, "terms.json");
    }

    /// <summary>
    /// Machine-level terms path: %ProgramData%\ProjectThalita\terms.json. Acceptance is recorded once per machine.
    /// Requires write permission for machine-wide recording; callers fall back to per-user if not writable.
    /// </summary>
    public static string GetMachinePersistencePath()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ProjectThalita");
        return Path.Combine(dir, "terms.json");
    }

    /// <summary>Whether machine-level acceptance is recorded for this machine (any readable store).</summary>
    public static bool IsMachineAccepted() => !NeedsReacceptance(LoadMachineOrUser());

    public static TermsAcceptanceRecord? LoadFromLocalAppData() => ReadRecordSafe(GetPersistencePath());

    /// <summary>Machine-level record; null if absent or corrupted (safe default = not accepted).</summary>
    public static TermsAcceptanceRecord? LoadMachine() => ReadRecordSafe(GetMachinePersistencePath());

    /// <summary>Prefer a valid machine-level acceptance; otherwise fall back to per-user record.</summary>
    public static TermsAcceptanceRecord? LoadMachineOrUser()
    {
        TermsAcceptanceRecord? machine = LoadMachine();
        if (!NeedsReacceptance(machine)) return machine;
        TermsAcceptanceRecord? user = LoadFromLocalAppData();
        return !NeedsReacceptance(user) ? user : (machine ?? user);
    }

    /// <summary>Corruption-proof read: never throws; corrupted JSON/IO returns null.</summary>
    public static TermsAcceptanceRecord? ReadRecordSafe(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            byte[] raw = File.ReadAllBytes(path);
            if (raw.Length == 0) return null;
            // reject absurd sizes defensively
            if (raw.Length > 1_000_000) return null;
            var record = JsonSerializer.Deserialize<TermsAcceptanceRecord>(raw);
            return record;
        }
        catch
        {
            return null;
        }
    }

    public static void SaveToLocalAppData(TermsAcceptanceRecord record) => SaveAtomic(GetPersistencePath(), record);

    /// <summary>Machine-level save; returns false if not writable (caller should fall back to per-user).</summary>
    public static bool TrySaveMachine(TermsAcceptanceRecord record)
    {
        try { SaveAtomic(GetMachinePersistencePath(), record); return true; }
        catch { return false; }
    }

    /// <summary>Convenience: record acceptance for THIS machine. Prefers machine-level; falls back to per-user.</summary>
    public static TermsAcceptanceRecord SaveAcceptanceMachineOrUser(string userName)
    {
        var record = new TermsAcceptanceRecord(true, CurrentVersion, DateTimeOffset.UtcNow, Environment.MachineName)
        {
            TermsHash = ComputeTermsHash(),
            SchemaVersion = CurrentSchemaVersion,
            UserName = string.IsNullOrWhiteSpace(userName) ? Environment.UserName : userName
        };
        if (!TrySaveMachine(record)) SaveToLocalAppData(record);
        return record;
    }

    /// <summary>Atomic write: temp file + flush + rename. Corruption cannot leave a half-written terms.json.</summary>
    public static void SaveAtomic(string path, TermsAcceptanceRecord record)
    {
        string dir = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("Pasta de termos inválida.");
        Directory.CreateDirectory(dir);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(record, new JsonSerializerOptions { WriteIndented = true });
        string temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }
}

public static class WizardEngine
{
    public static IntegrityGateState BuildIntegrityVerificationState(
        bool? freeSpaceOk,
        bool servicesHealthy,
        PreflightSeverity severity,
        string dismStatus,
        string sfcStatus)
    {
        if (severity is PreflightSeverity.Threat or PreflightSeverity.Critical || freeSpaceOk == false)
        {
            return new IntegrityGateState(
                IntegrityGateStatus.VerifiedCritical,
                DateTimeOffset.UtcNow,
                $"Atenção crítica na integridade/segurança: Severidade={severity}, EspaçoOk={freeSpaceOk}. DISM: {dismStatus} | SFC: {sfcStatus}",
                RiskAcknowledged: false,
                HardSafetyBlocksPreserved: true);
        }

        bool dismVerifiedClear = IsVerifiedClear(dismStatus);
        bool sfcVerifiedClear = IsVerifiedClear(sfcStatus);
        if (severity == PreflightSeverity.Attention || freeSpaceOk is null || !servicesHealthy ||
            !dismVerifiedClear || !sfcVerifiedClear)
        {
            return new IntegrityGateState(
                IntegrityGateStatus.VerifiedAttention,
                DateTimeOffset.UtcNow,
                $"Não foi possível confirmar todos os itens de integridade. Isso não significa, por si só, que o Windows esteja corrompido. DISM: {dismStatus} | SFC: {sfcStatus}",
                RiskAcknowledged: false,
                HardSafetyBlocksPreserved: true);
        }

        return new IntegrityGateState(
            IntegrityGateStatus.VerifiedNormal,
            DateTimeOffset.UtcNow,
            $"Windows íntegro e seguro para otimizações compatíveis. DISM: {dismStatus} | SFC: {sfcStatus}",
            RiskAcknowledged: false,
            HardSafetyBlocksPreserved: true);
    }

    private static bool IsVerifiedClear(string status) =>
        status.StartsWith("Verificado sem alterações:", StringComparison.OrdinalIgnoreCase);

    public static IntegrityGateState BuildSkippedIntegrityState(bool riskAcknowledged)
    {
        if (!riskAcknowledged)
            throw new InvalidOperationException("Pular a verificação de integridade exige confirmação explícita de ciência de risco.");

        return new IntegrityGateState(
            IntegrityGateStatus.SkippedWithRisk,
            DateTimeOffset.UtcNow,
            "Verificação de integridade pulada por conta e risco do usuário. Bloqueios rígidos (BLK-01..24, Ameaça e Hardware incompatível) permanecem ativos.",
            RiskAcknowledged: true,
            HardSafetyBlocksPreserved: true);
    }

    public static IReadOnlyList<SequentialWizardStep> BuildSequentialSteps(SystemSnapshot snap, WizardGoal goal)
    {
        var evals = CatalogRepository.Evaluate(snap).Select(item => item.ForDisplay());

        Func<CatalogEvaluation, int> prioritySelector = ev =>
        {
            string cat = ev.Item.Category;
            return goal switch
            {
                WizardGoal.GamingCompetitivo => cat switch
                {
                    "Essencial" => 1,
                    "Gamer" => 2,
                    "Periféricos" => 3,
                    "Rede" => 4,
                    "Privacidade" => 5,
                    _ => 6
                },
                WizardGoal.BaixaLatencia => cat switch
                {
                    "Periféricos" => 1,
                    "Rede" => 2,
                    "Gamer" => 3,
                    "Essencial" => 4,
                    _ => 6
                },
                WizardGoal.ProdutividadeEstavel => cat switch
                {
                    "Essencial" => 1,
                    "Privacidade" => 2,
                    "Rede" => 3,
                    _ => 9
                },
                WizardGoal.LimpezaSeguro => cat switch
                {
                    "Essencial" => 1,
                    "Privacidade" => 2,
                    _ => 8
                },
                _ => cat switch
                {
                    "Essencial" => 1,
                    "Rede" => 2,
                    "Periféricos" => 3,
                    "Privacidade" => 4,
                    "Gamer" => 5,
                    _ => 6
                }
            };
        };

        var filtered = evals
            .Where(ev =>
            {
                if (goal == WizardGoal.ProdutividadeEstavel && ev.Item.Risk >= RiskLevel.Medio)
                    return false;
                if (goal == WizardGoal.LimpezaSeguro && ev.Item.Category is not ("Essencial" or "Privacidade"))
                    return false;
                return true;
            })
            .OrderByDescending(ev => ev.Applies && ev.Needed)
            .ThenByDescending(ev => ev.Applies)
            .ThenBy(prioritySelector)
            .ToList();

        var steps = new List<SequentialWizardStep>(filtered.Count);
        for (int i = 0; i < filtered.Count; i++)
        {
            var ev = filtered[i];
            steps.Add(new SequentialWizardStep(
                StepNumber: i + 1,
                TotalSteps: filtered.Count,
                Evaluation: ev,
                PlainTitle: ev.Item.Name,
                WhyRecommended: ev.Applies
                    ? (ev.Item.PlainSummary ?? ev.Item.Objective)
                    : $"Não aplicável neste PC: {ev.ReasonIfNot}",
                ExpectedBenefit: ev.Item.ExpectedBenefit,
                RisksAndSideEffects: $"Risco {ev.Item.Risk}. {ev.Item.SideEffects}",
                CompatibilityText: ev.Applies
                    ? $"Compatível com {snap.MachineModel} ({ev.Item.CompatibleHardware})"
                    : $"Bloqueado: {ev.ReasonIfNot}",
                EvidenceSummary: $"Funcionamento: Grau {ev.Item.FuncEvidence} | Ganho esperado: Grau {ev.Item.GainEvidence}",
                TechnicalCommand: ev.Item.CommandPreview ?? $"{ev.Item.ApplyMethod} → {ev.Item.TargetSystemPath}",
                RollbackCommand: ev.Item.RollbackMethod,
                RequiresReboot: ev.Item.RequiresReboot,
                CanApply: ev.Applies
            ));
        }
        return steps;
    }
}
