using System.Runtime.InteropServices;

namespace Thalita.WindowsIntegration;

public sealed record CeipScheduledTaskState(string TaskPath, string TaskName, bool Enabled);

public sealed record OptionalPrivacyTaskDefinition(string TaskPath, string TaskName);

public enum OptionalPrivacyTaskRollbackDecision
{
    RestoreOriginal,
    AlreadyOriginal,
    Conflict
}

/// <summary>
/// Reads and toggles only exact optional diagnostic tasks through the Windows Task Scheduler COM API.
/// Paths and names are constants; callers cannot supply arbitrary task paths or execute task actions.
/// </summary>
public static class WindowsCeipTaskScheduler
{
    public const string TaskPath = @"\Microsoft\Windows\Customer Experience Improvement Program\";

    private static readonly OptionalPrivacyTaskDefinition[] Definitions =
    [
        new(TaskPath, "Consolidator"),
        new(TaskPath, "KernelCeipTask"),
        new(TaskPath, "UsbCeip"),
        new(TaskPath, "Uploader"),
        new(@"\Microsoft\Windows\Bluetooth\", "BthSQM"),
        new(@"\Microsoft\Windows\DiskDiagnostic\", "DiskDiagnosticDataCollector"),
        new(@"\Microsoft\Windows\Windows Error Reporting\", "QueueReporting"),
        new(@"\Microsoft\Windows\NetTrace\", "GatherNetworkInfo")
    ];

    public static IReadOnlyList<OptionalPrivacyTaskDefinition> AllowedTaskDefinitions { get; } = Array.AsReadOnly(Definitions);

    // Kept as a name-only helper for existing presentation/tests. Authorization always requires the exact pair.
    public static bool IsAllowedTaskName(string? taskName) =>
        taskName is not null && Definitions.Any(item => item.TaskName.Equals(taskName, StringComparison.OrdinalIgnoreCase));

    public static bool IsAllowedTaskPath(string? taskPath) =>
        taskPath is not null && Definitions.Any(item => item.TaskPath.Equals(taskPath, StringComparison.OrdinalIgnoreCase));

    public static bool IsAllowedTask(string? taskPath, string? taskName) =>
        taskPath is not null && taskName is not null &&
        Definitions.Any(item => item.TaskPath.Equals(taskPath, StringComparison.OrdinalIgnoreCase) &&
            item.TaskName.Equals(taskName, StringComparison.OrdinalIgnoreCase));

    public static OptionalPrivacyTaskRollbackDecision DecideRollback(bool? currentEnabled, bool originalEnabled, bool expectedEnabled) =>
        currentEnabled is null
            ? OptionalPrivacyTaskRollbackDecision.Conflict
            : currentEnabled.Value == expectedEnabled
                ? OptionalPrivacyTaskRollbackDecision.RestoreOriginal
                : currentEnabled.Value == originalEnabled
                    ? OptionalPrivacyTaskRollbackDecision.AlreadyOriginal
                    : OptionalPrivacyTaskRollbackDecision.Conflict;

    public static IReadOnlyList<CeipScheduledTaskState> ReadStates()
    {
        var states = new List<CeipScheduledTaskState>();
        foreach (IGrouping<string, OptionalPrivacyTaskDefinition> group in Definitions.GroupBy(x => x.TaskPath, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                using var connection = new TaskSchedulerConnection(group.Key);
                object collectionObject = connection.Folder.GetTasks(1);
                try
                {
                    dynamic collection = collectionObject;
                    int count = Convert.ToInt32(collection.Count, System.Globalization.CultureInfo.InvariantCulture);
                    for (int index = 1; index <= count; index++)
                    {
                        object taskObject = collection.Item(index);
                        try
                        {
                            dynamic task = taskObject;
                            string taskName = Convert.ToString(task.Name, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                            if (!IsAllowedTask(group.Key, taskName)) continue;
                            string fullTaskPath = Convert.ToString(task.Path, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                            if (!string.Equals(fullTaskPath, string.Concat(group.Key, taskName), StringComparison.OrdinalIgnoreCase)) continue;
                            bool enabled = Convert.ToBoolean(task.Enabled, System.Globalization.CultureInfo.InvariantCulture);
                            states.Add(new CeipScheduledTaskState(group.Key, taskName, enabled));
                        }
                        finally
                        {
                            ReleaseComObject(taskObject);
                        }
                    }
                }
                finally
                {
                    ReleaseComObject(collectionObject);
                }
            }
            catch (COMException ex) when (IsMissingFolder(ex.HResult))
            {
                // Some Windows editions omit optional task folders. This is not permission to mutate any other task.
            }
        }
        return states;
    }

    public static bool ReadEnabled(string taskPath, string taskName)
    {
        ValidateTask(taskPath, taskName);
        using var connection = new TaskSchedulerConnection(taskPath);
        object taskObject = connection.Folder.GetTask(taskName);
        try
        {
            dynamic task = taskObject;
            ValidateReturnedTask(task, taskPath, taskName);
            return Convert.ToBoolean(task.Enabled, System.Globalization.CultureInfo.InvariantCulture);
        }
        finally
        {
            ReleaseComObject(taskObject);
        }
    }

    public static void SetEnabled(string taskPath, string taskName, bool enabled)
    {
        ValidateTask(taskPath, taskName);
        using var connection = new TaskSchedulerConnection(taskPath);
        object taskObject = connection.Folder.GetTask(taskName);
        try
        {
            dynamic task = taskObject;
            ValidateReturnedTask(task, taskPath, taskName);
            task.Enabled = enabled;
        }
        finally
        {
            ReleaseComObject(taskObject);
        }
    }

    private static void ValidateTask(string taskPath, string taskName)
    {
        if (!IsAllowedTask(taskPath, taskName))
            throw new InvalidDataException("A tarefa não corresponde ao caminho e nome opcionais permitidos.");
    }

    private static void ValidateReturnedTask(dynamic task, string taskPath, string taskName)
    {
        string returnedName = Convert.ToString(task.Name, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        string returnedPath = Convert.ToString(task.Path, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        if (!IsAllowedTask(taskPath, taskName) || !returnedName.Equals(taskName, StringComparison.OrdinalIgnoreCase) ||
            !returnedPath.Equals(string.Concat(taskPath, taskName), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("O Agendador retornou uma tarefa diferente da allowlist exata.");
    }

    private static bool IsMissingFolder(int hresult) =>
        hresult is unchecked((int)0x80070002) or unchecked((int)0x80070003) or unchecked((int)0x8004130F);

    private static void ReleaseComObject(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
            Marshal.FinalReleaseComObject(value);
    }

    private sealed class TaskSchedulerConnection : IDisposable
    {
        private readonly object _serviceObject;
        private object? _folderObject;

        public TaskSchedulerConnection(string taskPath)
        {
            if (!IsAllowedTaskPath(taskPath)) throw new InvalidDataException("Pasta de tarefas fora da allowlist.");
            Type serviceType = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)
                ?? throw new InvalidOperationException("O serviço do Agendador de Tarefas não está disponível.");
            _serviceObject = Activator.CreateInstance(serviceType)
                ?? throw new InvalidOperationException("Não foi possível abrir o Agendador de Tarefas.");
            try
            {
                dynamic service = _serviceObject;
                service.Connect();
                _folderObject = service.GetFolder(taskPath.TrimEnd('\\'));
            }
            catch
            {
                ReleaseComObject(_folderObject);
                ReleaseComObject(_serviceObject);
                throw;
            }
        }

        public dynamic Folder => _folderObject ?? throw new ObjectDisposedException(nameof(TaskSchedulerConnection));

        public void Dispose()
        {
            ReleaseComObject(_folderObject);
            _folderObject = null;
            ReleaseComObject(_serviceObject);
        }
    }
}
