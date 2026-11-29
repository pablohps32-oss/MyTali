using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;
using Thalita.Core;

namespace Thalita.WindowsIntegration;

/// <summary>Reads the NVMe SMART/Health log through Windows' documented read-only storage query IOCTL.</summary>
public static class NvmeHealthLogReader
{
    private const uint GenericRead = 0x80000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x00000080;
    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const uint StorageDeviceProtocolSpecificProperty = 50;
    private const uint ProtocolTypeNvme = 3;
    private const uint NvmeDataTypeLogPage = 2;
    private const uint NvmeLogPageHealthInfo = 0x02;
    private const int ProtocolDataOffset = 40;
    private const int ProtocolDataDescriptorOffset = 8;
    private const int ProtocolDataDescriptorSize = 48;

    public static NvmeSmartHealthInfo? Read(int physicalDriveNumber, string deviceId)
    {
        if (!OperatingSystem.IsWindows() || physicalDriveNumber < 0 || string.IsNullOrWhiteSpace(deviceId))
            return null;

        try
        {
            string path = $"\\\\.\\PhysicalDrive{physicalDriveNumber}";
            using SafeFileHandle handle = CreateFileW(path, GenericRead, FileShareRead | FileShareWrite,
                IntPtr.Zero, OpenExisting, FileAttributeNormal, IntPtr.Zero);
            if (handle.IsInvalid)
                return null;

            byte[] input = BuildQueryBuffer();
            byte[] output = new byte[ProtocolDataDescriptorOffset + ProtocolDataOffset + NvmeHealthLogParser.LogSize];
            if (!DeviceIoControl(handle, IoctlStorageQueryProperty, input, (uint)input.Length,
                    output, (uint)output.Length, out uint bytesReturned, IntPtr.Zero))
                return null;

            if (!TryExtractHealthLog(output, checked((int)bytesReturned), out byte[] log))
                return null;
            return NvmeHealthLogParser.Parse(deviceId, log);
        }
        catch
        {
            // Unsupported controller, permission denial, or malformed provider response means unavailable.
            return null;
        }
    }

    public static byte[] BuildQueryBuffer()
    {
        byte[] buffer = new byte[ProtocolDataDescriptorOffset + ProtocolDataOffset + NvmeHealthLogParser.LogSize];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), StorageDeviceProtocolSpecificProperty);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4, 4), 0); // PropertyStandardQuery
        Span<byte> protocol = buffer.AsSpan(ProtocolDataDescriptorOffset, ProtocolDataOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(protocol[0..4], ProtocolTypeNvme);
        BinaryPrimitives.WriteUInt32LittleEndian(protocol[4..8], NvmeDataTypeLogPage);
        BinaryPrimitives.WriteUInt32LittleEndian(protocol[8..12], NvmeLogPageHealthInfo);
        BinaryPrimitives.WriteUInt32LittleEndian(protocol[12..16], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(protocol[16..20], ProtocolDataOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(protocol[20..24], NvmeHealthLogParser.LogSize);
        return buffer;
    }

    public static bool TryExtractHealthLog(byte[] response, int bytesReturned, out byte[] log)
    {
        log = [];
        if (response is null || bytesReturned < ProtocolDataDescriptorSize || bytesReturned > response.Length)
            return false;

        ReadOnlySpan<byte> span = response.AsSpan(0, bytesReturned);
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(span[..4]);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(4, 4));
        ReadOnlySpan<byte> protocol = span.Slice(ProtocolDataDescriptorOffset, ProtocolDataOffset);
        uint protocolType = BinaryPrimitives.ReadUInt32LittleEndian(protocol[..4]);
        uint dataType = BinaryPrimitives.ReadUInt32LittleEndian(protocol.Slice(4, 4));
        uint dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(protocol.Slice(16, 4));
        uint dataLength = BinaryPrimitives.ReadUInt32LittleEndian(protocol.Slice(20, 4));

        if (version < ProtocolDataDescriptorSize || size < ProtocolDataDescriptorSize ||
            protocolType != ProtocolTypeNvme || dataType != NvmeDataTypeLogPage ||
            dataOffset < ProtocolDataOffset || dataLength < NvmeHealthLogParser.LogSize)
            return false;

        ulong start = (ulong)ProtocolDataDescriptorOffset + dataOffset;
        ulong end = start + NvmeHealthLogParser.LogSize;
        if (end > (ulong)bytesReturned || end > (ulong)response.Length)
            return false;

        log = span.Slice((int)start, NvmeHealthLogParser.LogSize).ToArray();
        return true;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint controlCode,
        byte[] inputBuffer, uint inputBufferSize, byte[] outputBuffer, uint outputBufferSize,
        out uint bytesReturned, IntPtr overlapped);
}
