using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

bool development = args.Length > 0 && args[0] == "--development";
if (development && args.Length is not (5 or 6)) throw new ArgumentException("Expected: --development, payload, original catalog fixture, numeric version, executor fixture, optional --read-sensors");
if (!development && args.Length is not (4 or 5)) throw new ArgumentException("Expected: payload, publisher thumbprint, original catalog fixture, numeric version, optional update trust descriptor");
string directory = Path.GetFullPath(args[development ? 1 : 0]);
var context = new AssemblyLoadContext("package-verifier", isCollectible: true);
context.Resolving += (_, name) => File.Exists(Path.Combine(directory, name.Name + ".dll"))
    ? context.LoadFromAssemblyPath(Path.Combine(directory, name.Name + ".dll")) : null;
Assembly ui = context.LoadFromAssemblyPath(Path.Combine(directory, "MyTali.dll"));
Assembly broker = context.LoadFromAssemblyPath(Path.Combine(directory, "Thalita.Broker.dll"));
string Metadata(Assembly assembly, string key) => assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == key).Value ?? "";
string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(directory, "Thalita.Broker.exe"))));
Assembly core = context.LoadFromAssemblyPath(Path.Combine(directory, "Thalita.Core.dll"));
var items = (System.Collections.IEnumerable)core.GetType("Thalita.Core.CatalogRepository")!.GetProperty("AllItems")!.GetValue(null)!;
var actual = items.Cast<object>().Select(item => JsonNode.Parse(JsonSerializer.Serialize(item))!).ToDictionary(item => item["Id"]!.GetValue<string>());
var expected = JsonNode.Parse(File.ReadAllText(args[2]))!.AsArray();
bool catalogMatches = actual.Count == 89 && expected.Count == 89 && expected.All(item =>
    actual.TryGetValue(item!["Id"]!.GetValue<string>(), out var entry) && JsonNode.DeepEquals(item, entry));
bool versionMatches = ui.GetName().Version?.ToString() == args[3] + ".0" && broker.GetName().Version?.ToString() == args[3] + ".0";
if (development) return VerifyDevelopment(ui, broker, actual.Keys, versionMatches, catalogMatches);
bool hashMatches = Metadata(ui, "MyTali.BrokerExpectedSha256").Equals(hash, StringComparison.OrdinalIgnoreCase);
bool uiSignerMatches = Metadata(ui, "MyTali.PublisherThumbprint").Equals(args[1], StringComparison.OrdinalIgnoreCase);
bool brokerSignerMatches = Metadata(broker, "MyTali.PublisherThumbprint").Equals(args[1], StringComparison.OrdinalIgnoreCase);
bool updateTrustMatches = true;
if (args.Length == 5)
{
    using var descriptor = JsonDocument.Parse(File.ReadAllText(args[4]));
    updateTrustMatches = Metadata(ui, "MyTali.UpdatePrimaryKeyId") == descriptor.RootElement.GetProperty("KeyId").GetString() &&
        Metadata(ui, "MyTali.UpdatePrimaryPublicKeySpki") == descriptor.RootElement.GetProperty("PublicKeySpki").GetString() &&
        Metadata(ui, "MyTali.UpdateInstallerThumbprint").Equals(args[1], StringComparison.OrdinalIgnoreCase) &&
        Metadata(ui, "MyTali.ReleaseVersion").StartsWith(args[3] + "-", StringComparison.Ordinal);
}
Console.WriteLine(JsonSerializer.Serialize(new { hashMatches, uiSignerMatches, brokerSignerMatches, versionMatches, updateTrustMatches, catalogMatches, catalogItems = actual.Count, brokerSha256 = hash }));
return hashMatches && uiSignerMatches && brokerSignerMatches && versionMatches && catalogMatches && updateTrustMatches ? 0 : 1;

int VerifyDevelopment(Assembly uiAssembly, Assembly brokerAssembly, IEnumerable<string> ids, bool matchingVersion, bool matchingCatalog)
{
    string[] forbiddenBrokerDependencies = ["LibreHardwareMonitor", "HidSharp", "DiskInfoToolkit", "Mono.Posix", "System.IO.Ports", "RAMSPDToolkit"];
    string brokerDeps = File.ReadAllText(Path.Combine(directory, "Thalita.Broker.deps.json"));
    bool brokerBoundaryClean = forbiddenBrokerDependencies.All(name => !brokerDeps.Contains(name, StringComparison.OrdinalIgnoreCase));
    string[] forbiddenFiles = ["MonoPosixHelper.dll", "libMonoPosixHelper.dll", "msquic.dll"];
    bool payloadClean = File.Exists(Path.Combine(directory, "Mono.Posix.NETStandard.dll")) &&
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).All(path =>
        !forbiddenFiles.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase) &&
        !Path.GetExtension(path).Equals(".pdb", StringComparison.OrdinalIgnoreCase));
    string[] trustPins = ["BrokerExpectedSha256", "PublisherThumbprint", "UpdateManifestUrl", "UpdatePrimaryKeyId",
        "UpdatePrimaryPublicKeySpki", "UpdateRotationKeyId", "UpdateRotationPublicKeySpki", "UpdateInstallerThumbprint", "UpdateNextInstallerThumbprint"];
    bool noTrustPins = trustPins.All(key => string.IsNullOrEmpty(Metadata(uiAssembly, "MyTali." + key))) &&
        string.IsNullOrEmpty(Metadata(brokerAssembly, "MyTali.PublisherThumbprint"));

    var dispatcher = brokerAssembly.GetType("Thalita.Broker.BrokerDispatcher", throwOnError: true)!;
    var isImplemented = dispatcher.GetMethod("IsCatalogOperationImplemented")!;
    string[] executors = ids.Where(id => (bool)isImplemented.Invoke(null, [id])!).Order(StringComparer.Ordinal).ToArray();
    using var baseline = JsonDocument.Parse(File.ReadAllText(args[4]));
    string?[] expectedExecutors = baseline.RootElement.GetProperty("executors").EnumerateArray().Select(id => id.GetString()).ToArray();
    bool executorsMatch = executors.Length == 33 && executors.SequenceEqual(expectedExecutors, StringComparer.Ordinal);

    Console.WriteLine(JsonSerializer.Serialize(new { mode = "development", versionMatches = matchingVersion,
        catalogMatches = matchingCatalog, catalogItems = actual.Count, executorsMatch, implemented = executors.Length,
        noTrustPins, brokerBoundaryClean, payloadClean, brokerSha256 = hash }));
    if (!matchingVersion || !matchingCatalog || !executorsMatch || !noTrustPins || !brokerBoundaryClean || !payloadClean) return 1;
    if (args.Length == 5) return 0;
    if (args[5] != "--read-sensors") throw new ArgumentException("Unknown option: " + args[5]);

    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
    var principal = new System.Security.Principal.WindowsPrincipal(identity);
    if (principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
        throw new InvalidOperationException("The sensor smoke must run without elevation.");

    var collectorType = uiAssembly.GetType("Thalita.WindowsIntegration.LibreHardwareSensorCollector", throwOnError: true)!;
    using var collector = (IDisposable)Activator.CreateInstance(collectorType, [false])!;
    object snapshot = collectorType.GetMethod("Read")!.Invoke(collector, null)!;
    Type snapshotType = snapshot.GetType();
    bool available = (bool)snapshotType.GetProperty("IsAvailable")!.GetValue(snapshot)!;
    string? status = (string?)snapshotType.GetProperty("Status")!.GetValue(snapshot);
    var readings = ((System.Collections.IEnumerable)snapshotType.GetProperty("Readings")!.GetValue(snapshot)!).Cast<object>();
    int count = readings.Count(reading => reading.GetType().GetProperty("Value")!.GetValue(reading) is double value && double.IsFinite(value));
    Console.WriteLine(JsonSerializer.Serialize(new { check = "unprivileged-sensor-smoke", available, readings = count, status }));
    return available && count > 0 ? 0 : 2;
}
