using System.Text.Json;
using Xunit;

namespace Thalita.Tests;

public sealed class ReleaseGateContractTests
{
    [Fact]
    public void EveryTrueLedgerGateHasAnExistingRepositoryEvidenceFile()
    {
        string root = FindRepositoryRoot();
        string gatesPath = Path.Combine(root, "RELEASE_GATES.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(gatesPath));

        Assert.Equal(1, document.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("My Tali", document.RootElement.GetProperty("product").GetString());
        JsonElement gates = document.RootElement.GetProperty("gates");
        Assert.Equal(29, gates.GetArrayLength());
        Assert.Equal(29, gates.EnumerateArray().Select(gate => gate.GetProperty("id").GetString()).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (JsonElement gate in gates.EnumerateArray())
        {
            Assert.Contains(gate.GetProperty("type").GetString(), new[] { "auto", "manual" });
            if (!gate.GetProperty("status").GetBoolean()) continue;

            string evidence = gate.GetProperty("evidence").GetString() ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(evidence), $"True gate lacks evidence: {gate.GetProperty("id").GetString()}");
            Assert.False(Path.IsPathRooted(evidence), $"Evidence must be repository-relative: {evidence}");
            string normalized = evidence.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            Assert.DoesNotContain("..", normalized.Split(Path.DirectorySeparatorChar));
            string evidencePath = Path.GetFullPath(Path.Combine(root, normalized));
            string prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            Assert.StartsWith(prefix, evidencePath, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(evidencePath), $"True gate evidence file is absent: {evidence}");
            Assert.True(new FileInfo(evidencePath).Length > 0, $"True gate evidence is empty: {evidence}");
        }
    }

    [Fact]
    public void ReleaseBuildConsumesStructuredGateLedgerAndRequiresPendingValidationGates()
    {
        string root = FindRepositoryRoot();
        string script = File.ReadAllText(Path.Combine(root, "installer", "build-desktop.ps1"));

        Assert.Contains("$gateReport.gates", script, StringComparison.Ordinal);
        Assert.Contains("$gateReport.schemaVersion -ne 1", script, StringComparison.Ordinal);
        Assert.Contains("evidencePath -PathType Leaf", script, StringComparison.Ordinal);
        Assert.Contains("'UiDpiSmoke'", script, StringComparison.Ordinal);
        Assert.Contains("'InstallUpgradeUninstall'", script, StringComparison.Ordinal);
        Assert.Contains("'UpdateSecurity'", script, StringComparison.Ordinal);
        Assert.Contains("'ResearchReviewed'", script, StringComparison.Ordinal);
        int start = script.IndexOf("$requiredGates = @(", StringComparison.Ordinal);
        Assert.True(start >= 0, "Production gate allowlist is absent.");
        int end = script.IndexOf("$unpassedGates", start, StringComparison.Ordinal);
        Assert.True(end > start, "Production gate approval check is absent.");
        string requiredGates = script[start..end];
        using JsonDocument ledger = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "RELEASE_GATES.json")));
        foreach (JsonElement gate in ledger.RootElement.GetProperty("gates").EnumerateArray())
            Assert.Contains($"'{gate.GetProperty("id").GetString()}'", requiredGates, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        string? configuredRoot = Environment.GetEnvironmentVariable("THALITA_REPO_ROOT");
        if (!string.IsNullOrWhiteSpace(configuredRoot) && File.Exists(Path.Combine(configuredRoot, "RELEASE_GATES.json")))
            return configuredRoot;

        for (DirectoryInfo? current = new(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "RELEASE_GATES.json"))) return current.FullName;
        }

        throw new FileNotFoundException("RELEASE_GATES.json was not found above the test output directory.");
    }
}
