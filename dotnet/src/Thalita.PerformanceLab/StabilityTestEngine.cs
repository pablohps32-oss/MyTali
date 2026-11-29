using System.Diagnostics;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using Thalita.Core;

namespace Thalita.PerformanceLab;

public enum StabilityTestKind { Cpu, Memory }

public enum StabilityTestStopReason
{
    Completed,
    Cancelled,
    InvalidOptions,
    CpuTemperatureUnavailable,
    TemperatureLimitReached,
    MemoryBudgetUnavailable,
    MemoryHeadroomReached,
    MemoryAllocationFailed,
    MemoryDataMismatch,
    CpuWorkerHashMismatch,
    SensorReadFailed,
    WorkloadFailed
}

public sealed record StabilityTestOptions(
    StabilityTestKind Kind,
    TimeSpan Duration,
    int CpuThreads,
    int CpuIntensityPercent,
    int MemoryUsePercent,
    double MaxCpuTemperatureC,
    TimeSpan TelemetryInterval)
{
    public bool LimitedThermalModeConfirmed { get; init; }
}

public sealed record StabilitySystemResources(
    double? CpuBusyPercent,
    ulong? TotalPhysicalBytes,
    ulong? AvailablePhysicalBytes);

public sealed record StabilityTestSample(
    DateTimeOffset CapturedAtUtc,
    TimeSpan Elapsed,
    int ProgressPercent,
    double? CpuTemperatureC,
    double? MaxCpuTemperatureC,
    double? CpuBusyPercent,
    double? CpuClockMHz,
    double? CpuPowerWatts,
    ulong? AvailablePhysicalBytes,
    ulong AllocatedBytes,
    ulong VerifiedBytes,
    long CpuOperations,
    long ErrorCount)
{
    public double? AverageCpuTemperatureC { get; init; }
}

public sealed record StabilityMemoryBudget(
    bool IsSafe,
    ulong RequestedBytes,
    ulong ReserveBytes,
    string Explanation);

public sealed record StabilityTestResult(
    StabilityTestKind Kind,
    StabilityTestStopReason StopReason,
    string Summary,
    TimeSpan Elapsed,
    double? MaxCpuTemperatureC,
    int CpuThreads,
    ulong AllocatedBytes,
    ulong VerifiedBytes,
    long CpuOperations,
    long ErrorCount,
    IReadOnlyList<StabilityTestSample> Samples)
{
    public double? AverageCpuTemperatureC { get; init; }
    public bool? CpuWorkerHashesAgree { get; init; }
    public string? CpuWorkerVerificationHash { get; init; }
    public bool ThermalMonitoringLimited { get; init; }
    public bool Completed => StopReason == StabilityTestStopReason.Completed;
}

public sealed record StabilityThermalStartCheck(
    bool CanStart,
    double? TemperatureC,
    StabilityTestStopReason? StopReason,
    string Message)
{
    public bool LimitedMode { get; init; }
}

/// <summary>Bounded CPU/RAM stability workloads that operate only on app-owned buffers.</summary>
public sealed class StabilityTestEngine
{
    private const ulong MinimumBufferBytes = 64UL * 1024 * 1024;
    private const ulong BytesPerMiB = 1024UL * 1024;
    private const ulong MinimumSystemReserveBytes = 2UL * 1024 * 1024 * 1024;
    private static readonly TimeSpan MaximumDuration = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan MaximumTelemetryInterval = TimeSpan.FromSeconds(10);

    public static string? Validate(StabilityTestOptions options, int logicalProcessorCount)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (logicalProcessorCount < 1) return "O Windows não informou processadores lógicos disponíveis.";
        if (!Enum.IsDefined(options.Kind)) return "O tipo de teste solicitado não é reconhecido.";
        if (options.Duration <= TimeSpan.Zero || options.Duration > MaximumDuration)
            return "A duração deve ficar entre 1 segundo e 30 minutos.";
        if (options.CpuThreads < 1 || options.CpuThreads > logicalProcessorCount)
            return $"A quantidade de threads deve ficar entre 1 e {logicalProcessorCount}.";
        if (options.CpuIntensityPercent is < 10 or > 100)
            return "A intensidade do processador deve ficar entre 10% e 100%.";
        if (options.MemoryUsePercent is not (40 or 60 or 80))
            return "A memória pode usar 40%, 60% ou até 80% da memória disponível, respeitando a reserva do Windows.";
        if (!double.IsFinite(options.MaxCpuTemperatureC) || options.MaxCpuTemperatureC is < 60 or > 95)
            return "O limite térmico deve ficar entre 60 °C e 95 °C.";
        if (options.TelemetryInterval < TimeSpan.FromMilliseconds(100) || options.TelemetryInterval > MaximumTelemetryInterval)
            return "O intervalo de monitoramento deve ficar entre 100 ms e 10 segundos.";
        if (options.LimitedThermalModeConfirmed)
        {
            if (options.Kind != StabilityTestKind.Cpu)
                return "O modo limitado sem sensor térmico aceita somente teste de CPU; teste de RAM continua bloqueado.";
            if (options.Duration > TimeSpan.FromMinutes(2) || options.CpuThreads > Math.Min(2, logicalProcessorCount) ||
                options.CpuIntensityPercent > 50)
                return "Sem sensor térmico, o modo limitado exige até 2 minutos, no máximo 2 threads e intensidade de até 50%.";
        }
        return null;
    }

    public static StabilityMemoryBudget CalculateMemoryBudget(
        ulong totalPhysicalBytes,
        ulong availablePhysicalBytes,
        int requestedPercent)
    {
        if (totalPhysicalBytes == 0 || availablePhysicalBytes == 0 || availablePhysicalBytes > totalPhysicalBytes)
            return new(false, 0, 0, "O Windows não informou uma quantidade válida de memória física disponível.");
        if (requestedPercent is not (40 or 60 or 80))
            return new(false, 0, 0, "A porcentagem solicitada não é permitida.");

        ulong proportionalReserve = (ulong)((decimal)totalPhysicalBytes * 0.20m);
        ulong reserve = Math.Max(MinimumSystemReserveBytes, proportionalReserve);
        if (availablePhysicalBytes <= reserve)
            return new(false, 0, reserve, "Não há margem suficiente para reservar memória ao Windows e aos aplicativos abertos.");

        ulong percentBudget = (ulong)((decimal)availablePhysicalBytes * requestedPercent / 100m);
        ulong headroomBudget = availablePhysicalBytes - reserve;
        ulong requested = Math.Min(percentBudget, headroomBudget);
        if (requested < MinimumBufferBytes)
            return new(false, requested, reserve, "A margem segura é menor que 64 MiB; o teste de memória não será iniciado.");

        return new(true, requested, reserve,
            $"O teste usará até {requestedPercent}% da memória física atualmente disponível, sem consumir a reserva de segurança calculada para o Windows.");
    }

    public static double? ReadHighestCpuTemperature(HardwareSensorSnapshot? snapshot)
    {
        if (snapshot is null) return null;
        double[] values = snapshot.Readings
            .Where(x => string.Equals(x.HardwareType, "Cpu", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(x.SensorType, "Temperature", StringComparison.OrdinalIgnoreCase) &&
                        !StorageTemperatureMatcher.IsTemperatureThresholdReading(x) &&
                        x.Value is double value && double.IsFinite(value) && value >= 0 && value <= 150)
            .Select(x => x.Value!.Value)
            .ToArray();
        return values.Length == 0 ? null : values.Max();
    }

    public static StabilityThermalStartCheck CheckThermalStart(
        HardwareSensorSnapshot? snapshot,
        double maximumTemperatureC,
        bool allowLimitedCpuMode = false)
    {
        if (!double.IsFinite(maximumTemperatureC) || maximumTemperatureC is < 60 or > 95)
            return new(false, null, StabilityTestStopReason.InvalidOptions,
                "O limite térmico deve ficar entre 60 °C e 95 °C.");

        double? temperature = ReadHighestCpuTemperature(snapshot);
        if (temperature is null)
        {
            if (allowLimitedCpuMode)
                return new(true, null, null,
                    "Temperatura da CPU indisponível. O modo limitado não mede nem garante proteção térmica; duração curta, até 2 threads e até 50% de intensidade. Pare manualmente se notar aquecimento anormal.")
                { LimitedMode = true };
            return new(false, null, StabilityTestStopReason.CpuTemperatureUnavailable,
                "O teste não começou porque não há leitura válida de temperatura do processador. Os testes de CPU e memória exigem monitoramento térmico ativo.");
        }
        if (temperature >= maximumTemperatureC)
            return new(false, temperature, StabilityTestStopReason.TemperatureLimitReached,
                $"O teste não começou porque a temperatura atual ({temperature:0.#} °C) já atingiu o limite configurado ({maximumTemperatureC:0.#} °C).");

        return new(true, temperature, null,
            $"Temperatura inicial disponível: {temperature:0.#} °C; limite de parada: {maximumTemperatureC:0.#} °C.");
    }

    public static long CountPatternErrors(ReadOnlySpan<byte> buffer, int passNumber)
    {
        for (int index = 0; index < buffer.Length; index++)
        {
            if (buffer[index] != PatternAt(index, passNumber)) return 1;
        }
        return 0;
    }

    public static void WritePattern(Span<byte> buffer, int passNumber)
    {
        for (int index = 0; index < buffer.Length; index++)
            buffer[index] = PatternAt(index, passNumber);
    }

    public async Task<StabilityTestResult> RunAsync(
        StabilityTestOptions options,
        Func<HardwareSensorSnapshot> readSensors,
        Func<StabilitySystemResources> readSystemResources,
        IProgress<StabilityTestSample>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(readSensors);
        ArgumentNullException.ThrowIfNull(readSystemResources);
        string? invalidOptions = Validate(options, Environment.ProcessorCount);
        if (invalidOptions is not null)
            return Result(options.Kind, StabilityTestStopReason.InvalidOptions, invalidOptions, TimeSpan.Zero, null, options.CpuThreads, 0, 0, 0, 0, []);

        var samples = new List<StabilityTestSample>();
        HardwareSensorSnapshot initialSensors;
        StabilitySystemResources initialResources;
        try
        {
            initialSensors = await Task.Run(readSensors, cancellationToken).ConfigureAwait(false);
            initialResources = readSystemResources();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result(options.Kind, StabilityTestStopReason.Cancelled, "Teste cancelado antes de iniciar.", TimeSpan.Zero, null, options.CpuThreads, 0, 0, 0, 0, samples);
        }
        catch (Exception ex)
        {
            return Result(options.Kind, StabilityTestStopReason.SensorReadFailed,
                $"Não foi possível ler sensores antes do teste ({ex.GetType().Name}); nenhum trabalho foi iniciado.", TimeSpan.Zero,
                null, options.CpuThreads, 0, 0, 0, 0, samples);
        }

        StabilityThermalStartCheck thermalCheck = CheckThermalStart(initialSensors, options.MaxCpuTemperatureC,
            options.LimitedThermalModeConfirmed);
        if (!thermalCheck.CanStart)
            return Result(options.Kind, thermalCheck.StopReason ?? StabilityTestStopReason.InvalidOptions,
                thermalCheck.Message, TimeSpan.Zero, thermalCheck.TemperatureC,
                options.CpuThreads, 0, 0, 0, 0, samples);
        double? initialTemperature = thermalCheck.TemperatureC;
        double temperatureTotal = initialTemperature ?? 0;
        int temperatureSampleCount = initialTemperature.HasValue ? 1 : 0;

        StabilityMemoryBudget? memoryBudget = null;
        List<byte[]>? memoryBuffers = null;
        ulong targetBytes = 0;
        if (options.Kind == StabilityTestKind.Memory)
        {
            if (initialResources.TotalPhysicalBytes is not ulong total ||
                initialResources.AvailablePhysicalBytes is not ulong available)
                return Result(options.Kind, StabilityTestStopReason.MemoryBudgetUnavailable,
                    "O Windows não forneceu memória física disponível; o teste não foi iniciado.",
                    TimeSpan.Zero, initialTemperature, 0, 0, 0, 0, 0, samples);

            memoryBudget = CalculateMemoryBudget(total, available, options.MemoryUsePercent);
            if (!memoryBudget.IsSafe)
                return Result(options.Kind, StabilityTestStopReason.MemoryBudgetUnavailable, memoryBudget.Explanation,
                    TimeSpan.Zero, initialTemperature, 0, 0, 0, 0, 0, samples);

            targetBytes = memoryBudget.RequestedBytes;
            try
            {
                memoryBuffers = AllocateBuffers(targetBytes);
            }
            catch (OutOfMemoryException)
            {
                memoryBuffers?.Clear();
                return Result(options.Kind, StabilityTestStopReason.MemoryAllocationFailed,
                    "O Windows não conseguiu reservar a quantidade segura de memória calculada. Nenhum teste foi iniciado.",
                    TimeSpan.Zero, initialTemperature, 0, targetBytes, 0, 0, 0, samples);
            }
        }

        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var workload = new WorkloadCounters();
        var stopwatch = Stopwatch.StartNew();
        double? maximumTemperature = initialTemperature;
        var firstSample = CreateSample(initialSensors, initialResources, stopwatch.Elapsed, options.Duration, workload, targetBytes,
            maximumTemperature, initialTemperature);
        samples.Add(firstSample);
        progress?.Report(firstSample);

        Task workTask = options.Kind == StabilityTestKind.Cpu
            ? RunCpuWorkersAsync(options, stopwatch, workload, runCts.Token)
            : Task.Factory.StartNew(
                () => RunMemoryWorkload(memoryBuffers!, options.Duration, stopwatch, workload, runCts.Token),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        StabilityTestStopReason stopReason = StabilityTestStopReason.Completed;
        string summary = "O teste concluiu a duração configurada sem detectar erro.";
        while (!workTask.IsCompleted)
        {
            try
            {
                await Task.Delay(options.TelemetryInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                stopReason = StabilityTestStopReason.Cancelled;
                summary = "Teste cancelado pelo usuário.";
                runCts.Cancel();
                break;
            }

            if (stopwatch.Elapsed >= options.Duration)
            {
                stopReason = StabilityTestStopReason.Completed;
                runCts.Cancel();
                break;
            }

            HardwareSensorSnapshot currentSensors;
            StabilitySystemResources currentResources;
            try
            {
                currentSensors = await Task.Run(readSensors, CancellationToken.None).ConfigureAwait(false);
                currentResources = readSystemResources();
            }
            catch (Exception ex)
            {
                stopReason = StabilityTestStopReason.SensorReadFailed;
                summary = $"O teste parou porque a leitura de sensores falhou ({ex.GetType().Name}).";
                runCts.Cancel();
                break;
            }

            double? currentTemperature = ReadHighestCpuTemperature(currentSensors);
            if (currentTemperature is double current)
            {
                temperatureTotal += current;
                temperatureSampleCount++;
                if (maximumTemperature is null || current > maximumTemperature)
                    maximumTemperature = current;
            }
            double? averageTemperature = temperatureSampleCount > 0
                ? Math.Round(temperatureTotal / temperatureSampleCount, 1)
                : null;
            StabilityTestSample sample = CreateSample(currentSensors, currentResources, stopwatch.Elapsed, options.Duration,
                workload, targetBytes, maximumTemperature, averageTemperature);
            samples.Add(sample);
            progress?.Report(sample);
            double? temperature = sample.CpuTemperatureC;
            if (temperature is null && !options.LimitedThermalModeConfirmed)
            {
                stopReason = StabilityTestStopReason.CpuTemperatureUnavailable;
                summary = "O teste parou porque a leitura crítica de temperatura do processador ficou indisponível.";
                runCts.Cancel();
                break;
            }
            if (temperature is double observedTemperature && observedTemperature >= options.MaxCpuTemperatureC)
            {
                stopReason = StabilityTestStopReason.TemperatureLimitReached;
                summary = $"O teste parou ao atingir o limite térmico configurado de {options.MaxCpuTemperatureC:0.#} °C.";
                runCts.Cancel();
                break;
            }

            if (options.Kind == StabilityTestKind.Memory &&
                (currentResources.AvailablePhysicalBytes is not ulong availableNow ||
                 memoryBudget is null || availableNow <= memoryBudget.ReserveBytes))
            {
                stopReason = StabilityTestStopReason.MemoryHeadroomReached;
                summary = "O teste parou para preservar a margem de memória reservada ao Windows.";
                runCts.Cancel();
                break;
            }

        }

        if (cancellationToken.IsCancellationRequested && stopReason == StabilityTestStopReason.Completed)
        {
            stopReason = StabilityTestStopReason.Cancelled;
            summary = "Teste cancelado pelo usuário.";
            runCts.Cancel();
        }

        try
        {
            await workTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (runCts.IsCancellationRequested)
        {
            // Cancellation is an expected way to stop the workload.
        }
        catch (Exception ex)
        {
            stopReason = StabilityTestStopReason.WorkloadFailed;
            summary = $"O teste foi interrompido por uma falha interna ({ex.GetType().Name}).";
        }
        finally
        {
            memoryBuffers?.Clear();
        }

        stopwatch.Stop();
        bool? workerHashesAgree = null;
        string? workerVerificationHash = null;
        if (options.Kind == StabilityTestKind.Cpu)
        {
            string[] hashes = workload.WorkerHashes.ToArray();
            if (hashes.Length == options.CpuThreads)
            {
                workerHashesAgree = hashes.Distinct(StringComparer.Ordinal).Count() == 1;
                workerVerificationHash = workerHashesAgree.Value ? hashes[0] : null;
                if (!workerHashesAgree.Value)
                {
                    Interlocked.Increment(ref workload.ErrorCount);
                    stopReason = StabilityTestStopReason.CpuWorkerHashMismatch;
                    summary = "Os resultados de verificação dos workers de CPU divergiram; o teste não foi considerado estável.";
                }
            }
        }
        if (workload.ErrorCount > 0)
        {
            if (options.Kind == StabilityTestKind.Memory)
            {
                stopReason = StabilityTestStopReason.MemoryDataMismatch;
                summary = "O teste encontrou diferença ao conferir um padrão gravado na memória.";
            }
        }

        if (samples.Count == 0 || samples[^1].Elapsed != stopwatch.Elapsed)
        {
            StabilityTestSample final = samples.Count > 0
                ? samples[^1] with
                {
                    CapturedAtUtc = DateTimeOffset.UtcNow,
                    Elapsed = stopwatch.Elapsed,
                    ProgressPercent = ProgressPercent(stopwatch.Elapsed, options.Duration),
                    VerifiedBytes = (ulong)Math.Max(0, Interlocked.Read(ref workload.VerifiedBytes)),
                    CpuOperations = Interlocked.Read(ref workload.CpuOperations),
                    ErrorCount = Interlocked.Read(ref workload.ErrorCount)
                }
                : new StabilityTestSample(DateTimeOffset.UtcNow, stopwatch.Elapsed, ProgressPercent(stopwatch.Elapsed, options.Duration),
                    initialTemperature, maximumTemperature, initialResources.CpuBusyPercent, null, null, initialResources.AvailablePhysicalBytes, targetBytes,
                    (ulong)Math.Max(0, Interlocked.Read(ref workload.VerifiedBytes)), Interlocked.Read(ref workload.CpuOperations),
                    Interlocked.Read(ref workload.ErrorCount));
            samples.Add(final);
            progress?.Report(final);
        }

        return Result(options.Kind, stopReason, summary, stopwatch.Elapsed,
            maximumTemperature,
            options.Kind == StabilityTestKind.Cpu ? options.CpuThreads : 0,
            targetBytes,
            (ulong)Math.Max(0, Interlocked.Read(ref workload.VerifiedBytes)),
            Interlocked.Read(ref workload.CpuOperations),
            Interlocked.Read(ref workload.ErrorCount), samples) with
        {
            AverageCpuTemperatureC = temperatureSampleCount > 0
                ? Math.Round(temperatureTotal / temperatureSampleCount, 1)
                : null,
            CpuWorkerHashesAgree = workerHashesAgree,
            CpuWorkerVerificationHash = workerVerificationHash,
            ThermalMonitoringLimited = options.LimitedThermalModeConfirmed && !initialTemperature.HasValue
        };
    }

    private static async Task RunCpuWorkersAsync(
        StabilityTestOptions options,
        Stopwatch stopwatch,
        WorkloadCounters counters,
        CancellationToken cancellationToken)
    {
        Task[] workers = Enumerable.Range(0, options.CpuThreads)
            .Select(workerIndex => Task.Factory.StartNew(
                () => RunCpuWorker(workerIndex, options, stopwatch, counters, cancellationToken),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default))
            .ToArray();
        await Task.WhenAll(workers).ConfigureAwait(false);
    }

    private static void RunCpuWorker(
        int workerIndex,
        StabilityTestOptions options,
        Stopwatch stopwatch,
        WorkloadCounters counters,
        CancellationToken cancellationToken)
    {
        ulong integer = 0x9E3779B97F4A7C15UL ^ (uint)workerIndex;
        double floating = 1.0 + workerIndex;
        const int BatchSize = 256;
        TimeSpan cycle = TimeSpan.FromMilliseconds(100);
        while (!cancellationToken.IsCancellationRequested && stopwatch.Elapsed < options.Duration)
        {
            long cycleStart = Stopwatch.GetTimestamp();
            TimeSpan active = TimeSpan.FromTicks(cycle.Ticks * options.CpuIntensityPercent / 100);
            long operations = 0;
            while (Stopwatch.GetElapsedTime(cycleStart) < active &&
                   !cancellationToken.IsCancellationRequested && stopwatch.Elapsed < options.Duration)
            {
                for (int index = 0; index < BatchSize; index++)
                {
                    integer = unchecked(integer * 6364136223846793005UL + 1442695040888963407UL);
                    floating = Math.Sqrt(Math.Abs(floating) + 1.000001) * 1.0000001;
                    operations += 2;
                }
                Interlocked.Add(ref counters.CpuOperations, operations);
                operations = 0;
            }

            TimeSpan remaining = cycle - Stopwatch.GetElapsedTime(cycleStart);
            if (remaining > TimeSpan.Zero && options.CpuIntensityPercent < 100)
                cancellationToken.WaitHandle.WaitOne(remaining);
        }

        // Keep both integer and floating-point work observable to the runtime.
        Interlocked.Add(ref counters.WorkloadChecksum, unchecked((long)(integer ^ (ulong)BitConverter.DoubleToInt64Bits(floating))));
        counters.WorkerHashes.Add(ComputeWorkerVerificationHash());
    }

    private static string ComputeWorkerVerificationHash()
    {
        ulong integer = 0x9E3779B97F4A7C15UL;
        double floating = 1.0;
        for (int index = 0; index < 100_000; index++)
        {
            integer = unchecked(integer * 6364136223846793005UL + 1442695040888963407UL);
            floating = Math.Sqrt(Math.Abs(floating) + 1.000001) * 1.0000001;
        }
        Span<byte> state = stackalloc byte[16];
        BitConverter.TryWriteBytes(state, integer);
        BitConverter.TryWriteBytes(state[8..], BitConverter.DoubleToInt64Bits(floating));
        return Convert.ToHexString(SHA256.HashData(state));
    }

    private static void RunMemoryWorkload(
        IReadOnlyList<byte[]> buffers,
        TimeSpan duration,
        Stopwatch stopwatch,
        WorkloadCounters counters,
        CancellationToken cancellationToken)
    {
        int pass = 0;
        while (!cancellationToken.IsCancellationRequested && stopwatch.Elapsed < duration)
        {
            foreach (byte[] buffer in buffers)
            {
                if (cancellationToken.IsCancellationRequested) return;
                if (!TryWritePattern(buffer, pass, cancellationToken)) return;
                if (!TryCountPatternErrors(buffer, pass, cancellationToken, out long errors)) return;
                if (errors > 0) Interlocked.Add(ref counters.ErrorCount, errors);
                Interlocked.Add(ref counters.VerifiedBytes, buffer.Length);
                if (Interlocked.Read(ref counters.ErrorCount) > 0) return;
            }
            pass = (pass + 1) & 0x7F;
        }
    }

    private static List<byte[]> AllocateBuffers(ulong totalBytes)
    {
        const int ChunkBytes = 64 * 1024 * 1024;
        var buffers = new List<byte[]>();
        ulong remaining = totalBytes;
        try
        {
            while (remaining > 0)
            {
                int length = (int)Math.Min((ulong)ChunkBytes, remaining);
                buffers.Add(GC.AllocateUninitializedArray<byte>(length));
                remaining -= (uint)length;
            }
            return buffers;
        }
        catch
        {
            buffers.Clear();
            throw;
        }
    }

    private static StabilityTestSample CreateSample(
        HardwareSensorSnapshot sensors,
        StabilitySystemResources resources,
        TimeSpan elapsed,
        TimeSpan duration,
        WorkloadCounters counters,
        ulong targetBytes,
        double? maxTemperature,
        double? averageTemperature)
    {
        HardwareSensorReading[] cpuReadings = sensors.Readings
            .Where(x => string.Equals(x.HardwareType, "Cpu", StringComparison.OrdinalIgnoreCase) &&
                        x.Value is double value && double.IsFinite(value))
            .ToArray();
        double? temperature = ReadHighestCpuTemperature(sensors);
        double? sensorLoad = PreferredValue(cpuReadings, "Load", "Total");
        double? clock = PreferredValue(cpuReadings, "Clock", null, maximum: true);
        double? power = PreferredValue(cpuReadings, "Power", "Package");
        return new StabilityTestSample(
            DateTimeOffset.UtcNow,
            elapsed,
            ProgressPercent(elapsed, duration),
            temperature,
            maxTemperature,
            sensorLoad ?? resources.CpuBusyPercent,
            clock,
            power,
            resources.AvailablePhysicalBytes,
            targetBytes,
            (ulong)Math.Max(0, Interlocked.Read(ref counters.VerifiedBytes)),
            Interlocked.Read(ref counters.CpuOperations),
            Interlocked.Read(ref counters.ErrorCount))
        {
            AverageCpuTemperatureC = averageTemperature
        };
    }

    private static double? PreferredValue(
        IReadOnlyList<HardwareSensorReading> readings,
        string sensorType,
        string? nameHint,
        bool maximum = false)
    {
        HardwareSensorReading[] candidates = readings
            .Where(x => string.Equals(x.SensorType, sensorType, StringComparison.OrdinalIgnoreCase) && x.Value is double value && double.IsFinite(value))
            .ToArray();
        if (candidates.Length == 0) return null;
        HardwareSensorReading? preferred = nameHint is null
            ? null
            : candidates.FirstOrDefault(x => x.SensorName.Contains(nameHint, StringComparison.OrdinalIgnoreCase));
        if (preferred?.Value is double preferredValue) return preferredValue;
        return maximum ? candidates.Max(x => x.Value!.Value) : candidates.First().Value;
    }

    private static byte PatternAt(int index, int pass) => unchecked((byte)(index * 31 + pass * 73 + (index >> 8)));

    private static bool TryWritePattern(byte[] buffer, int passNumber, CancellationToken cancellationToken)
    {
        for (int index = 0; index < buffer.Length; index++)
        {
            buffer[index] = PatternAt(index, passNumber);
            if ((index & 0xFFFFF) == 0 && cancellationToken.IsCancellationRequested) return false;
        }
        return true;
    }

    private static bool TryCountPatternErrors(byte[] buffer, int passNumber, CancellationToken cancellationToken, out long errors)
    {
        errors = 0;
        for (int index = 0; index < buffer.Length; index++)
        {
            if (buffer[index] != PatternAt(index, passNumber)) errors++;
            if ((index & 0xFFFFF) == 0 && cancellationToken.IsCancellationRequested) return false;
        }
        return true;
    }

    private static int ProgressPercent(TimeSpan elapsed, TimeSpan duration) =>
        (int)Math.Clamp(elapsed.TotalMilliseconds * 100d / duration.TotalMilliseconds, 0d, 100d);

    private static StabilityTestResult Result(
        StabilityTestKind kind,
        StabilityTestStopReason reason,
        string summary,
        TimeSpan elapsed,
        double? maxTemperature,
        int threads,
        ulong allocated,
        ulong verified,
        long operations,
        long errors,
        IReadOnlyList<StabilityTestSample> samples) =>
        new(kind, reason, summary, elapsed, maxTemperature, threads, allocated, verified, operations, errors, samples.ToArray());

    private sealed class WorkloadCounters
    {
        public long CpuOperations;
        public long VerifiedBytes;
        public long ErrorCount;
        public long WorkloadChecksum;
        public ConcurrentBag<string> WorkerHashes { get; } = new();
    }
}
