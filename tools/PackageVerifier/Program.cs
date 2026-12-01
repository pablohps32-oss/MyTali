using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

if (args.Length != 4) throw new ArgumentException("Expected: payload, publisher thumbprint, original catalog fixture, version");
string directory = Path.GetFullPath(args[0]);
var context = new AssemblyLoadContext("package-verifier", isCollectible: true);
context.Resolving += (_, name) => File.Exists(Path.Combine(directory, name.Name + ".dll"))
    ? context.LoadFromAssemblyPath(Path.Combine(directory, name.Name + ".dll")) : null;
Assembly ui = context.LoadFromAssemblyPath(Path.Combine(directory, "MyTali.dll"));
Assembly broker = context.LoadFromAssemblyPath(Path.Combine(directory, "Thalita.Broker.dll"));
string Metadata(Assembly assembly, string key) => assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == key).Value ?? "";
string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(directory, "Thalita.Broker.exe"))));
bool hashMatches = Metadata(ui, "MyTali.BrokerExpectedSha256").Equals(hash, StringComparison.OrdinalIgnoreCase);
bool uiSignerMatches = Metadata(ui, "MyTali.PublisherThumbprint").Equals(args[1], StringComparison.OrdinalIgnoreCase);
bool brokerSignerMatches = Metadata(broker, "MyTali.PublisherThumbprint").Equals(args[1], StringComparison.OrdinalIgnoreCase);
bool versionMatches = ui.GetName().Version?.ToString() == args[3] + ".0" && broker.GetName().Version?.ToString() == args[3] + ".0";
Assembly core = context.LoadFromAssemblyPath(Path.Combine(directory, "Thalita.Core.dll"));
var items = (System.Collections.IEnumerable)core.GetType("Thalita.Core.CatalogRepository")!.GetProperty("AllItems")!.GetValue(null)!;
var actual = items.Cast<object>().Select(item => JsonNode.Parse(JsonSerializer.Serialize(item))!).ToDictionary(item => item["Id"]!.GetValue<string>());
var expected = JsonNode.Parse(File.ReadAllText(args[2]))!.AsArray();
bool catalogMatches = actual.Count == 89 && expected.Count == 89 && expected.All(item =>
    actual.TryGetValue(item!["Id"]!.GetValue<string>(), out var entry) && JsonNode.DeepEquals(item, entry));
Console.WriteLine(JsonSerializer.Serialize(new { hashMatches, uiSignerMatches, brokerSignerMatches, versionMatches, catalogMatches, catalogItems = actual.Count, brokerSha256 = hash }));
return hashMatches && uiSignerMatches && brokerSignerMatches && versionMatches && catalogMatches ? 0 : 1;
