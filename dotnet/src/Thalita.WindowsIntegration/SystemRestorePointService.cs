using System.Management;

namespace Thalita.WindowsIntegration;

public sealed record SystemRestorePointInfo(uint SequenceNumber, string Description);

public sealed record RestorePointCreationResult(bool Success, uint? SequenceNumber, string Message);

/// <summary>Finite WMI deadlines so a stalled System Restore provider cannot hold a Broker request forever.</summary>
public static class RestorePointTimeoutPolicy
{
    public static TimeSpan Query { get; } = TimeSpan.FromSeconds(15);
    public static TimeSpan Create { get; } = TimeSpan.FromSeconds(60);
}

/// <summary>
/// Creates and verifies System Restore points without invoking a shell command.
/// It never enables System Protection or changes Windows' restore-point frequency.
/// </summary>
public static class SystemRestorePointService
{
    private const uint ModifySettings = 12;
    private const uint BeginSystemChange = 100;

    public static bool Exists(uint sequenceNumber, string description) =>
        ReadRestorePoints().Any(point => point.SequenceNumber == sequenceNumber &&
            string.Equals(point.Description, description, StringComparison.Ordinal));

    public static RestorePointCreationResult CreateAndVerify(string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        if (!OperatingSystem.IsWindows())
            return new RestorePointCreationResult(false, null, "Pontos de restauração estão disponíveis somente no Windows cliente.");
        if (description.Length > 64)
            return new RestorePointCreationResult(false, null, "A descrição do ponto de restauração excede o limite seguro.");

        try
        {
            IReadOnlyList<SystemRestorePointInfo> before = ReadRestorePoints();
            uint? previousMaximum = before.Count == 0 ? null : before.Max(point => point.SequenceNumber);

            var scope = CreateTimedScope();
            scope.Connect();
            using var restoreClass = new ManagementClass(
                scope,
                new ManagementPath("SystemRestore"),
                new ObjectGetOptions { Timeout = RestorePointTimeoutPolicy.Query });
            using var input = restoreClass.GetMethodParameters("CreateRestorePoint");
            input["Description"] = description;
            input["RestorePointType"] = ModifySettings;
            input["EventType"] = BeginSystemChange;
            var invokeOptions = new InvokeMethodOptions { Timeout = RestorePointTimeoutPolicy.Create };
            using var output = restoreClass.InvokeMethod("CreateRestorePoint", input, invokeOptions);

            if (output is null || Convert.ToUInt32(output["ReturnValue"]) != 0)
                return new RestorePointCreationResult(false, null,
                    "O Windows recusou a criação do ponto. Verifique a Proteção do Sistema; nenhuma alteração do My Tali foi iniciada.");

            // Windows can return success while skipping creation due to its frequency policy.
            // Require a new point with our exact description before allowing the mutation.
            SystemRestorePointInfo? created = ReadRestorePoints()
                .Where(point => string.Equals(point.Description, description, StringComparison.Ordinal) &&
                    (!previousMaximum.HasValue || point.SequenceNumber > previousMaximum.Value))
                .OrderByDescending(point => point.SequenceNumber)
                .FirstOrDefault();

            return created is null
                ? new RestorePointCreationResult(false, null,
                    "O Windows não confirmou um novo ponto de restauração (a Proteção do Sistema pode estar desativada ou a frequência diária pode ter sido atingida). Nenhuma alteração do My Tali foi iniciada.")
                : new RestorePointCreationResult(true, created.SequenceNumber,
                    $"Ponto de restauração do Windows confirmado (nº {created.SequenceNumber}).");
        }
        catch (Exception ex)
        {
            return new RestorePointCreationResult(false, null,
                $"Não foi possível criar e verificar o ponto de restauração ({ex.GetType().Name}). Nenhuma alteração do My Tali foi iniciada.");
        }
    }

    public static IReadOnlyList<SystemRestorePointInfo> ReadRestorePoints() =>
        ReadRestorePoints(RestorePointTimeoutPolicy.Query);

    private static IReadOnlyList<SystemRestorePointInfo> ReadRestorePoints(TimeSpan timeout)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Pontos de restauração exigem Windows.");

        var scope = CreateTimedScope();
        scope.Connect();
        var enumerationOptions = new System.Management.EnumerationOptions
        {
            Timeout = timeout,
            ReturnImmediately = false
        };
        using var searcher = new ManagementObjectSearcher(scope,
            new ObjectQuery("SELECT SequenceNumber, Description FROM SystemRestore"), enumerationOptions);
        using var results = searcher.Get();
        var points = new List<SystemRestorePointInfo>();
        foreach (ManagementObject item in results)
        {
            using (item)
            {
                if (item["SequenceNumber"] is null) continue;
                uint sequence = Convert.ToUInt32(item["SequenceNumber"]);
                string description = Convert.ToString(item["Description"]) ?? string.Empty;
                points.Add(new SystemRestorePointInfo(sequence, description));
            }
        }
        return points;
    }

    private static ManagementScope CreateTimedScope() =>
        new(@"\\.\root\default", new ConnectionOptions { Timeout = RestorePointTimeoutPolicy.Query });
}
