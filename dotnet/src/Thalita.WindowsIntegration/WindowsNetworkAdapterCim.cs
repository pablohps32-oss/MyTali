using System.Management;

namespace Thalita.WindowsIntegration;

public sealed record NetworkRscConfiguration(bool Ipv4Enabled, bool Ipv6Enabled);

public sealed record NetworkAdvancedPropertyConfiguration(
    string AdapterName,
    string DisplayValue,
    string[] RegistryValues,
    string[] ValidDisplayValues,
    string[] ValidRegistryValues,
    uint RegistryDataType);

/// <summary>
/// Typed, local WMI access to the Windows NetAdapter CIM provider. No command
/// interpreter or user supplied WQL is used by these operations.
/// </summary>
public static class WindowsNetworkAdapterCim
{
    private const string NamespacePath = @"\\.\root\StandardCimv2";
    private const string RscClassName = "MSFT_NetAdapterRscSettingData";
    private const string RssClassName = "MSFT_NetAdapterRssSettingData";
    private const string AdvancedPropertyClassName = "MSFT_NetAdapterAdvancedPropertySettingData";
    private static readonly HashSet<string> AllowedClasses = new(StringComparer.Ordinal)
    {
        RscClassName,
        RssClassName,
        AdvancedPropertyClassName
    };

    public static bool IsSafeAdapterDescription(string? description) =>
        !string.IsNullOrWhiteSpace(description) &&
        description.Length <= 512 &&
        !description.Any(char.IsControl) &&
        !description.Any(static ch => ch is '\'' or '"' or ';' or '$' or '`');

    public static bool IsAllowedAdvancedPropertyKeyword(string? keyword) =>
        keyword is "*EEE" or "*InterruptModeration";

    public static NetworkRscConfiguration ReadRsc(string interfaceDescription) =>
        WithUniqueAdapterInstance(RscClassName, interfaceDescription, null, instance =>
            new NetworkRscConfiguration(ReadBoolean(instance, "IPv4Enabled"), ReadBoolean(instance, "IPv6Enabled")));

    public static void SetRsc(string interfaceDescription, NetworkRscConfiguration desired)
    {
        WithUniqueAdapterInstance(RscClassName, interfaceDescription, null, instance =>
        {
            if (desired.Ipv4Enabled || desired.Ipv6Enabled)
                InvokeRscMethod(instance, "Enable", desired.Ipv4Enabled, desired.Ipv6Enabled);
            if (!desired.Ipv4Enabled || !desired.Ipv6Enabled)
                InvokeRscMethod(instance, "Disable", !desired.Ipv4Enabled, !desired.Ipv6Enabled);
            return true;
        });
    }

    public static bool ReadRss(string interfaceDescription) =>
        WithUniqueAdapterInstance(RssClassName, interfaceDescription, null, instance => ReadBoolean(instance, "Enabled"));

    public static void SetRss(string interfaceDescription, bool enabled)
    {
        WithUniqueAdapterInstance(RssClassName, interfaceDescription, null, instance =>
        {
            InvokeProviderMethod(instance, enabled ? "Enable" : "Disable", null);
            return true;
        });
    }

    public static NetworkAdvancedPropertyConfiguration ReadAdvancedProperty(string interfaceDescription, string keyword)
    {
        if (!IsAllowedAdvancedPropertyKeyword(keyword))
            throw new InvalidDataException("Propriedade avançada fora da lista permitida.");

        return WithUniqueAdapterInstance(AdvancedPropertyClassName, interfaceDescription, keyword, instance =>
            new NetworkAdvancedPropertyConfiguration(
                ReadString(instance, "Name"),
                ReadString(instance, "DisplayValue"),
                ReadStringArray(instance, "RegistryValue"),
                ReadStringArray(instance, "ValidDisplayValues"),
                ReadStringArray(instance, "ValidRegistryValues"),
                Convert.ToUInt32(instance["RegistryDataType"], System.Globalization.CultureInfo.InvariantCulture)));
    }

    public static void SetAdvancedProperty(string interfaceDescription, string keyword, IReadOnlyList<string> registryValues)
    {
        if (!IsAllowedAdvancedPropertyKeyword(keyword))
            throw new InvalidDataException("Propriedade avançada fora da lista permitida.");
        if (registryValues.Count is < 1 or > 8 ||
            registryValues.Any(value => value.Length > 64 || value.Any(static ch => !char.IsLetterOrDigit(ch) && ch is not ('_' or '-' or '.'))))
            throw new InvalidDataException("Valor de propriedade avançada fora da lista permitida.");

        WithUniqueAdapterInstance(AdvancedPropertyClassName, interfaceDescription, keyword, instance =>
        {
            // Mirrors the NetAdapter provider's ModifyInstance operation. Passing
            // NoRestart preserves the behavior of the prior typed cmdlet route.
            instance["RegistryValue"] = registryValues.ToArray();
            var context = new ManagementNamedValueCollection { { "NoRestart", true } };
            var options = new PutOptions(context) { Timeout = TimeSpan.FromSeconds(30) };
            instance.Put(options);
            return true;
        });
    }

    private static T WithUniqueAdapterInstance<T>(string className, string interfaceDescription, string? keyword, Func<ManagementObject, T> action)
    {
        if (!AllowedClasses.Contains(className)) throw new InvalidDataException("Classe CIM fora da lista permitida.");
        if (!IsSafeAdapterDescription(interfaceDescription)) throw new InvalidDataException("Descrição da interface contém caracteres não permitidos.");

        var scope = new ManagementScope(NamespacePath);
        scope.Connect();
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM {className}"));
        searcher.Options.Timeout = TimeSpan.FromSeconds(15);
        using ManagementObjectCollection results = searcher.Get();

        var matchingPaths = new List<string>(capacity: 2);
        foreach (ManagementObject candidate in results)
        {
            using (candidate)
            {
                if (!string.Equals(ReadString(candidate, "InterfaceDescription"), interfaceDescription, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (keyword is not null && !string.Equals(ReadString(candidate, "RegistryKeyword"), keyword, StringComparison.Ordinal))
                    continue;
                matchingPaths.Add(candidate.Path.Path);
                if (matchingPaths.Count > 1) break;
            }
        }

        if (matchingPaths.Count != 1)
            throw new InvalidOperationException(matchingPaths.Count == 0
                ? "O provedor NetAdapter não encontrou uma configuração única para esta interface."
                : "O provedor NetAdapter retornou configurações ambíguas para esta interface.");

        using var instance = new ManagementObject(scope, new ManagementPath(matchingPaths[0]), null);
        instance.Get();
        return action(instance);
    }

    private static void InvokeRscMethod(ManagementObject instance, string methodName, bool ipv4, bool ipv6)
    {
        if (methodName is not ("Enable" or "Disable")) throw new InvalidDataException("Método RSC não permitido.");
        using ManagementBaseObject? input = instance.GetMethodParameters(methodName)
            ?? throw new InvalidOperationException($"O provedor não publicou os parâmetros do método {methodName}.");
        input["IPv4"] = ipv4;
        input["IPv6"] = ipv6;
        InvokeProviderMethod(instance, methodName, input);
    }

    private static void InvokeProviderMethod(ManagementObject instance, string methodName, ManagementBaseObject? input)
    {
        if (methodName is not ("Enable" or "Disable")) throw new InvalidDataException("Método de adaptador não permitido.");
        using ManagementBaseObject? output = instance.InvokeMethod(methodName, input, null)
            ?? throw new InvalidOperationException($"O provedor não retornou resultado para {methodName}.");
        uint returnCode = Convert.ToUInt32(output["ReturnValue"], System.Globalization.CultureInfo.InvariantCulture);
        if (returnCode != 0)
            throw new InvalidOperationException($"O provedor NetAdapter retornou 0x{returnCode:X8} em {methodName}.");
    }

    private static bool ReadBoolean(ManagementBaseObject instance, string propertyName) =>
        instance[propertyName] is bool value
            ? value
            : throw new InvalidDataException($"O provedor NetAdapter não retornou um valor booleano para {propertyName}.");

    private static string ReadString(ManagementBaseObject instance, string propertyName) =>
        Convert.ToString(instance[propertyName], System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;

    private static string[] ReadStringArray(ManagementBaseObject instance, string propertyName) =>
        instance[propertyName] is Array values
            ? values.Cast<object?>().Select(value => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty).ToArray()
            : [];
}
