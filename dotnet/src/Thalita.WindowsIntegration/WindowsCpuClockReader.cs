using System.Runtime.InteropServices;
using Thalita.Core;

namespace Thalita.WindowsIntegration;

/// <summary>Reads current CPU frequency from Windows counters, with the power API as a fallback; no setting is changed.</summary>
public static class WindowsCpuClockReader
{
    private const int ProcessorInformation = 11;
    private const ushort AllProcessorGroups = 0xffff;
    private const uint MaximumLogicalProcessors = 1024;

    public static CpuClockLiveReading? ReadCurrent()
    {
        if (!OperatingSystem.IsWindows()) return null;

        CpuClockLiveReading? performanceCounterReading = TryReadWindowsProcessorFrequencyCounter();
        if (performanceCounterReading is not null) return performanceCounterReading;

        IntPtr output = IntPtr.Zero;
        try
        {
            uint processorCount = GetActiveProcessorCount(AllProcessorGroups);
            if (processorCount is 0 or > MaximumLogicalProcessors)
                processorCount = (uint)Math.Clamp(Environment.ProcessorCount, 1, (int)MaximumLogicalProcessors);

            int entrySize = Marshal.SizeOf<ProcessorPowerInformation>();
            uint outputLength = checked(processorCount * (uint)entrySize);
            output = Marshal.AllocHGlobal(checked((int)outputLength));
            int status = CallNtPowerInformation(ProcessorInformation, IntPtr.Zero, 0, output, outputLength);
            if (status != 0) return null;

            var currentFrequencies = new uint[checked((int)processorCount)];
            for (int index = 0; index < currentFrequencies.Length; index++)
            {
                ProcessorPowerInformation info = Marshal.PtrToStructure<ProcessorPowerInformation>(
                    IntPtr.Add(output, checked(index * entrySize)));
                currentFrequencies[index] = info.CurrentMhz;
            }

            return CpuClockTelemetry.SummarizeWindowsCurrentFrequencies(currentFrequencies, DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or
                                   MarshalDirectiveException or ArgumentException or OverflowException)
        {
            return null;
        }
        finally
        {
            if (output != IntPtr.Zero) Marshal.FreeHGlobal(output);
        }
    }

    private static CpuClockLiveReading? TryReadWindowsProcessorFrequencyCounter()
    {
        // IMPORTANT (C8): "\Processor Information(_Total)\Processor Frequency" is NOMINAL/BASE frequency, not current.
        // Real current/boost frequency = "% Processor Performance" (can exceed 100 on boost) × base MHz.
        // When "% Processor Performance" cannot be read we do NOT present base frequency as current: return null
        // so the caller falls back to CallNtPowerInformation, and ultimately reports "indisponível".
        IntPtr query = IntPtr.Zero;
        try
        {
            if (PdhOpenQueryW(null, UIntPtr.Zero, out query) != 0 || query == IntPtr.Zero) return null;

            // PDH localizes these English counter paths for the installed Windows language.
            if (PdhAddEnglishCounterW(query, "\\Processor Information(_Total)\\Processor Frequency",
                    UIntPtr.Zero, out IntPtr baseCounter) != 0 || baseCounter == IntPtr.Zero)
                return null;
            if (PdhAddEnglishCounterW(query, "\\Processor Information(_Total)\\% Processor Performance",
                    UIntPtr.Zero, out IntPtr perfCounter) != 0 || perfCounter == IntPtr.Zero)
                return null;

            // % Processor Performance needs two samples to compute a rate; base frequency is a raw value.
            if (PdhCollectQueryData(query) != 0) return null;
            System.Threading.Thread.Sleep(25);
            if (PdhCollectQueryData(query) != 0) return null;

            if (!TryReadDouble(baseCounter, out double baseMhz) || baseMhz <= 0 || baseMhz > 10_000)
                return null;
            // % Processor Performance can be >100 on boost; sane upper bound rejects garbage. NaN/Inf rejected.
            if (!TryReadDouble(perfCounter, out double performancePercent) ||
                performancePercent < 0 || performancePercent > 100_000 || !double.IsFinite(performancePercent))
                return null;

            double currentMhz = performancePercent / 100.0 * baseMhz;
            if (!double.IsFinite(currentMhz) || currentMhz <= 0 || currentMhz > 10_000) return null;

            int logicalProcessorCount = Math.Clamp(Environment.ProcessorCount, 1, (int)MaximumLogicalProcessors);
            return new CpuClockLiveReading(currentMhz, logicalProcessorCount,
                $"frequência atual (% Processor Performance × base {baseMhz:0.#} MHz)", "Contador de frequência do Windows",
                DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or
                                   MarshalDirectiveException or ArgumentException or OverflowException)
        {
            return null;
        }
        finally
        {
            if (query != IntPtr.Zero) _ = PdhCloseQuery(query);
        }
    }

    private static bool TryReadDouble(IntPtr counter, out double value)
    {
        value = 0;
        if (PdhGetFormattedCounterValue(counter, PdhFormatDouble, out _, out PdhFormattedCounterValue result) != 0)
            return false;
        if (result.CStatus is not (PdhStatusValidData or PdhStatusNewData)) return false;
        if (!double.IsFinite(result.DoubleValue)) return false;
        value = result.DoubleValue;
        return true;
    }

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern int CallNtPowerInformation(int informationLevel, IntPtr inputBuffer,
        uint inputBufferLength, IntPtr outputBuffer, uint outputBufferLength);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetActiveProcessorCount(ushort groupNumber);

    private const uint PdhFormatDouble = 0x00000200;
    private const uint PdhStatusValidData = 0;
    private const uint PdhStatusNewData = 1;

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhOpenQueryW(string? dataSource, UIntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, UIntPtr userData,
        out IntPtr counter);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint counterType,
        out PdhFormattedCounterValue value);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCloseQuery(IntPtr query);

    [StructLayout(LayoutKind.Explicit)]
    private struct PdhFormattedCounterValue
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorPowerInformation
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }
}
