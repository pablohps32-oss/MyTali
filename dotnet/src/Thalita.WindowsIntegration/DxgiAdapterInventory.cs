using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Thalita.WindowsIntegration;

public sealed record DxgiAdapterMemoryInfo(
    string Description,
    uint VendorId,
    uint DeviceId,
    uint SubsystemId,
    uint Revision,
    ulong DedicatedVideoMemoryBytes,
    ulong DedicatedSystemMemoryBytes,
    ulong SharedSystemMemoryBytes)
{
    public string? Direct3D12FeatureLevel { get; init; }
    public string Direct3D12Status { get; init; } = "Indisponível";
}

public sealed record DxgiAdapterInventoryReadResult(
    IReadOnlyList<DxgiAdapterMemoryInfo> Adapters,
    string Status);

/// <summary>Reads static adapter memory and PCI identifiers from DXGI. It does not report live VRAM use.</summary>
public static partial class DxgiAdapterInventory
{
    private const int DxgiErrorNotFound = unchecked((int)0x887A0002);
    private const uint DxgiAdapterFlagSoftware = 2;
    private const int Factory1EnumAdapters1Slot = 12;
    private const int Adapter1GetDesc1Slot = 10;
    private static readonly uint[] Direct3D12FeatureLevels = [0xC200, 0xC100, 0xC000, 0xB100, 0xB000];

    public static IReadOnlyList<DxgiAdapterMemoryInfo> Collect() => CollectWithStatus().Adapters;

    public static DxgiAdapterInventoryReadResult CollectWithStatus()
    {
        IntPtr factory = IntPtr.Zero;
        var adapters = new List<DxgiAdapterMemoryInfo>();
        try
        {
            Guid factoryId = new("770aae78-f26f-4dba-a829-253c83d1b387");
            int factoryResult = CreateDXGIFactory1(ref factoryId, out factory);
            if (factoryResult < 0 || factory == IntPtr.Zero)
                return new([], $"Não foi possível iniciar o DXGI (HRESULT 0x{factoryResult:X8}).");

            EnumAdapters1Delegate enumAdapters1 = GetVtableMethod<EnumAdapters1Delegate>(factory, Factory1EnumAdapters1Slot);
            string? enumerationWarning = null;
            for (uint index = 0; index < 32; index++)
            {
                int result = enumAdapters1(factory, index, out IntPtr adapter);
                if (result == DxgiErrorNotFound) break;
                if (result < 0)
                {
                    enumerationWarning = $"Enumeração DXGI interrompida (HRESULT 0x{result:X8}).";
                    break;
                }
                if (adapter == IntPtr.Zero)
                {
                    enumerationWarning = "Enumeração DXGI retornou um adaptador vazio.";
                    break;
                }

                try
                {
                    GetDesc1Delegate getDesc1 = GetVtableMethod<GetDesc1Delegate>(adapter, Adapter1GetDesc1Slot);
                    int descriptionResult = getDesc1(adapter, out DxgiAdapterDesc1 desc);
                    if (descriptionResult < 0)
                    {
                        enumerationWarning = $"DXGI não leu os dados de um adaptador (HRESULT 0x{descriptionResult:X8}).";
                        continue;
                    }
                    if ((desc.Flags & DxgiAdapterFlagSoftware) != 0)
                        continue;

                    (string? featureLevel, string d3d12Status) = ReadDirect3D12FeatureLevel(adapter);
                    adapters.Add(new DxgiAdapterMemoryInfo(
                        (desc.Description ?? string.Empty).TrimEnd('\0').Trim(),
                        desc.VendorId,
                        desc.DeviceId,
                        desc.SubsystemId,
                        desc.Revision,
                        desc.DedicatedVideoMemory.ToUInt64(),
                        desc.DedicatedSystemMemory.ToUInt64(),
                        desc.SharedSystemMemory.ToUInt64())
                    {
                        Direct3D12FeatureLevel = featureLevel,
                        Direct3D12Status = d3d12Status
                    });
                }
                finally
                {
                    Marshal.Release(adapter);
                }
            }

            string status = enumerationWarning ?? (adapters.Count > 0
                ? $"DXGI enumerou {adapters.Count} adaptador(es) físico(s)."
                : "DXGI não enumerou adaptadores físicos.");
            return new(adapters, status);
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or
            PlatformNotSupportedException or InvalidCastException or ArgumentException or NotSupportedException)
        {
            return new([], $"DXGI indisponível ({ex.GetType().Name}).");
        }
        finally
        {
            if (factory != IntPtr.Zero) Marshal.Release(factory);
        }
    }

    /// <summary>Only returns an adapter when the Windows PnP identity maps to one unique DXGI adapter.</summary>
    public static DxgiAdapterMemoryInfo? MatchByPnpDeviceId(string? pnpDeviceId, IReadOnlyList<DxgiAdapterMemoryInfo> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        if (string.IsNullOrWhiteSpace(pnpDeviceId)) return null;

        Match match = PnpIdentityRegex().Match(pnpDeviceId);
        if (!match.Success || !uint.TryParse(match.Groups["vendor"].Value, System.Globalization.NumberStyles.HexNumber, null, out uint vendorId) ||
            !uint.TryParse(match.Groups["device"].Value, System.Globalization.NumberStyles.HexNumber, null, out uint deviceId))
            return null;

        DxgiAdapterMemoryInfo[] candidates = adapters
            .Where(adapter => adapter.VendorId == vendorId && adapter.DeviceId == deviceId)
            .ToArray();

        Match subsystemMatch = PnpSubsystemRegex().Match(pnpDeviceId);
        if (subsystemMatch.Success)
        {
            if (!uint.TryParse(subsystemMatch.Groups["subsystem"].Value, System.Globalization.NumberStyles.HexNumber, null, out uint subsystemId))
                return null;
            candidates = candidates.Where(adapter => adapter.SubsystemId == subsystemId).ToArray();
        }

        return candidates.Length == 1 ? candidates[0] : null;
    }

    /// <summary>Formats a documented D3D feature-level value. Unknown values are not guessed.</summary>
    public static string? FormatDirect3D12FeatureLevel(uint featureLevel) => featureLevel switch
    {
        0xC200 => "12_2",
        0xC100 => "12_1",
        0xC000 => "12_0",
        0xB100 => "11_1",
        0xB000 => "11_0",
        _ => null
    };

    private static (string? FeatureLevel, string Status) ReadDirect3D12FeatureLevel(IntPtr adapter)
    {
        Guid deviceInterface = new("189819F1-1DB6-4B57-BE54-1821339B85F7");
        int lastResult = unchecked((int)0x80004001); // E_NOTIMPL until a query is attempted.
        try
        {
            foreach (uint minimumFeatureLevel in Direct3D12FeatureLevels)
            {
                int result = D3D12CreateDevice(adapter, minimumFeatureLevel, ref deviceInterface, IntPtr.Zero);
                if (result >= 0)
                {
                    string formatted = FormatDirect3D12FeatureLevel(minimumFeatureLevel)!;
                    return (formatted, $"D3D12 disponível · Feature Level {formatted}");
                }
                lastResult = result;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or
            BadImageFormatException or PlatformNotSupportedException)
        {
            return (null, $"D3D12 indisponível ({ex.GetType().Name})");
        }

        return (null, $"D3D12 indisponível (HRESULT 0x{lastResult:X8})");
    }

    private static T GetVtableMethod<T>(IntPtr instance, int slot) where T : Delegate
    {
        IntPtr vtable = Marshal.ReadIntPtr(instance);
        IntPtr method = Marshal.ReadIntPtr(vtable, checked(slot * IntPtr.Size));
        return Marshal.GetDelegateForFunctionPointer<T>(method);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1Delegate(IntPtr factory, uint index, out IntPtr adapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1Delegate(IntPtr adapter, out DxgiAdapterDesc1 description);

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

    [DllImport("d3d12.dll", ExactSpelling = true)]
    private static extern int D3D12CreateDevice(IntPtr adapter, uint minimumFeatureLevel, ref Guid riid, IntPtr device);

    [GeneratedRegex("VEN_(?<vendor>[0-9A-F]{4})&DEV_(?<device>[0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PnpIdentityRegex();

    [GeneratedRegex("SUBSYS_(?<subsystem>[0-9A-F]{8})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PnpSubsystemRegex();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DxgiAdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubsystemId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public long AdapterLuid;
        public uint Flags;
    }
}
