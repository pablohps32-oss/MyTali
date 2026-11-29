using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Thalita.PerformanceLab;

public sealed record PresentMonCaptureOptions(
    string ExecutablePath,
    int ProcessId,
    string OutputCsvPath,
    TimeSpan Duration);

public sealed record PresentMonCaptureResult(
    string OutputCsvPath,
    bool Canceled,
    int? ExitCode,
    string StandardError,
    string StandardOutput);

/// <summary>Runs the separately obtained PresentMon console application for one process.</summary>
public static class PresentMonCaptureService
{
    public const int MaximumDurationSeconds = 1800;

    public static ProcessStartInfo CreateStartInfo(PresentMonCaptureOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Validate(options);

        var startInfo = new ProcessStartInfo
        {
            FileName = Path.GetFullPath(options.ExecutablePath),
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(options.ExecutablePath))!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (string argument in BuildArguments(options))
            startInfo.ArgumentList.Add(argument);
        return startInfo;
    }

    public static IReadOnlyList<string> BuildArguments(PresentMonCaptureOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Validate(options);
        return
        [
            "--process_id", options.ProcessId.ToString(CultureInfo.InvariantCulture),
            "--output_file", Path.GetFullPath(options.OutputCsvPath),
            "--timed", ((int)options.Duration.TotalSeconds).ToString(CultureInfo.InvariantCulture),
            "--session_name", $"MyTali-{Guid.NewGuid():N}",
            "--terminate_on_proc_exit",
            "--terminate_after_timed",
            "--no_console_stats"
        ];
    }

    public static async Task<PresentMonCaptureResult> CaptureAsync(
        PresentMonCaptureOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        Validate(options);
        string outputPath = Path.GetFullPath(options.OutputCsvPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

        using var process = new Process { StartInfo = CreateStartInfo(options), EnableRaisingEvents = true };
        var stdout = new BoundedOutput();
        var stderr = new BoundedOutput();
        process.OutputDataReceived += (_, eventArgs) => stdout.Append(eventArgs.Data);
        process.ErrorDataReceived += (_, eventArgs) => stderr.Append(eventArgs.Data);

        if (!process.Start())
            throw new InvalidOperationException("O processo PresentMon não iniciou.");

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        bool canceled = false;
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            canceled = true;
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
        }

        // Flush asynchronous output events after the process exits.
        process.WaitForExit();
        return new PresentMonCaptureResult(outputPath, canceled, process.ExitCode, stderr.Value, stdout.Value);
    }

    public static void Validate(PresentMonCaptureOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ExecutablePath) || !Path.IsPathFullyQualified(options.ExecutablePath))
            throw new ArgumentException("Selecione o caminho completo do executável oficial PresentMon.", nameof(options));
        if (!File.Exists(options.ExecutablePath) || !string.Equals(Path.GetExtension(options.ExecutablePath), ".exe", StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException("O executável PresentMon selecionado não existe ou não é um arquivo .exe.", options.ExecutablePath);
        if (!Path.GetFileNameWithoutExtension(options.ExecutablePath).Contains("PresentMon", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("O arquivo selecionado precisa ter PresentMon no nome. Baixe-o somente da fonte oficial.", nameof(options));
        if (options.ProcessId <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Selecione um processo em execução.");
        if (string.IsNullOrWhiteSpace(options.OutputCsvPath) || !Path.IsPathFullyQualified(options.OutputCsvPath) ||
            !string.Equals(Path.GetExtension(options.OutputCsvPath), ".csv", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("O destino da captura precisa ser um caminho completo com extensão .csv.", nameof(options));
        double seconds = options.Duration.TotalSeconds;
        if (!double.IsFinite(seconds) || seconds < 1 || seconds > MaximumDurationSeconds || seconds != Math.Truncate(seconds))
            throw new ArgumentOutOfRangeException(nameof(options), $"A duração deve ser um número inteiro entre 1 e {MaximumDurationSeconds} segundos.");
    }

    private sealed class BoundedOutput
    {
        private const int MaxChars = 16_000;
        private readonly StringBuilder _builder = new();
        private readonly object _sync = new();

        public string Value
        {
            get { lock (_sync) return _builder.ToString(); }
        }

        public void Append(string? line)
        {
            if (line is null) return;
            lock (_sync)
            {
                if (_builder.Length >= MaxChars) return;
                int available = MaxChars - _builder.Length;
                _builder.AppendLine(line.Length <= available ? line : line[..available]);
            }
        }
    }
}
