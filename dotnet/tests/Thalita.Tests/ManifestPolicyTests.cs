using System.Xml.Linq;
using Xunit;

namespace Thalita.Tests;

public sealed class ManifestPolicyTests
{
    private static readonly XNamespace AssemblyV3 = "urn:schemas-microsoft-com:asm.v3";
    private static readonly XNamespace AssemblyV2 = "urn:schemas-microsoft-com:asm.v2";
    private static readonly XNamespace WindowsSettings2005 = "http://schemas.microsoft.com/SMI/2005/WindowsSettings";
    private static readonly XNamespace WindowsSettings2016 = "http://schemas.microsoft.com/SMI/2016/WindowsSettings";

    [Fact]
    public void UiManifestDeclaresPerMonitorV2AndLongPathSupportWithoutElevation()
    {
        XDocument manifest = LoadManifest("ui.manifest");
        XElement application = Assert.Single(manifest.Root!.Elements(AssemblyV3 + "application"));
        XElement settings = Assert.Single(application.Elements(AssemblyV3 + "windowsSettings"));

        Assert.Equal("true/pm", (string?)settings.Element(WindowsSettings2005 + "dpiAware"));
        Assert.Equal("PerMonitorV2", (string?)settings.Element(WindowsSettings2016 + "dpiAwareness"));
        Assert.Equal("true", (string?)settings.Element(WindowsSettings2016 + "longPathAware"));
        Assert.Equal("asInvoker", GetExecutionLevel(manifest));
    }

    [Fact]
    public void BrokerManifestDeclaresLongPathSupportAndKeepsAdministratorBoundary()
    {
        XDocument manifest = LoadManifest("broker.manifest");
        XElement application = Assert.Single(manifest.Root!.Elements(AssemblyV3 + "application"));
        XElement settings = application.Element(WindowsSettings2005 + "windowsSettings")!;

        Assert.Equal("true", (string?)settings.Element(WindowsSettings2016 + "longPathAware"));
        Assert.Equal("requireAdministrator", GetExecutionLevel(manifest));
    }

    private static string? GetExecutionLevel(XDocument manifest) =>
        (string?)manifest.Root!
            .Element(AssemblyV2 + "trustInfo")
            ?.Element(AssemblyV2 + "security")
            ?.Element(AssemblyV3 + "requestedPrivileges")
            ?.Element(AssemblyV3 + "requestedExecutionLevel")
            ?.Attribute("level");

    private static XDocument LoadManifest(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "SourceManifests", fileName);
        Assert.True(File.Exists(path), $"Manifesto de origem ausente: {path}");
        return XDocument.Load(path, LoadOptions.None);
    }
}
