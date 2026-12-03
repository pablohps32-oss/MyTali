using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Thalita.PerformanceLab;

public sealed record PresentMonLiveCaptureOptions(
    string ExecutablePath,
    int ProcessId,
    string ProcessName,
    long TargetCreationTimeFileTimeUtc);

public sealed record PresentMonLiveCaptureResult(
    bool Canceled,
    int? ExitCode,
    int FramesRead,
    string Diagnostic);

/// <summary>Streams PresentMon's flushed CSV output for one already-running process without elevating it.</summary>
public static class PresentMonLiveCaptureService
{
    public static ProcessStartInfo CreateStartInfo(PresentMonLiveCaptureOptions options)
    {
        Validate(options);
        string executablePath = Path.GetFullPath(options.ExecutablePath);
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Path.GetDirectoryName(executablePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        string[] arguments =
        [
            "--process_id", options.ProcessId.ToString(CultureInfo.InvariantCulture),
            "--output_stdout",
            "--session_name", $"MyTali-Overlay-{Guid.NewGuid():N}",
            "--terminate_on_proc_exit",
            "--no_console_stats",
            "--no_track_gpu"
        ];
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);
        return startInfo;
    }

    public static async Task<PresentMonLiveCaptureResult> CaptureAsync(
        PresentMonLiveCaptureOptions options,
        Action<PresentMonLiveFrameMetrics> onFrame,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onFrame);
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("A captura ao vivo requer Windows.");
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        if (new System.Security.Principal.WindowsPrincipal(identity).IsInRole(
            System.Security.Principal.WindowsBuiltInRole.Administrator))
            throw new InvalidOperationException("Abra o My Tali sem privilégios administrativos para capturar FPS.");
        Validate(options);
        cancellationToken.ThrowIfCancellationRequested();
        VerifyTargetProcess(options);

        using var process = new Process { StartInfo = CreateStartInfo(options), EnableRaisingEvents = true };
        var accumulator = new PresentMonLiveFrameAccumulator();
        var sync = new object();
        var errorOutput = new BoundedText();
        int framesRead = 0;
        process.OutputDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is null) return;
            PresentMonLiveFrameMetrics? metrics;
            lock (sync)
            {
                metrics = accumulator.AddLine(eventArgs.Data, DateTimeOffset.UtcNow);
                if (metrics is not null) framesRead++;
            }
            if (metrics is not null)
            {
                try { onFrame(metrics); }
                catch (Exception) { /* A view update must not stop the ETW capture. */ }
            }
        };
        process.ErrorDataReceived += (_, eventArgs) => errorOutput.Append(eventArgs.Data);

        if (!process.Start())
            throw new InvalidOperationException("O processo PresentMon não iniciou.");

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        bool canceled = false;
        try
        {
            using (cancellationToken.Register(() => TerminateStartedProcess(process)))
            {
                try
                {
                    await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    canceled = true;
                    TerminateStartedProcess(process);
                    await process.WaitForExitAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (!process.HasExited)
            {
                TerminateStartedProcess(process);
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            process.WaitForExit(); // Flush asynchronous line events before reading the result.
        }

        int exitCode = process.ExitCode;
        string diagnostic = canceled
            ? "Captura PresentMon encerrada junto com a sobreposição."
            : exitCode == 0
                ? "Captura PresentMon encerrada."
                : FormatFailure(exitCode, errorOutput.Value);
        return new PresentMonLiveCaptureResult(canceled, exitCode, framesRead, diagnostic);
    }

    public static void Validate(PresentMonLiveCaptureOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.ExecutablePath) || !Path.IsPathFullyQualified(options.ExecutablePath))
            throw new ArgumentException("Selecione o caminho completo do executável oficial PresentMon.", nameof(options));
        if (!File.Exists(options.ExecutablePath) || !string.Equals(Path.GetExtension(options.ExecutablePath), ".exe", StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException("O executável PresentMon selecionado não existe ou não é um arquivo .exe.", options.ExecutablePath);
        if (!Path.GetFileNameWithoutExtension(options.ExecutablePath).Contains("PresentMon", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("O arquivo selecionado precisa ter PresentMon no nome. Baixe-o somente da fonte oficial.", nameof(options));
        if (options.ProcessId <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Selecione um processo em execução.");
        if (string.IsNullOrWhiteSpace(options.ProcessName) || options.TargetCreationTimeFileTimeUtc <= 0)
            throw new ArgumentException("A identidade do processo precisa ter nome e horário de início verificados.", nameof(options));
    }

    private static void VerifyTargetProcess(PresentMonLiveCaptureOptions options)
    {
        try
        {
            using Process target = Process.GetProcessById(options.ProcessId);
            if (!target.ProcessName.Equals(options.ProcessName, StringComparison.OrdinalIgnoreCase) ||
                target.StartTime.ToUniversalTime().ToFileTimeUtc() != options.TargetCreationTimeFileTimeUtc)
                throw new InvalidOperationException("O processo selecionado mudou; atualize a lista de janelas.");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("O processo selecionado não está mais disponível com a mesma identidade.", ex);
        }
    }

    private static void TerminateStartedProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        catch (NotSupportedException) { }
    }

    private static string FormatFailure(int exitCode, string errorOutput)
    {
        string firstLine = errorOutput.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Length > 0) ?? string.Empty;
        if (firstLine.Length > 240) firstLine = firstLine[..240];
        return firstLine.Length == 0
            ? $"PresentMon encerrou com código {exitCode}. Verifique o executável selecionado e o acesso do Windows à coleta ETW."
            : $"PresentMon encerrou com código {exitCode}: {firstLine}";
    }

    private sealed class BoundedText
    {
        private const int MaximumCharacters = 4000;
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
                if (_builder.Length >= MaximumCharacters) return;
                int remaining = MaximumCharacters - _builder.Length;
                _builder.AppendLine(line.Length <= remaining ? line : line[..remaining]);
            }
        }
    }
}
