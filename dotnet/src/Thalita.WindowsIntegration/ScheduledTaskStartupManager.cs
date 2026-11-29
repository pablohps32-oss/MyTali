using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using Thalita.Core;

namespace Thalita.WindowsIntegration;

public sealed record ScheduledTaskStartupAssessment(bool CanManage, bool IsProtected, string Note);
public enum ScheduledTaskRollbackDecision { RestorePrevious, AlreadyRestored, Conflict }

/// <summary>Inspects third-party startup tasks and changes only their enabled flag.</summary>
public static class ScheduledTaskStartupManager
{
    private const int TaskEnumHidden = 1;
    private const int MaximumTasks = 2000;
    private const int MaximumFolderDepth = 16;

    public static IReadOnlyList<StartupEntry> ReadEntries()
    {
        if (!OperatingSystem.IsWindows()) return Array.Empty<StartupEntry>();
        object? service = null;
        var entries = new List<StartupEntry>();
        try
        {
            Type? serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType is null) return Array.Empty<StartupEntry>();
            service = Activator.CreateInstance(serviceType);
            if (service is null) return Array.Empty<StartupEntry>();
            dynamic scheduler = service;
            scheduler.Connect();
            object root = scheduler.GetFolder("\\");
            try { CollectFolder(root, entries, 0); }
            finally { ReleaseCom(root); }
        }
        catch { return entries; }
        finally { ReleaseCom(service); }

        return entries.OrderBy(x => x.Enabled ? 0 : 1)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Take(MaximumTasks)
            .ToArray();
    }

    public static ScheduledTaskStartupState? ReadTask(string taskPath)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("A leitura do Agendador de Tarefas requer Windows.");
        if (!IsValidTaskPath(taskPath)) throw new ArgumentException("Caminho da tarefa inválido.", nameof(taskPath));

        object? service = null;
        object? folder = null;
        object? task = null;
        try
        {
            Type? serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType is null) throw new InvalidOperationException("O Agendador de Tarefas não está disponível.");
            service = Activator.CreateInstance(serviceType) ?? throw new InvalidOperationException("Não foi possível abrir o Agendador de Tarefas.");
            dynamic scheduler = service;
            scheduler.Connect();
            string folderPath = GetFolderPath(taskPath);
            string taskName = GetTaskName(taskPath);
            folder = scheduler.GetFolder(folderPath);
            dynamic taskFolder = folder;
            task = taskFolder.GetTask(taskName);
            return ReadTaskState(task);
        }
        catch (COMException ex) when ((uint)ex.HResult == 0x80070002 || (uint)ex.HResult == 0x8004130F)
        {
            return null;
        }
        finally { ReleaseCom(task); ReleaseCom(folder); ReleaseCom(service); }
    }

    public static void SetEnabled(string taskPath, bool enabled, string? expectedIdentitySha256 = null)
    {
        ScheduledTaskStartupState? current = ReadTask(taskPath);
        if (current is null) throw new InvalidOperationException("A tarefa selecionada não existe mais.");
        if (!string.IsNullOrWhiteSpace(expectedIdentitySha256) &&
            !string.Equals(current.IdentitySha256, expectedIdentitySha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A tarefa foi modificada depois da leitura; a alteração foi bloqueada.");
        ScheduledTaskStartupAssessment assessment = AssessManagement(current.Path, current.Author, current.ActionCount,
            current.ExecutablePath, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), current.IdentitySha256);
        if (!assessment.CanManage) throw new InvalidOperationException(assessment.Note);
        if (current.Enabled == enabled) return;

        object? service = null;
        object? folder = null;
        object? task = null;
        try
        {
            Type? serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType is null) throw new InvalidOperationException("O Agendador de Tarefas não está disponível.");
            service = Activator.CreateInstance(serviceType) ?? throw new InvalidOperationException("Não foi possível abrir o Agendador de Tarefas.");
            dynamic scheduler = service;
            scheduler.Connect();
            folder = scheduler.GetFolder(GetFolderPath(taskPath));
            dynamic taskFolder = folder;
            task = taskFolder.GetTask(GetTaskName(taskPath));
            dynamic registeredTask = task;
            registeredTask.Enabled = enabled;
        }
        finally { ReleaseCom(task); ReleaseCom(folder); ReleaseCom(service); }

        ScheduledTaskStartupState? updated = ReadTask(taskPath);
        if (updated is null || updated.Enabled != enabled)
            throw new InvalidOperationException("O Windows não confirmou o novo estado da tarefa.");
    }

    public static ScheduledTaskStartupAssessment AssessManagement(
        string taskPath, string? author, int actionCount, string? executablePath,
        string programFiles, string programFilesX86, string? identitySha256 = null)
    {
        if (!IsValidTaskPath(taskPath)) return new(false, true, "Caminho da tarefa inválido; alteração protegida.");
        if (taskPath.StartsWith("\\Microsoft\\", StringComparison.OrdinalIgnoreCase))
            return new(false, true, "Tarefa da Microsoft protegida.");
        if (taskPath.Count(c => c == '\\') < 2)
            return new(false, true, "Tarefas na raiz do Agendador não são alteráveis nesta versão.");
        if (!string.IsNullOrWhiteSpace(author) && (author.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) ||
            author.Contains("Windows", StringComparison.OrdinalIgnoreCase)))
            return new(false, true, "Tarefa identificada como componente da Microsoft/Windows; alteração bloqueada.");
        if (actionCount != 1)
            return new(false, true, "A tarefa não possui uma única ação executável verificável.");
        if (identitySha256 is not null && !System.Text.RegularExpressions.Regex.IsMatch(identitySha256, "^[A-Fa-f0-9]{64}$"))
            return new(false, true, "A identidade criptográfica da tarefa não pôde ser confirmada.");
        if (!TryResolveExecutablePath(executablePath, out string executable))
            return new(false, true, "Executável da tarefa não pôde ser identificado com segurança.");
        if (IsUnderDirectory(executable, Environment.GetFolderPath(Environment.SpecialFolder.Windows)))
            return new(false, true, "Tarefa executada a partir da pasta do Windows; alteração bloqueada.");
        if (!IsUnderDirectory(executable, programFiles) && !IsUnderDirectory(executable, programFilesX86))
            return new(false, true, "Somente tarefas de aplicativos identificados nas pastas de Programas podem ser alteradas.");
        return new(true, false, "Tarefa de aplicativo externo identificada. A mudança afeta execuções agendadas futuras; uma execução em andamento não será parada.");
    }

    public static bool IsValidTaskPath(string? taskPath)
    {
        if (string.IsNullOrWhiteSpace(taskPath) || taskPath.Length > 260 || taskPath[0] != '\\' || taskPath.Contains('/') ||
            taskPath.EndsWith('\\') || taskPath.Contains("\\\\", StringComparison.Ordinal)) return false;
        if (taskPath.Any(char.IsControl) || taskPath.Any(c => c is '<' or '>' or '"' or '|' or '?' or '*')) return false;
        string[] segments = taskPath.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length >= 2 && segments.All(s => s is not ("." or ".."));
    }

    public static ScheduledTaskRollbackDecision DecideRollback(bool current, bool before, bool expected)
    {
        if (before == expected) return ScheduledTaskRollbackDecision.Conflict;
        if (current == expected) return ScheduledTaskRollbackDecision.RestorePrevious;
        if (current == before) return ScheduledTaskRollbackDecision.AlreadyRestored;
        return ScheduledTaskRollbackDecision.Conflict;
    }

    private static void CollectFolder(object folder, List<StartupEntry> entries, int depth)
    {
        if (depth > MaximumFolderDepth || entries.Count >= MaximumTasks) return;
        dynamic taskFolder = folder;
        object? tasks = null;
        object? folders = null;
        try
        {
            tasks = taskFolder.GetTasks(TaskEnumHidden);
            dynamic taskCollection = tasks;
            int taskCount = Math.Min(Convert.ToInt32(taskCollection.Count), MaximumTasks - entries.Count);
            for (int i = 1; i <= taskCount; i++)
            {
                object? task = null;
                try
                {
                    task = taskCollection.Item(i);
                    ScheduledTaskStartupState state = ReadTaskState(task);
                    ScheduledTaskStartupAssessment assessment = AssessManagement(state.Path, state.Author, state.ActionCount,
                        state.ExecutablePath, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), state.IdentitySha256);
                    entries.Add(new StartupEntry(
                        $"task:{state.Path}", state.Name, state.Author, "Tarefa agendada", state.Enabled, assessment.IsProtected)
                    {
                        SourceType = StartupEntry.ScheduledTaskSource,
                        TaskPath = state.Path,
                        TaskExecutablePath = state.ExecutablePath,
                        TaskAuthor = state.Author,
                        TaskIdentitySha256 = state.IdentitySha256,
                        ServiceManagementNote = assessment.Note,
                        CanManage = assessment.CanManage
                    });
                }
                catch { }
                finally { ReleaseCom(task); }
                if (entries.Count >= MaximumTasks) break;
            }
        }
        catch { }
        finally { ReleaseCom(tasks); }

        try
        {
            folders = taskFolder.GetFolders(0);
            dynamic folderCollection = folders;
            int folderCount = Math.Min(Convert.ToInt32(folderCollection.Count), MaximumTasks);
            for (int i = 1; i <= folderCount && entries.Count < MaximumTasks; i++)
            {
                object? child = null;
                try { child = folderCollection.Item(i); CollectFolder(child, entries, depth + 1); }
                catch { }
                finally { ReleaseCom(child); }
            }
        }
        catch { }
        finally { ReleaseCom(folders); }
    }

    private static ScheduledTaskStartupState ReadTaskState(object task)
    {
        dynamic registeredTask = task;
        string path = Convert.ToString(registeredTask.Path) ?? string.Empty;
        string name = Convert.ToString(registeredTask.Name) ?? GetTaskName(path);
        bool enabled = Convert.ToBoolean(registeredTask.Enabled);
        object? definition = null;
        object? registration = null;
        object? actions = null;
        try
        {
            definition = registeredTask.Definition;
            dynamic taskDefinition = definition;
            registration = taskDefinition.RegistrationInfo;
            dynamic registrationInfo = registration;
            string author = Convert.ToString(registrationInfo.Author) ?? string.Empty;
            actions = taskDefinition.Actions;
            dynamic actionCollection = actions;
            int actionCount = Convert.ToInt32(actionCollection.Count);
            string? executablePath = null;
            if (actionCount == 1)
            {
                object? action = null;
                try
                {
                    action = actionCollection.Item(1);
                    dynamic taskAction = action;
                    if (Convert.ToInt32(taskAction.Type) == 0)
                        executablePath = Convert.ToString(taskAction.Path);
                }
                finally { ReleaseCom(action); }
            }
            string identityHash = ComputeIdentityHash(Convert.ToString(registeredTask.Xml) ?? string.Empty);
            return new ScheduledTaskStartupState(path, name, enabled, author, actionCount, executablePath, identityHash);
        }
        finally { ReleaseCom(actions); ReleaseCom(registration); ReleaseCom(definition); }
    }

    private static string ComputeIdentityHash(string taskXml)
    {
        try
        {
            var document = new XmlDocument { XmlResolver = null };
            document.LoadXml(taskXml);
            XmlNode? enabled = document.SelectSingleNode("//*[local-name()='Settings']/*[local-name()='Enabled']");
            enabled?.ParentNode?.RemoveChild(enabled);
            byte[] bytes = Encoding.UTF8.GetBytes(document.OuterXml);
            return Convert.ToHexString(SHA256.HashData(bytes));
        }
        catch { return string.Empty; }
    }

    private static bool TryResolveExecutablePath(string? value, out string path)
    {
        path = string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return false;
        string expanded = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
        if (!Path.IsPathFullyQualified(expanded)) return false;
        try { path = Path.GetFullPath(expanded); return true; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private static bool IsUnderDirectory(string path, string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return false;
        try
        {
            string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string full = Path.GetFullPath(path);
            return full.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static string GetFolderPath(string taskPath)
    {
        int lastSeparator = taskPath.LastIndexOf('\\');
        return lastSeparator <= 0 ? "\\" : taskPath[..lastSeparator];
    }

    private static string GetTaskName(string taskPath) => taskPath[(taskPath.LastIndexOf('\\') + 1)..];

    private static void ReleaseCom(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            try { Marshal.ReleaseComObject(value); } catch { }
        }
    }
}

public sealed record ScheduledTaskStartupState(
    string Path,
    string Name,
    bool Enabled,
    string Author,
    int ActionCount,
    string? ExecutablePath,
    string IdentitySha256);
