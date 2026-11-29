using System.Security.Cryptography;
using System.Text.Json;

namespace Thalita.KnowledgeBase;

public sealed record Win11BuildSupport(int Build, string Version, string HomeProEnd, string EntEduEnd, string Note);

public sealed record DriverMatrixRow(
    string Vendor,
    string CpuPairing,
    string Api,
    string Performance,
    string Consistency,
    string Latency,
    string Stability,
    string Limitations
);

public sealed record OperationalKnowledgeData(
    string SchemaVersion,
    string CompatDbDate,
    string Sha256Digest,
    IReadOnlyList<Win11BuildSupport> Windows11Lifecycle,
    IReadOnlyList<string> ProtectedCoreProcesses,
    IReadOnlyList<string> ProtectedEssentialServices,
    IReadOnlyList<DriverMatrixRow> DriverEvidenceMatrix
);

public static class KnowledgeStore
{
    public static OperationalKnowledgeData LoadFromFile(string jsonPath, string? expectedSha256 = null)
    {
        if (!File.Exists(jsonPath))
            throw new FileNotFoundException("Base de conhecimento operacional não encontrada.", jsonPath);

        byte[] rawBytes = File.ReadAllBytes(jsonPath);
        string actualSha = Convert.ToHexString(SHA256.HashData(rawBytes)).ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(expectedSha256) &&
            !string.Equals(actualSha, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Falha de integridade SHA-256 em {jsonPath}: esperado {expectedSha256}, obtido {actualSha}.");
        }

        using var doc = JsonDocument.Parse(rawBytes);
        var root = doc.RootElement;

        var builds = new List<Win11BuildSupport>();
        if (root.TryGetProperty("windows11Lifecycle", out var lcArr))
        {
            foreach (var el in lcArr.EnumerateArray())
            {
                builds.Add(new Win11BuildSupport(
                    el.GetProperty("build").GetInt32(),
                    el.GetProperty("version").GetString() ?? "-",
                    el.GetProperty("homeProEnd").GetString() ?? "",
                    el.GetProperty("entEduEnd").GetString() ?? "",
                    el.GetProperty("note").GetString() ?? ""
                ));
            }
        }

        var procs = ReadStringArray(root, "protectedCoreProcesses");
        var svcs = ReadStringArray(root, "protectedEssentialServices");
        var drivers = new List<DriverMatrixRow>();
        if (root.TryGetProperty("driverEvidenceMatrix", out var drvArr))
        {
            foreach (var d in drvArr.EnumerateArray())
            {
                drivers.Add(new DriverMatrixRow(
                    d.GetProperty("vendor").GetString() ?? "",
                    d.GetProperty("cpuPairing").GetString() ?? "",
                    d.GetProperty("api").GetString() ?? "",
                    d.GetProperty("performance").GetString() ?? "",
                    d.GetProperty("consistency").GetString() ?? "",
                    d.GetProperty("latency").GetString() ?? "",
                    d.GetProperty("stability").GetString() ?? "",
                    d.GetProperty("limitations").GetString() ?? ""
                ));
            }
        }

        return new OperationalKnowledgeData(
            root.TryGetProperty("schemaVersion", out var sv) ? sv.GetString() ?? "3.0.0" : "3.0.0",
            root.TryGetProperty("compatDbDate", out var cd) ? cd.GetString() ?? "" : "",
            actualSha,
            builds,
            procs,
            svcs,
            drivers
        );
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement root, string prop)
    {
        var list = new List<string>();
        if (root.TryGetProperty(prop, out var arr))
        {
            foreach (var item in arr.EnumerateArray())
            {
                var v = item.GetString();
                if (!string.IsNullOrWhiteSpace(v)) list.Add(v);
            }
        }
        return list;
    }
}
