using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Thalita.WindowsIntegration;

public sealed record DiskBenchmarkMetric(
    double Median,
    double Mad,
    double LowerDispersionBound,
    double UpperDispersionBound,
    bool Inconclusive,
    string Unit);

public sealed record DiskBenchmarkPass(
    int PassNumber,
    double SequentialWriteMiBPerSecond,
    double SequentialReadMiBPerSecond,
    double RandomWriteIops,
    double RandomReadIops);

public sealed record DiskBenchmarkResult(
    string VolumeName,
    string FileSystem,
    ulong TestFileBytes,
    int WarmupPassesDiscarded,
    IReadOnlyList<DiskBenchmarkPass> MeasuredPasses,
    DiskBenchmarkMetric SequentialWrite,
    DiskBenchmarkMetric SequentialRead,
    DiskBenchmarkMetric RandomWrite,
    DiskBenchmarkMetric RandomRead,
    string Methodology);

/// <summary>Explicitly requested local-disk benchmark. Writes one unique temporary file and removes it on close.</summary>
public sealed class WindowsDiskBenchmarkService
{
    private const ulong TestFileBytes = 64UL * 1024 * 1024;
    private const int IoBufferBytes = 1024 * 1024;
    private const int RandomBlockBytes = 4096;
    private const int RandomOperationCount = 4096;
    private const int WarmupPassCount = 1;
    private const int MeasuredPassCount = 3;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint CreateNew = 1;
    private const uint FileAttributeTemporary = 0x00000100;
    private const uint FileAttributeHidden = 0x00000002;
    private const uint FileAttributeNotContentIndexed = 0x00002000;
    private const uint FileFlagWriteThrough = 0x80000000;
    private const uint FileFlagNoBuffering = 0x20000000;
    private const uint FileFlagDeleteOnClose = 0x04000000;
    private const uint MemCommit = 0x1000;
    private const uint MemReserve = 0x2000;
    private const uint PageReadWrite = 0x04;
    private const ulong MinimumFreeBytes = TestFileBytes + 16UL * 1024 * 1024;

    public DiskBenchmarkResult Run(
        string targetDirectory,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string directory = ValidateTargetDirectory(targetDirectory);
        string root = Path.GetPathRoot(directory) ?? throw new IOException("A raiz do volume selecionado não pôde ser identificada.");
        var drive = new DriveInfo(root);
        if (!drive.IsReady || drive.DriveType != DriveType.Fixed)
            throw new IOException("O benchmark aceita somente um volume fixo local pronto.");
        if (drive.AvailableFreeSpace < checked((long)MinimumFreeBytes))
            throw new IOException("O volume não possui espaço livre suficiente para o arquivo temporário de 64 MiB e a margem de segurança.");

        if (!GetDiskFreeSpaceW(root, out _, out uint bytesPerSector, out _, out _) ||
            bytesPerSector is 0 or > RandomBlockBytes || RandomBlockBytes % bytesPerSector != 0)
            throw new IOException("Não foi possível confirmar um alinhamento de setor compatível com o benchmark sem buffer.");

        string filePath = Path.Combine(directory, $".mytali-benchmark-{Guid.NewGuid():N}.tmp");
        using SafeFileHandle file = CreateFile(filePath, GenericRead | GenericWrite, 0, IntPtr.Zero, CreateNew,
            FileAttributeTemporary | FileAttributeHidden | FileAttributeNotContentIndexed |
            FileFlagNoBuffering | FileFlagWriteThrough | FileFlagDeleteOnClose, IntPtr.Zero);
        if (file.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "Não foi possível criar o arquivo temporário isolado.");

        IntPtr writeBuffer = IntPtr.Zero;
        IntPtr readBuffer = IntPtr.Zero;
        try
        {
            writeBuffer = VirtualAlloc(IntPtr.Zero, (UIntPtr)IoBufferBytes, MemReserve | MemCommit, PageReadWrite);
            readBuffer = VirtualAlloc(IntPtr.Zero, (UIntPtr)IoBufferBytes, MemReserve | MemCommit, PageReadWrite);
            if (writeBuffer == IntPtr.Zero || readBuffer == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Não foi possível reservar buffers alinhados para o benchmark.");

            // VirtualAlloc returns zeroed, page-aligned buffers. All I/O lengths and offsets are sector multiples.
            var passes = new List<DiskBenchmarkPass>(WarmupPassCount + MeasuredPassCount);
            int totalPasses = WarmupPassCount + MeasuredPassCount;
            for (int pass = 0; pass < totalPasses; pass++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report($"Passagem {pass + 1}/{totalPasses}: escrita sequencial…");
                double sequentialWrite = MeasureSequential(file, writeBuffer, readBuffer, write: true, cancellationToken);
                if (!FlushFileBuffers(file)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Falha ao concluir a escrita sequencial.");

                progress?.Report($"Passagem {pass + 1}/{totalPasses}: leitura sequencial…");
                double sequentialRead = MeasureSequential(file, writeBuffer, readBuffer, write: false, cancellationToken);

                int[] offsets = CreateRandomOffsets(pass + 0x4D595441);
                progress?.Report($"Passagem {pass + 1}/{totalPasses}: escrita aleatória 4 KiB…");
                double randomWrite = MeasureRandom(file, writeBuffer, readBuffer, offsets, write: true, cancellationToken);
                if (!FlushFileBuffers(file)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Falha ao concluir a escrita aleatória.");

                progress?.Report($"Passagem {pass + 1}/{totalPasses}: leitura aleatória 4 KiB…");
                double randomRead = MeasureRandom(file, writeBuffer, readBuffer, offsets, write: false, cancellationToken);
                if (pass >= WarmupPassCount)
                    passes.Add(new(pass, sequentialWrite, sequentialRead, randomWrite, randomRead));
            }

            return new(drive.VolumeLabel, drive.DriveFormat, TestFileBytes, WarmupPassCount, passes,
                DiskBenchmarkStatistics.Summarize(passes.Select(pass => pass.SequentialWriteMiBPerSecond), "MiB/s"),
                DiskBenchmarkStatistics.Summarize(passes.Select(pass => pass.SequentialReadMiBPerSecond), "MiB/s"),
                DiskBenchmarkStatistics.Summarize(passes.Select(pass => pass.RandomWriteIops), "IOPS"),
                DiskBenchmarkStatistics.Summarize(passes.Select(pass => pass.RandomReadIops), "IOPS"),
                "Arquivo descartável de 64 MiB; CreateFile com FILE_FLAG_NO_BUFFERING | FILE_FLAG_WRITE_THROUGH; offsets e buffers alinhados a 4096 B; uma passagem de aquecimento descartada; três passagens medidas; mediana e MAD. Leitura/escrita são sequenciais e aleatórias síncronas; isso não representa desempenho de aplicativos nem latência real de jogos.");
        }
        finally
        {
            if (writeBuffer != IntPtr.Zero) VirtualFree(writeBuffer, UIntPtr.Zero, 0x8000);
            if (readBuffer != IntPtr.Zero) VirtualFree(readBuffer, UIntPtr.Zero, 0x8000);
        }
    }

    private static double MeasureSequential(
        SafeFileHandle file, IntPtr writeBuffer, IntPtr readBuffer, bool write, CancellationToken cancellationToken)
    {
        Stopwatch timer = Stopwatch.StartNew();
        for (long offset = 0; offset < (long)TestFileBytes; offset += IoBufferBytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Seek(file, offset);
            IntPtr buffer = write ? writeBuffer : readBuffer;
            if (write) WriteExactly(file, buffer, IoBufferBytes);
            else ReadExactly(file, buffer, IoBufferBytes);
        }
        timer.Stop();
        return TestFileBytes / (1024d * 1024d) / Math.Max(timer.Elapsed.TotalSeconds, 0.000001);
    }

    private static double MeasureRandom(
        SafeFileHandle file, IntPtr writeBuffer, IntPtr readBuffer, IReadOnlyList<int> offsets,
        bool write, CancellationToken cancellationToken)
    {
        Stopwatch timer = Stopwatch.StartNew();
        foreach (int offset in offsets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Seek(file, offset);
            if (write) WriteExactly(file, writeBuffer, RandomBlockBytes);
            else ReadExactly(file, readBuffer, RandomBlockBytes);
        }
        timer.Stop();
        return offsets.Count / Math.Max(timer.Elapsed.TotalSeconds, 0.000001);
    }

    private static int[] CreateRandomOffsets(int seed)
    {
        int blockCount = checked((int)(TestFileBytes / RandomBlockBytes));
        var random = new Random(seed);
        return Enumerable.Range(0, RandomOperationCount)
            .Select(_ => random.Next(blockCount) * RandomBlockBytes)
            .ToArray();
    }

    private static string ValidateTargetDirectory(string targetDirectory)
    {
        if (string.IsNullOrWhiteSpace(targetDirectory)) throw new ArgumentException("Selecione uma pasta local para o benchmark.", nameof(targetDirectory));
        string fullPath = Path.GetFullPath(targetDirectory);
        if (!Directory.Exists(fullPath)) throw new DirectoryNotFoundException("A pasta selecionada não existe.");
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(root) || root.StartsWith("\\\\", StringComparison.Ordinal))
            throw new IOException("Caminhos de rede não são aceitos.");

        var current = new DirectoryInfo(fullPath);
        while (current is not null && !string.Equals(current.FullName.TrimEnd(Path.DirectorySeparatorChar),
                   root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("A pasta selecionada contém um ponto de redirecionamento; escolha uma pasta local comum.");
            current = current.Parent;
        }
        return fullPath;
    }

    private static void Seek(SafeFileHandle file, long offset)
    {
        if (!SetFilePointerEx(file, offset, out _, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Não foi possível posicionar o arquivo temporário.");
    }

    private static void WriteExactly(SafeFileHandle file, IntPtr buffer, int bytes)
    {
        if (!WriteFile(file, buffer, (uint)bytes, out uint written, IntPtr.Zero) || written != (uint)bytes)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "A escrita do arquivo temporário foi incompleta.");
    }

    private static void ReadExactly(SafeFileHandle file, IntPtr buffer, int bytes)
    {
        if (!ReadFile(file, buffer, (uint)bytes, out uint read, IntPtr.Zero) || read != (uint)bytes)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "A leitura do arquivo temporário foi incompleta.");
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceW(string rootPathName, out uint sectorsPerCluster,
        out uint bytesPerSector, out uint numberOfFreeClusters, out uint totalNumberOfClusters);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint allocationType, uint protect);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualFree(IntPtr address, UIntPtr size, uint freeType);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFilePointerEx(SafeFileHandle file, long distanceToMove, out long newFilePointer, uint moveMethod);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(SafeFileHandle file, IntPtr buffer, uint numberOfBytesToWrite,
        out uint numberOfBytesWritten, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(SafeFileHandle file, IntPtr buffer, uint numberOfBytesToRead,
        out uint numberOfBytesRead, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffers(SafeFileHandle file);
}

public static class DiskBenchmarkStatistics
{
    public static DiskBenchmarkMetric Summarize(IEnumerable<double> source, string unit)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(unit)) throw new ArgumentException("Unidade obrigatória.", nameof(unit));
        double[] values = source.Where(value => double.IsFinite(value) && value >= 0).Order().ToArray();
        if (values.Length < 3) throw new ArgumentException("São necessárias ao menos três passagens válidas.", nameof(source));
        double median = Median(values);
        double mad = Median(values.Select(value => Math.Abs(value - median)).Order().ToArray());
        double ratio = median <= 0 ? double.PositiveInfinity : mad / median;
        return new(median, mad, Math.Max(0, median - mad), median + mad, ratio > 0.20, unit);
    }

    private static double Median(IReadOnlyList<double> sorted) => sorted.Count % 2 == 1
        ? sorted[sorted.Count / 2]
        : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2d;
}
