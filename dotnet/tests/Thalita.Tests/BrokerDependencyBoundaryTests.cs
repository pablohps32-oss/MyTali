using System.Text.Json;
using Xunit;

namespace Thalita.Tests;

public sealed class BrokerDependencyBoundaryTests
{
    private static readonly HashSet<string> ForbiddenPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "LibreHardwareMonitorLib",
        "DiskInfoToolkit",
        "HidSharp",
        "Mono.Posix.NETStandard",
        "RAMSPDToolkit-NDD",
        "System.IO.Ports"
    };

    [Fact]
    public void BrokerDependencyManifestExcludesSensorAndUiPackages()
    {
        string manifestPath = Environment.GetEnvironmentVariable("THALITA_BROKER_DEPS_PATH")
            ?? Path.Combine(AppContext.BaseDirectory, "Thalita.Broker.deps.json");
        Assert.True(File.Exists(manifestPath), $"Broker deps.json was not found: {manifestPath}");

        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
        JsonElement libraries = manifest.RootElement.GetProperty("libraries");
        string[] forbidden = libraries.EnumerateObject()
            .Select(library => library.Name.Split('/', 2)[0])
            .Where(ForbiddenPackages.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.Empty(forbidden);
    }
}
