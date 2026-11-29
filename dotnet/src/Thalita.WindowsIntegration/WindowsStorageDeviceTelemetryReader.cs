using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace Thalita.WindowsIntegration;

/// <summary>Read-only storage telemetry obtained through Windows storage IOCTLs.</summary>
public static class WindowsStorageDeviceTelemetryReader
{
    // The queried storage IOCTLs are metadata-only. Opening the device with
    // zero desired access avoids requesting GENERIC_READ, which can be denied
    // to ordinary callers even when the driver permits property queries.
    private const uint DeviceQueryAccess = 0;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x00000080;
    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const uint IoctlStoragePredictFailure = 0x002D1100;
    private const uint StorageDeviceTemperatureProperty = 52;
    private const int TemperatureDescriptorHeaderSize = 24;
    private const int TemperatureInfoSize = 16;
    private const int TemperatureInfoOffset = TemperatureDescriptorHeaderSize;

    public static WindowsStorageDeviceTelemetry Read(int physicalDriveNumber)
    {
        if (!OperatingSystem.IsWindows() || physicalDriveNumber < 0)
            return new WindowsStorageDeviceTelemetry(null, null, "A leitura direta só está disponível no Windows e com identificação física válida.");

        try
        {
            string path = $"\\\\.\\PhysicalDrive{physicalDriveNumber}";
            using SafeFileHandle handle = CreateFileW(path, DeviceQueryAccess, FileShareRead | FileShareWrite,
                IntPtr.Zero, OpenExisting, FileAttributeNormal, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                return new WindowsStorageDeviceTelemetry(null, null, DescribeTemperatureQueryFailure(error));
            }

            (double? temperature, string temperatureStatus) = ReadTemperature(handle);
            bool? failurePredicted = ReadFailurePrediction(handle);
            return new WindowsStorageDeviceTelemetry(temperature, failurePredicted, temperatureStatus);
        }
        catch (Exception ex)
        {
            // Unsupported property, controller, access, or response format stays unavailable.
            return new WindowsStorageDeviceTelemetry(null, null, $"A consulta de temperatura falhou ({ex.GetType().Name}).");
        }
    }

    public static string DescribeTemperatureQueryFailure(int win32Error) => win32Error switch
    {
        5 => "Acesso negado ao dispositivo físico (Win32 5); a consulta de temperatura não foi feita.",
        1 or 50 => $"O driver ou dispositivo não oferece a propriedade de temperatura consultada (Win32 {win32Error}).",
        2 or 3 or 1167 => $"O Windows não encontrou o dispositivo físico para a consulta de temperatura (Win32 {win32Error}).",
        _ => $"A consulta de temperatura não foi concluída (Win32 {win32Error})."
    };

    public static byte[] BuildTemperatureQueryBuffer()
    {
        // STORAGE_PROPERTY_QUERY contains PropertyId, QueryType and AdditionalParameters[1].
        // Its native size is 12 bytes on Windows due to structure alignment.
        byte[] query = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(query.AsSpan(0, 4), StorageDeviceTemperatureProperty);
        BinaryPrimitives.WriteUInt32LittleEndian(query.AsSpan(4, 4), 0); // PropertyStandardQuery
        return query;
    }

    public static bool TryParseTemperatureDescriptor(byte[] response, int bytesReturned, out double? temperatureC)
    {
        temperatureC = null;
        if (response is null || bytesReturned < TemperatureDescriptorHeaderSize || bytesReturned > response.Length)
            return false;

        ReadOnlySpan<byte> data = response.AsSpan(0, bytesReturned);
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data[..4]);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4));
        ushort infoCount = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(12, 2));
        if (version < TemperatureDescriptorHeaderSize || size < TemperatureDescriptorHeaderSize)
            return false;

        int availableSize = Math.Min(bytesReturned, size > int.MaxValue ? bytesReturned : (int)size);
        int completeEntries = Math.Max(0, (availableSize - TemperatureInfoOffset) / TemperatureInfoSize);
        int count = Math.Min(infoCount, completeEntries);
        short? firstValid = null;
        for (int i = 0; i < count; i++)
        {
            int offset = TemperatureInfoOffset + i * TemperatureInfoSize;
            ushort index = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2));
            short temperature = BinaryPrimitives.ReadInt16LittleEndian(data.Slice(offset + 2, 2));
            if (temperature is < -40 or > 150)
                continue;

            // Index 0 may be the composite drive temperature; otherwise keep the first supported sensor.
            if (index == 0)
            {
                temperatureC = temperature;
                return true;
            }

            firstValid ??= temperature;
        }

        if (firstValid is short fallback)
        {
            temperatureC = fallback;
            return true;
        }

        return false;
    }

    public static bool? ParseFailurePrediction(byte[] response, int bytesReturned)
    {
        if (response is null || bytesReturned < sizeof(uint) || bytesReturned > response.Length)
            return null;
        return BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(0, sizeof(uint))) != 0;
    }

    private static (double? TemperatureC, string Status) ReadTemperature(SafeFileHandle handle)
    {
        byte[] input = BuildTemperatureQueryBuffer();
        byte[] output = new byte[TemperatureDescriptorHeaderSize + TemperatureInfoSize * 8];
        if (!DeviceIoControl(handle, IoctlStorageQueryProperty, input, (uint)input.Length,
                output, (uint)output.Length, out uint bytesReturned, IntPtr.Zero))
        {
            int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            return (null, DescribeTemperatureQueryFailure(error));
        }

        if (TryParseTemperatureDescriptor(output, checked((int)bytesReturned), out double? temperature) && temperature is not null)
            return (temperature, "Temperatura atual informada pelo Windows Storage IOCTL.");

        return (null, "O driver respondeu, mas não informou uma medição atual de temperatura nesta propriedade.");
    }

    private static bool? ReadFailurePrediction(SafeFileHandle handle)
    {
        // STORAGE_PREDICT_FAILURE is a DWORD followed by 512 vendor-specific bytes.
        byte[] output = new byte[4 + 512];
        return DeviceIoControl(handle, IoctlStoragePredictFailure, Array.Empty<byte>(), 0,
                output, (uint)output.Length, out uint bytesReturned, IntPtr.Zero)
            ? ParseFailurePrediction(output, checked((int)bytesReturned))
            : null;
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

public sealed record WindowsStorageDeviceTelemetry(double? TemperatureC, bool? FailurePredicted,
    string TemperatureReadStatus = "Leitura de temperatura indisponível.");
