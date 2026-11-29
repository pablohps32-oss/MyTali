using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Thalita.Core;

namespace Thalita.WindowsIntegration;

/// <summary>Reads ATA SMART data/threshold sectors through Windows ATA pass-through; it sends read commands only.</summary>
public static class AtaSmartDataReader
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x00000080;
    private const uint IoctlAtaPassThrough = 0x0004D02C;
    private const ushort AtaFlagsDrdyRequired = 0x0001;
    private const ushort AtaFlagsDataIn = 0x0002;
    private const byte SmartCommand = 0xB0;
    private const byte SmartReadData = 0xD0;
    private const byte SmartReadThresholds = 0xD1;
    private const byte SmartCylinderLow = 0x4F;
    private const byte SmartCylinderHigh = 0xC2;

    public static AtaSmartHealthInfo? Read(int physicalDriveNumber, string deviceId)
    {
        if (!OperatingSystem.IsWindows() || physicalDriveNumber < 0 || string.IsNullOrWhiteSpace(deviceId))
            return null;

        try
        {
            using SafeFileHandle handle = CreateFileW($"\\\\.\\PhysicalDrive{physicalDriveNumber}",
                GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting,
                FileAttributeNormal, IntPtr.Zero);
            if (handle.IsInvalid) return null;

            byte[]? data = ExecuteSmartRead(handle, SmartReadData, out _);
            if (data is null || !AtaSmartDataParser.TryParseAttributes(data, out IReadOnlyList<AtaSmartAttribute> attributes))
                return null;

            IReadOnlyDictionary<byte, byte>? thresholds = null;
            byte[]? thresholdData = ExecuteSmartRead(handle, SmartReadThresholds, out _);
            if (thresholdData is not null && AtaSmartDataParser.TryParseThresholds(thresholdData, out IReadOnlyDictionary<byte, byte> parsedThresholds))
                thresholds = parsedThresholds;

            return AtaSmartDataParser.CreateHealthInfo(deviceId, attributes, thresholds, DateTimeOffset.UtcNow);
        }
        catch
        {
            // Unsupported bridge/controller, permission denial, SMART-disabled device, or invalid response: unavailable.
            return null;
        }
    }

    /// <summary>Reads one current temperature sample using ATA SMART READ DATA; no SMART setting is changed.</summary>
    public static AtaSmartTemperatureReadResult ReadTemperature(int physicalDriveNumber, string model)
    {
        if (!OperatingSystem.IsWindows() || physicalDriveNumber < 0)
            return new AtaSmartTemperatureReadResult(null, "Leitura SMART ATA indisponível nesta plataforma ou sem associação física.");

        try
        {
            using SafeFileHandle handle = CreateFileW($"\\\\.\\PhysicalDrive{physicalDriveNumber}",
                GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting,
                FileAttributeNormal, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                return new AtaSmartTemperatureReadResult(null, DescribeReadFailure(error));
            }

            byte[]? data = ExecuteSmartRead(handle, SmartReadData, out int? win32Error);
            if (data is null)
                return new AtaSmartTemperatureReadResult(null, win32Error is int code
                    ? DescribeReadFailure(code)
                    : "O driver não retornou um setor SMART ATA completo.");
            if (!AtaSmartDataParser.TryParseAttributes(data, out IReadOnlyList<AtaSmartAttribute> attributes))
                return new AtaSmartTemperatureReadResult(null, "O disco retornou dados SMART ATA inválidos ou sem checksum válido.");

            int? temperature = AtaSmartDataParser.TryGetWesternDigitalTemperatureC(model, attributes);
            return temperature is int celsius
                ? new AtaSmartTemperatureReadResult(celsius, "Temperatura atual decodificada do atributo SMART ATA 194 do disco Western Digital.")
                : new AtaSmartTemperatureReadResult(null, "SMART ATA foi lido, mas não há um decodificador de temperatura validado para este modelo.");
        }
        catch (Exception ex)
        {
            return new AtaSmartTemperatureReadResult(null, $"A consulta SMART ATA falhou ({ex.GetType().Name}).");
        }
    }

    private static string DescribeReadFailure(int error) => error switch
    {
        5 or 1314 => $"O Windows negou acesso de leitura SMART ao disco (Win32 {error}); não foi solicitada alteração do disco.",
        1 or 50 or 87 => $"O controlador ou driver não aceitou a consulta SMART ATA (Win32 {error}).",
        2 or 3 or 1167 => $"O Windows não encontrou o disco físico consultado (Win32 {error}).",
        _ => $"A consulta SMART ATA não foi concluída (Win32 {error})."
    };

    /// <summary>Creates one pass-through request for SMART READ DATA (0xD0) or READ THRESHOLDS (0xD1).</summary>
    public static byte[] BuildCommandBuffer(byte smartFeature)
    {
        if (smartFeature is not (SmartReadData or SmartReadThresholds))
            throw new ArgumentOutOfRangeException(nameof(smartFeature), "Only ATA SMART read commands are supported.");

        int headerSize = Marshal.SizeOf<AtaPassThroughEx>();
        var request = new AtaPassThroughEx
        {
            Length = checked((ushort)headerSize),
            AtaFlags = AtaFlagsDrdyRequired | AtaFlagsDataIn,
            DataTransferLength = AtaSmartDataParser.SectorSize,
            TimeOutValue = 10,
            DataBufferOffset = (UIntPtr)headerSize,
            PreviousTaskFile = new byte[8],
            CurrentTaskFile = new byte[8]
        };
        request.CurrentTaskFile[0] = smartFeature;
        request.CurrentTaskFile[1] = 1; // SMART subcommand revision
        request.CurrentTaskFile[2] = 1;
        request.CurrentTaskFile[3] = SmartCylinderLow;
        request.CurrentTaskFile[4] = SmartCylinderHigh;
        request.CurrentTaskFile[5] = 0xA0;
        request.CurrentTaskFile[6] = SmartCommand;

        var buffer = new byte[headerSize + AtaSmartDataParser.SectorSize];
        IntPtr nativeHeader = Marshal.AllocHGlobal(headerSize);
        try
        {
            Marshal.StructureToPtr(request, nativeHeader, false);
            Marshal.Copy(nativeHeader, buffer, 0, headerSize);
        }
        finally
        {
            Marshal.FreeHGlobal(nativeHeader);
        }
        return buffer;
    }

    private static byte[]? ExecuteSmartRead(SafeFileHandle handle, byte smartFeature, out int? win32Error)
    {
        win32Error = null;
        byte[] request = BuildCommandBuffer(smartFeature);
        int headerSize = Marshal.SizeOf<AtaPassThroughEx>();
        byte[] input = request[..headerSize];
        byte[] output = new byte[request.Length];
        if (!DeviceIoControl(handle, IoctlAtaPassThrough, input, checked((uint)input.Length),
                output, checked((uint)output.Length), out uint bytesReturned, IntPtr.Zero))
        {
            win32Error = Marshal.GetLastWin32Error();
            return null;
        }

        if (bytesReturned < checked((uint)output.Length))
            return null;

        return output.AsSpan(headerSize, AtaSmartDataParser.SectorSize).ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AtaPassThroughEx
    {
        public ushort Length;
        public ushort AtaFlags;
        public byte PathId;
        public byte TargetId;
        public byte Lun;
        public byte ReservedAsUchar;
        public uint DataTransferLength;
        public uint TimeOutValue;
        public uint ReservedAsUlong;
        public UIntPtr DataBufferOffset;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] PreviousTaskFile;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] CurrentTaskFile;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint controlCode,
        byte[] inputBuffer, uint inputBufferSize, byte[] outputBuffer, uint outputBufferSize,
        out uint bytesReturned, IntPtr overlapped);
}

public sealed record AtaSmartTemperatureReadResult(double? TemperatureC, string Status);
