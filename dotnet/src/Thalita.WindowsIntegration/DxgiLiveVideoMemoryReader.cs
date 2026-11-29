using System.Runtime.InteropServices;

namespace Thalita.WindowsIntegration;

public sealed record DxgiVideoMemoryUsage(
    string AdapterDescription,
    uint VendorId,
    uint DeviceId,
    ulong DedicatedVideoMemoryBytes,
    ulong? LocalBudgetBytes,
    ulong? LocalUsageBytes,
    ulong? NonLocalBudgetBytes,
    ulong? NonLocalUsageBytes,
    string Status);

public sealed record DxgiVideoMemoryReadResult(
    IReadOnlyList<DxgiVideoMemoryUsage> Adapters,
    string Status);

/// <summary>
/// Reads the current DXGI video-memory budgets without creating a graphics device or changing
/// adapter state. The budget is dynamic and is not a measurement of physical VRAM capacity.
/// </summary>
public static class DxgiLiveVideoMemoryReader
{
    private const int DxgiErrorNotFound = unchecked((int)0x887A0002);
    private const uint DxgiAdapterFlagSoftware = 2;
    private const int Factory1EnumAdapters1Slot = 12;
    private const int Adapter1GetDesc1Slot = 10;
    private const int Adapter3QueryVideoMemoryInfoSlot = 14;
    private const int LocalSegment = 0;
    private const int NonLocalSegment = 1;
    private static readonly Guid Factory1Id = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid Adapter3Id = new("645967A4-1392-4310-A798-8053CE3E93FD");

    public static DxgiVideoMemoryReadResult Read()
    {
        IntPtr factory = IntPtr.Zero;
        var adapters = new List<DxgiVideoMemoryUsage>();
        try
        {
            Guid factoryId = Factory1Id;
            int factoryResult = CreateDXGIFactory1(in factoryId, out factory);
            if (factoryResult < 0 || factory == IntPtr.Zero)
                return new([], $"DXGI indisponível (HRESULT 0x{factoryResult:X8}).");

            EnumAdapters1Delegate enumerate = GetMethod<EnumAdapters1Delegate>(factory, Factory1EnumAdapters1Slot);
            string? warning = null;
            for (uint index = 0; index < 32; index++)
            {
                int result = enumerate(factory, index, out IntPtr adapter);
                if (result == DxgiErrorNotFound) break;
                if (result < 0 || adapter == IntPtr.Zero)
                {
                    warning = $"Enumeração DXGI interrompida (HRESULT 0x{result:X8}).";
                    break;
                }

                IntPtr adapter3 = IntPtr.Zero;
                try
                {
                    GetDesc1Delegate getDesc = GetMethod<GetDesc1Delegate>(adapter, Adapter1GetDesc1Slot);
                    int descResult = getDesc(adapter, out DxgiAdapterDesc1 desc);
                    if (descResult < 0)
                    {
                        warning = $"DXGI não leu a identidade de um adaptador (HRESULT 0x{descResult:X8}).";
                        continue;
                    }
                    if ((desc.Flags & DxgiAdapterFlagSoftware) != 0) continue;

                    Guid iid = Adapter3Id;
                    int queryResult = Marshal.QueryInterface(adapter, in iid, out adapter3);
                    if (queryResult < 0 || adapter3 == IntPtr.Zero)
                    {
                        adapters.Add(new(ToDescription(desc.Description), desc.VendorId, desc.DeviceId,
                            desc.DedicatedVideoMemory.ToUInt64(),
                            null, null, null, null, $"IDXGIAdapter3 indisponível (HRESULT 0x{queryResult:X8})."));
                        continue;
                    }

                    QueryVideoMemoryInfoDelegate query = GetMethod<QueryVideoMemoryInfoDelegate>(adapter3,
                        Adapter3QueryVideoMemoryInfoSlot);
                    (ulong? localBudget, ulong? localUsage, string localStatus) = Query(query, adapter3, LocalSegment);
                    (ulong? sharedBudget, ulong? sharedUsage, string sharedStatus) = Query(query, adapter3, NonLocalSegment);
                    adapters.Add(new(ToDescription(desc.Description), desc.VendorId, desc.DeviceId,
                        desc.DedicatedVideoMemory.ToUInt64(),
                        localBudget, localUsage, sharedBudget, sharedUsage,
                        localStatus == "OK" && sharedStatus == "OK" ? "OK" : $"Local: {localStatus}; compartilhada: {sharedStatus}"));
                }
                finally
                {
                    if (adapter3 != IntPtr.Zero) Marshal.Release(adapter3);
                    Marshal.Release(adapter);
                }
            }

            return new(adapters, warning ?? (adapters.Count > 0
                ? $"DXGI consultou {adapters.Count} adaptador(es); uso/budget variam conforme a carga do Windows."
                : "DXGI não enumerou adaptadores físicos."));
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or
            PlatformNotSupportedException or InvalidCastException or ArgumentException or NotSupportedException)
        {
            return new(adapters, $"Leitura DXGI de memória de vídeo indisponível ({ex.GetType().Name}).");
        }
        finally
        {
            if (factory != IntPtr.Zero) Marshal.Release(factory);
        }
    }

    private static (ulong? Budget, ulong? Usage, string Status) Query(
        QueryVideoMemoryInfoDelegate query, IntPtr adapter, int segment)
    {
        int result = query(adapter, 0, segment, out DxgiQueryVideoMemoryInfo info);
        if (result < 0)
            return (null, null, $"HRESULT 0x{result:X8}");
        if (info.Budget == 0)
            return (null, null, "budget indisponível");
        return (info.Budget, info.CurrentUsage, "OK");
    }

    private static string ToDescription(string? description) =>
        (description ?? string.Empty).TrimEnd('\0').Trim();

    private static T GetMethod<T>(IntPtr instance, int slot) where T : Delegate
    {
        IntPtr vtable = Marshal.ReadIntPtr(instance);
        IntPtr method = Marshal.ReadIntPtr(vtable, checked(slot * IntPtr.Size));
        return Marshal.GetDelegateForFunctionPointer<T>(method);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1Delegate(IntPtr factory, uint index, out IntPtr adapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1Delegate(IntPtr adapter, out DxgiAdapterDesc1 description);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryVideoMemoryInfoDelegate(
        IntPtr adapter, uint nodeIndex, int memorySegmentGroup, out DxgiQueryVideoMemoryInfo info);

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(in Guid riid, out IntPtr factory);

    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiQueryVideoMemoryInfo
    {
        public ulong Budget;
        public ulong CurrentUsage;
        public ulong CurrentReservation;
        public ulong AvailableForReservation;
    }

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
