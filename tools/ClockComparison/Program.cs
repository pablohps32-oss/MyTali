using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

// Read-only comparison. Does not install sensors/drivers or alter CPU/power settings.
bool idleOnly = args.Length == 3 && args[2] == "--idle-only";
if (args.Length != 2 && !idleOnly)
    throw new ArgumentException("Expected: original binary directory, corrected binary directory, optional --idle-only");
var contexts = args.Take(2).Select((input, index) =>
{
    string directory = Path.GetFullPath(input);
    var context = new AssemblyLoadContext("clock-comparison-" + index, isCollectible: true);
    context.Resolving += (_, name) => File.Exists(Path.Combine(directory, name.Name + ".dll"))
        ? context.LoadFromAssemblyPath(Path.Combine(directory, name.Name + ".dll")) : null;
    var integration = context.LoadFromAssemblyPath(Path.Combine(directory, "Thalita.WindowsIntegration.dll"));
    var core = context.LoadFromAssemblyPath(Path.Combine(directory, "Thalita.Core.dll"));
    Console.WriteLine(JsonSerializer.Serialize(new { check = "binary-identity", version = index == 0 ? "original" : "beta2", coreVersion = core.GetName().Version?.ToString(), readerSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(integration.Location))) }));
    return (Context: context, Directory: directory, Core: core, Reader: integration.GetType("Thalita.WindowsIntegration.WindowsCpuClockReader")!.GetMethod("ReadCurrent")!);
}).ToArray();
string Catalog(Assembly assembly)
{
    var items = (System.Collections.IEnumerable)assembly.GetType("Thalita.Core.CatalogRepository")!.GetProperty("AllItems")!.GetValue(null)!;
    return JsonSerializer.Serialize(items.Cast<object>().Select(item => item.GetType().GetProperties().OrderBy(p => p.Name)
        .ToDictionary(p => p.Name, p => p.GetValue(item))).OrderBy(item => (string)item["Id"]!).ToArray());
}
bool catalogEqual = Catalog(contexts[0].Core) == Catalog(contexts[1].Core);
Console.WriteLine(JsonSerializer.Serialize(new { check = "catalog", equal = catalogEqual }));
if (!catalogEqual) return 1;
string[] Executors(int index)
{
    var broker = contexts[index].Context.LoadFromAssemblyPath(Path.Combine(contexts[index].Directory, "Thalita.Broker.dll"));
    var method = broker.GetType("Thalita.Broker.BrokerDispatcher")!.GetMethod("IsCatalogOperationImplemented")!;
    var items = (System.Collections.IEnumerable)contexts[index].Core.GetType("Thalita.Core.CatalogRepository")!.GetProperty("AllItems")!.GetValue(null)!;
    return items.Cast<object>().Select(item => (string)item.GetType().GetProperty("Id")!.GetValue(item)!)
        .Where(id => (bool)method.Invoke(null, [id])!).OrderBy(id => id).ToArray();
}
string[] originalExecutors = Executors(0), correctedExecutors = Executors(1);
bool executorsEqual = originalExecutors.SequenceEqual(correctedExecutors);
Console.WriteLine(JsonSerializer.Serialize(new { check = "executors", equal = executorsEqual, implemented = correctedExecutors.Length }));
if (!executorsEqual) return 2;
int[] availability = new int[2];
string[] phases = idleOnly ? ["observed-idle"] : ["observed-idle", "bounded-four-thread-load"];
foreach (string phase in phases)
{
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
    int workerCount = phase == "observed-idle" ? 0 : Math.Min(4, Environment.ProcessorCount);
    Task[] workers = Enumerable.Range(0, workerCount).Select(_ => Task.Run(() =>
    {
        double value = 1;
        while (!stop.IsCancellationRequested) for (int i = 0; i < 10000; i++) value = Math.Sqrt(value + i + 1);
        GC.KeepAlive(value);
    })).ToArray();
    try
    {
        await Task.Delay(1000);
        for (int sample = 0; sample < 8; sample++)
        {
            for (int version = 0; version < contexts.Length; version++)
            {
                object? reading = contexts[version].Reader.Invoke(null, null);
                object? Value(string name) => reading?.GetType().GetProperty(name)?.GetValue(reading);
                if (reading is not null) availability[version]++;
                Console.WriteLine(JsonSerializer.Serialize(new { phase, sample, workerCount, logicalProcessors = Environment.ProcessorCount,
                    version = version == 0 ? "original" : "beta2", available = reading is not null,
                    mhz = Value("CurrentMHz"), source = Value("Source"), sensor = Value("SensorName"), captured = Value("CapturedAtUtc") }));
            }
            await Task.Delay(500);
        }
    }
    finally { stop.Cancel(); await Task.WhenAll(workers); }
}
Console.WriteLine(JsonSerializer.Serialize(new { check = "scope", availability, loadRequested = !idleOnly, physicalClockAccuracyCertified = false,
    note = idleOnly
        ? "Compares Windows readings from two binaries with no synthetic workload; not an independent physical clock reference"
        : "Compares Windows readings from two binaries under background activity and bounded partial load; not an independent physical clock reference or sustained stress test" }));
return availability.All(count => count > 0) ? 0 : 3;
