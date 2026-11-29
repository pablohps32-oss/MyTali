using System.Diagnostics;
using System.Numerics;
using System.Text.Json;

namespace Thalita.PerformanceLab;

public enum CpuPathTracingMode { SingleCore, MultiCore }
public enum CpuPathTracingRunKind { SinglePass, Sustained }

public sealed record CpuPathTracingOptions(
    CpuPathTracingMode Mode,
    CpuPathTracingRunKind RunKind,
    int WorkerThreads,
    int Width = BenchRenderer.ReferenceWidth,
    int Height = BenchRenderer.ReferenceHeight,
    int SamplesPerPixel = BenchRenderer.ReferenceSamplesPerPixel,
    int TileSize = BenchRenderer.ReferenceTileSize,
    TimeSpan? SustainedDuration = null);

public sealed record CpuPathTracingProgress(
    int Pass,
    int TilesCompleted,
    int TilesPerPass,
    long SamplesProcessed,
    double ElapsedSeconds,
    double SamplesPerSecond);

public sealed record CpuPathTracingResult(
    bool Completed,
    bool Cancelled,
    string? StopReason,
    int Width,
    int Height,
    int SamplesPerPixel,
    CpuPathTracingMode Mode,
    CpuPathTracingRunKind RunKind,
    int ActiveThreads,
    long SamplesProcessed,
    double DurationSeconds,
    double SamplesPerSecond,
    double? Score,
    DateTimeOffset CapturedAtUtc,
    string RendererVersion,
    byte[] GrayscalePreview);

public sealed record CpuPathTracingHistoryEntry(
    DateTimeOffset CapturedAtUtc,
    string ProcessorName,
    int LogicalProcessors,
    CpuPathTracingMode Mode,
    CpuPathTracingRunKind RunKind,
    int Width,
    int Height,
    int SamplesPerPixel,
    int ActiveThreads,
    long SamplesProcessed,
    double DurationSeconds,
    double SamplesPerSecond,
    double? Score,
    string RendererVersion);

/// <summary>Original deterministic monochrome CPU path tracer for reproducible throughput comparisons.</summary>
public static class BenchRenderer
{
    public const int ReferenceWidth = 960;
    public const int ReferenceHeight = 540;
    public const int ReferenceSamplesPerPixel = 1024;
    public const int ReferenceTileSize = 32;
    public const int MinimumSustainedSeconds = 600;
    public const string Version = "MyTali-PathTracer-1.0";
    private const int MaximumBounces = 6;
    private const double ScoreDivisor = 10_000d;
    private static readonly Vector3 CameraOrigin = new(0f, 1.35f, 4.8f);
    private static readonly Vector3 CameraTarget = new(0f, 0.85f, -1.05f);
    private static readonly Vector3 LightPosition = new(-2.8f, 4.6f, 2.6f);
    private static readonly Vector3 LightColor = new(16f, 16f, 16f);
    private static readonly Sphere[] SceneSpheres =
    [
        new(new Vector3(-1.25f, 0.64f, -1.2f), 0.64f, Material.Diffuse(0.55f)),
        new(new Vector3(0.05f, 0.8f, -1.15f), 0.8f, Material.Dielectric(1.5f)),
        new(new Vector3(1.45f, 0.58f, -1.55f), 0.58f, Material.Metal(0.83f, 0.08f)),
        new(new Vector3(0f, 3.9f, -2.2f), 0.65f, Material.Emissive(7.5f))
    ];

    public static void Validate(CpuPathTracingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(options.Mode) || !Enum.IsDefined(options.RunKind))
            throw new ArgumentOutOfRangeException(nameof(options), "O modo de benchmark não é reconhecido.");
        if (options.Width < 1 || options.Height < 1 || (long)options.Width * options.Height > 4_000_000)
            throw new ArgumentOutOfRangeException(nameof(options), "A resolução deve conter entre 1 e 4.000.000 pixels.");
        if (options.SamplesPerPixel is < 1 or > ReferenceSamplesPerPixel)
            throw new ArgumentOutOfRangeException(nameof(options), $"A amostragem aceita de 1 a {ReferenceSamplesPerPixel} amostras por pixel.");
        if (options.TileSize != ReferenceTileSize)
            throw new ArgumentOutOfRangeException(nameof(options), $"O tamanho dos blocos é fixo em {ReferenceTileSize} pixels.");
        if (options.Mode == CpuPathTracingMode.SingleCore && options.WorkerThreads != 1)
            throw new ArgumentException("O modo single-core precisa usar exatamente uma thread.", nameof(options));
        if (options.Mode == CpuPathTracingMode.MultiCore &&
            (options.WorkerThreads is < 1 || options.WorkerThreads > Environment.ProcessorCount))
            throw new ArgumentOutOfRangeException(nameof(options), "A quantidade de threads precisa estar entre 1 e os processadores lógicos disponíveis.");
        if (options.RunKind == CpuPathTracingRunKind.Sustained)
        {
            if (options.SustainedDuration is not TimeSpan duration || duration < TimeSpan.FromSeconds(MinimumSustainedSeconds))
                throw new ArgumentOutOfRangeException(nameof(options), $"O teste sustentado precisa durar pelo menos {MinimumSustainedSeconds / 60} minutos.");
        }
        if (options.RunKind == CpuPathTracingRunKind.SinglePass && options.SustainedDuration is not null)
            throw new ArgumentException("Uma passada única não deve receber duração sustentada.", nameof(options));
    }

    public static IReadOnlyList<RenderTile> BuildCenterOutTiles(int width, int height, int tileSize = ReferenceTileSize)
    {
        if (width < 1 || height < 1) throw new ArgumentOutOfRangeException(nameof(width));
        if (tileSize < 1) throw new ArgumentOutOfRangeException(nameof(tileSize));
        int across = (width + tileSize - 1) / tileSize;
        int down = (height + tileSize - 1) / tileSize;
        double centerX = width / 2d;
        double centerY = height / 2d;
        return Enumerable.Range(0, down)
            .SelectMany(y => Enumerable.Range(0, across).Select(x =>
            {
                int left = x * tileSize;
                int top = y * tileSize;
                int tileWidth = Math.Min(tileSize, width - left);
                int tileHeight = Math.Min(tileSize, height - top);
                double dx = left + tileWidth / 2d - centerX;
                double dy = top + tileHeight / 2d - centerY;
                return new RenderTile(left, top, tileWidth, tileHeight, dx * dx + dy * dy);
            }))
            .OrderBy(tile => tile.DistanceFromCenterSquared)
            .ThenBy(tile => tile.Top)
            .ThenBy(tile => tile.Left)
            .ToArray();
    }

    public static Task<CpuPathTracingResult> RenderAsync(
        CpuPathTracingOptions options,
        IProgress<CpuPathTracingProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Validate(options);
        return Task.Run(() => Render(options, progress, cancellationToken), CancellationToken.None);
    }

    private static CpuPathTracingResult Render(
        CpuPathTracingOptions options,
        IProgress<CpuPathTracingProgress>? progress,
        CancellationToken cancellationToken)
    {
        DateTimeOffset capturedAtUtc = DateTimeOffset.UtcNow;
        Stopwatch stopwatch = Stopwatch.StartNew();
        int activeThreads = options.Mode == CpuPathTracingMode.SingleCore ? 1 : options.WorkerThreads;
        RenderTile[] tiles = BuildCenterOutTiles(options.Width, options.Height, options.TileSize).ToArray();
        var accumulation = new double[checked(options.Width * options.Height)];
        var sampleCounts = new int[accumulation.Length];
        long totalSamples = 0;
        int pass = 0;
        bool cancelled = false;
        bool completed = false;
        string? stopReason = null;
        TimeSpan targetDuration = options.SustainedDuration ?? TimeSpan.Zero;
        int[] durationStopRequested = [0];
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = activeThreads,
            CancellationToken = cancellationToken
        };

        try
        {
            bool keepRunning = true;
            while (keepRunning)
            {
                cancellationToken.ThrowIfCancellationRequested();
                pass++;
                int completedTiles = 0;
                for (int offset = 0; offset < tiles.Length; offset += activeThreads)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (options.RunKind == CpuPathTracingRunKind.Sustained && stopwatch.Elapsed >= targetDuration)
                    {
                        completed = true;
                        keepRunning = false;
                        break;
                    }

                    int batchStart = offset;
                    int batchEnd = Math.Min(tiles.Length, offset + activeThreads);
                    Parallel.For(batchStart, batchEnd, parallelOptions, tileIndex =>
                    {
                        if (Volatile.Read(ref durationStopRequested[0]) != 0) return;
                        bool tileCompleted = RenderTilePixels(tiles[tileIndex], options, accumulation, sampleCounts,
                            pass, stopwatch, targetDuration, durationStopRequested, ref totalSamples, cancellationToken);
                        if (tileCompleted) Interlocked.Increment(ref completedTiles);
                    });

                    progress?.Report(new CpuPathTracingProgress(pass, completedTiles, tiles.Length,
                        Interlocked.Read(ref totalSamples), stopwatch.Elapsed.TotalSeconds,
                        stopwatch.Elapsed.TotalSeconds > 0 ? Interlocked.Read(ref totalSamples) / stopwatch.Elapsed.TotalSeconds : 0));

                    if (Volatile.Read(ref durationStopRequested[0]) != 0)
                    {
                        completed = true;
                        keepRunning = false;
                        break;
                    }
                }

                if (options.RunKind == CpuPathTracingRunKind.SinglePass)
                {
                    completed = keepRunning && completedTiles == tiles.Length;
                    keepRunning = false;
                }
                else if (stopwatch.Elapsed >= targetDuration)
                {
                    completed = true;
                    keepRunning = false;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancelled = true;
            stopReason = "Cancelado pelo usuário.";
        }
        finally
        {
            stopwatch.Stop();
        }

        if (cancellationToken.IsCancellationRequested)
        {
            cancelled = true;
            completed = false;
            stopReason ??= "Cancelado pelo usuário.";
        }
        double elapsedSeconds = Math.Max(stopwatch.Elapsed.TotalSeconds, 0.000001);
        double samplesPerSecond = totalSamples / elapsedSeconds;
        double? score = completed && !cancelled ? ComputeScore(samplesPerSecond) : null;
        return new CpuPathTracingResult(completed, cancelled, stopReason, options.Width, options.Height,
            options.SamplesPerPixel, options.Mode, options.RunKind, activeThreads, totalSamples,
            stopwatch.Elapsed.TotalSeconds, samplesPerSecond, score, capturedAtUtc, Version,
            CreatePreview(accumulation, sampleCounts));
    }

    private static bool RenderTilePixels(
        RenderTile tile,
        CpuPathTracingOptions options,
        double[] accumulation,
        int[] sampleCounts,
        int pass,
        Stopwatch stopwatch,
        TimeSpan targetDuration,
        int[] durationStopRequested,
        ref long totalSamples,
        CancellationToken cancellationToken)
    {
        long localSamples = 0;
        bool completed = true;
        try
        {
            for (int y = tile.Top; y < tile.Top + tile.Height && completed; y++)
            for (int x = tile.Left; x < tile.Left + tile.Width && completed; x++)
            {
                int index = y * options.Width + x;
                for (int sample = 0; sample < options.SamplesPerPixel; sample++)
                {
                    if ((sample & 31) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (options.RunKind == CpuPathTracingRunKind.Sustained && stopwatch.Elapsed >= targetDuration)
                        {
                            Interlocked.Exchange(ref durationStopRequested[0], 1);
                            completed = false;
                            break;
                        }
                    }

                    var random = new PcgRandom(CreateSampleSeed(x, y, sample, pass));
                    double u = (x + random.NextDouble()) / Math.Max(1, options.Width - 1);
                    double v = (options.Height - 1 - y + random.NextDouble()) / Math.Max(1, options.Height - 1);
                    Ray ray = CreateCameraRay(u, v, options.Width / (double)options.Height);
                    Vector3 radiance = TracePath(ray, ref random);
                    double luminance = Math.Clamp(0.2126 * radiance.X + 0.7152 * radiance.Y + 0.0722 * radiance.Z, 0d, 64d);
                    accumulation[index] += luminance;
                    sampleCounts[index]++;
                    localSamples++;
                }
            }
            return completed;
        }
        finally
        {
            Interlocked.Add(ref totalSamples, localSamples);
        }
    }

    private static Ray CreateCameraRay(double u, double v, double aspect)
    {
        Vector3 forward = Vector3.Normalize(CameraTarget - CameraOrigin);
        Vector3 right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        Vector3 up = Vector3.Normalize(Vector3.Cross(right, forward));
        double halfHeight = Math.Tan(Math.PI / 8d);
        double halfWidth = aspect * halfHeight;
        Vector3 direction = forward + right * (float)((2d * u - 1d) * halfWidth)
            + up * (float)((2d * v - 1d) * halfHeight);
        return new Ray(CameraOrigin, Vector3.Normalize(direction));
    }

    private static Vector3 TracePath(Ray ray, ref PcgRandom random)
    {
        Vector3 radiance = Vector3.Zero;
        Vector3 throughput = Vector3.One;
        Ray current = ray;

        for (int bounce = 0; bounce < MaximumBounces; bounce++)
        {
            if (!TryHitScene(current, 0.001f, float.PositiveInfinity, out Hit hit))
            {
                radiance += throughput * Background(current.Direction);
                break;
            }

            if (hit.Material.Kind == MaterialKind.Emissive)
            {
                radiance += throughput * hit.Material.Albedo;
                break;
            }

            if (hit.Material.Kind == MaterialKind.Diffuse)
            {
                radiance += throughput * DirectLight(hit);
                throughput *= hit.Material.Albedo;
                Vector3 scatter = hit.Normal + RandomUnitVector(ref random);
                current = new Ray(hit.Point + hit.Normal * 0.002f, Vector3.Normalize(scatter));
            }
            else if (hit.Material.Kind == MaterialKind.Metal)
            {
                Vector3 reflected = Vector3.Reflect(Vector3.Normalize(current.Direction), hit.Normal);
                Vector3 scattered = reflected + RandomInUnitSphere(ref random) * hit.Material.Fuzz;
                if (Vector3.Dot(scattered, hit.Normal) <= 0f) break;
                throughput *= hit.Material.Albedo;
                current = new Ray(hit.Point + hit.Normal * 0.002f, Vector3.Normalize(scattered));
            }
            else
            {
                float refractionRatio = hit.FrontFace ? 1f / hit.Material.RefractionIndex : hit.Material.RefractionIndex;
                Vector3 unitDirection = Vector3.Normalize(current.Direction);
                float cosine = Math.Min(Vector3.Dot(-unitDirection, hit.Normal), 1f);
                float sine = MathF.Sqrt(Math.Max(0f, 1f - cosine * cosine));
                bool totalInternalReflection = refractionRatio * sine > 1f;
                Vector3 direction = totalInternalReflection || Reflectance(cosine, refractionRatio) > random.NextSingle()
                    ? Vector3.Reflect(unitDirection, hit.Normal)
                    : Refract(unitDirection, hit.Normal, refractionRatio);
                current = new Ray(hit.Point + direction * 0.002f, direction);
            }

            if (bounce >= 3)
            {
                float survival = Math.Clamp(Math.Max(throughput.X, Math.Max(throughput.Y, throughput.Z)), 0.12f, 0.95f);
                if (random.NextSingle() > survival) break;
                throughput /= survival;
            }
        }
        return Vector3.Max(radiance, Vector3.Zero);
    }

    private static Vector3 DirectLight(Hit hit)
    {
        Vector3 toLight = LightPosition - hit.Point;
        float distanceSquared = toLight.LengthSquared();
        float distance = MathF.Sqrt(distanceSquared);
        Vector3 lightDirection = toLight / distance;
        float cosine = Math.Max(0f, Vector3.Dot(hit.Normal, lightDirection));
        if (cosine <= 0f || TryHitScene(new Ray(hit.Point + hit.Normal * 0.002f, lightDirection), 0.001f, distance - 0.01f, out _))
            return Vector3.Zero;
        float falloff = cosine * (float)(1d / (Math.PI * Math.Max(distanceSquared, 0.01f)));
        return hit.Material.Albedo * LightColor * falloff;
    }

    private static bool TryHitScene(Ray ray, float tMin, float tMax, out Hit closest)
    {
        closest = default;
        bool found = false;
        float nearest = tMax;
        foreach (Sphere sphere in SceneSpheres)
        {
            Vector3 offset = ray.Origin - sphere.Center;
            float a = ray.Direction.LengthSquared();
            float halfB = Vector3.Dot(offset, ray.Direction);
            float c = offset.LengthSquared() - sphere.Radius * sphere.Radius;
            float discriminant = halfB * halfB - a * c;
            if (discriminant < 0f) continue;
            float root = (-halfB - MathF.Sqrt(discriminant)) / a;
            if (root < tMin || root > nearest)
            {
                root = (-halfB + MathF.Sqrt(discriminant)) / a;
                if (root < tMin || root > nearest) continue;
            }
            nearest = root;
            Vector3 point = ray.At(root);
            Vector3 outwardNormal = (point - sphere.Center) / sphere.Radius;
            bool frontFace = Vector3.Dot(ray.Direction, outwardNormal) < 0f;
            closest = new Hit(point, frontFace ? outwardNormal : -outwardNormal, sphere.Material, frontFace);
            found = true;
        }

        if (Math.Abs(ray.Direction.Y) > 1e-6f)
        {
            float t = -ray.Origin.Y / ray.Direction.Y;
            if (t >= tMin && t < nearest)
            {
                Vector3 point = ray.At(t);
                float checker = (MathF.Floor(point.X * 1.25f) + MathF.Floor(point.Z * 1.25f)) % 2f;
                float albedo = checker == 0f ? 0.62f : 0.38f;
                closest = new Hit(point, Vector3.UnitY, Material.Diffuse(albedo), ray.Direction.Y < 0f);
                found = true;
            }
        }
        return found;
    }

    private static Vector3 Background(Vector3 direction)
    {
        float t = Math.Clamp(0.5f * (direction.Y + 1f), 0f, 1f);
        return Vector3.Lerp(new Vector3(0.025f), new Vector3(0.58f), t);
    }

    private static Vector3 Refract(Vector3 direction, Vector3 normal, float ratio)
    {
        float cosine = Math.Min(Vector3.Dot(-direction, normal), 1f);
        Vector3 perpendicular = ratio * (direction + cosine * normal);
        Vector3 parallel = -MathF.Sqrt(Math.Max(0f, 1f - perpendicular.LengthSquared())) * normal;
        return Vector3.Normalize(perpendicular + parallel);
    }

    private static float Reflectance(float cosine, float refractionRatio)
    {
        float r0 = (1f - refractionRatio) / (1f + refractionRatio);
        r0 *= r0;
        return r0 + (1f - r0) * MathF.Pow(1f - cosine, 5f);
    }

    private static Vector3 RandomInUnitSphere(ref PcgRandom random)
    {
        for (int attempt = 0; attempt < 16; attempt++)
        {
            Vector3 point = new(random.NextSingle() * 2f - 1f, random.NextSingle() * 2f - 1f, random.NextSingle() * 2f - 1f);
            if (point.LengthSquared() < 1f) return point;
        }
        return Vector3.Zero;
    }

    private static Vector3 RandomUnitVector(ref PcgRandom random)
    {
        Vector3 point = RandomInUnitSphere(ref random);
        return point.LengthSquared() < 1e-8f ? Vector3.UnitY : Vector3.Normalize(point);
    }

    private static byte[] CreatePreview(double[] accumulation, int[] sampleCounts)
    {
        var preview = new byte[accumulation.Length];
        for (int index = 0; index < preview.Length; index++)
        {
            if (sampleCounts[index] == 0) continue;
            double average = Math.Max(0d, accumulation[index] / sampleCounts[index]);
            double toneMapped = 1d - Math.Exp(-average * 0.8d);
            preview[index] = (byte)Math.Clamp((int)Math.Round(Math.Sqrt(toneMapped) * 255d), 0, 255);
        }
        return preview;
    }

    private static ulong CreateSampleSeed(int x, int y, int sample, int pass)
    {
        ulong seed = 0x9E3779B97F4A7C15UL;
        seed ^= (ulong)(uint)x * 0xBF58476D1CE4E5B9UL;
        seed ^= (ulong)(uint)y * 0x94D049BB133111EBUL;
        seed ^= (ulong)(uint)sample * 0xD6E8FEB86659FD93UL;
        seed ^= (ulong)(uint)pass * 0xA0761D6478BD642FUL;
        return Mix(seed);
    }

    private static ulong Mix(ulong value)
    {
        value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
        value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
        return value ^ (value >> 31);
    }

    public static double ComputeScore(double samplesPerSecond)
    {
        if (!double.IsFinite(samplesPerSecond) || samplesPerSecond < 0)
            throw new ArgumentOutOfRangeException(nameof(samplesPerSecond));
        return samplesPerSecond / ScoreDivisor;
    }

    private enum MaterialKind { Diffuse, Metal, Dielectric, Emissive }
    private readonly record struct Material(MaterialKind Kind, Vector3 Albedo, float Fuzz, float RefractionIndex)
    {
        public static Material Diffuse(float albedo) => new(MaterialKind.Diffuse, new Vector3(albedo), 0f, 1f);
        public static Material Metal(float albedo, float fuzz) => new(MaterialKind.Metal, new Vector3(albedo), fuzz, 1f);
        public static Material Dielectric(float index) => new(MaterialKind.Dielectric, Vector3.One, 0f, index);
        public static Material Emissive(float radiance) => new(MaterialKind.Emissive, new Vector3(radiance), 0f, 1f);
    }

    private readonly record struct Sphere(Vector3 Center, float Radius, Material Material);
    private readonly record struct Ray(Vector3 Origin, Vector3 Direction) { public Vector3 At(float t) => Origin + t * Direction; }
    private readonly record struct Hit(Vector3 Point, Vector3 Normal, Material Material, bool FrontFace);
}

public readonly record struct RenderTile(int Left, int Top, int Width, int Height, double DistanceFromCenterSquared);

/// <summary>Local bounded history for the original CPU path tracer; it contains no personal paths or process names.</summary>
public static class CpuPathTracingHistoryStore
{
    private const int MaximumEntries = 100;

    public static string GetHistoryFilePath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProjectThalita", "cpu-pathtracer-history.json");

    public static bool TryLoad(out IReadOnlyList<CpuPathTracingHistoryEntry> history, out string? error, string? path = null)
    {
        string target = path ?? GetHistoryFilePath();
        if (!File.Exists(target))
        {
            history = Array.Empty<CpuPathTracingHistoryEntry>();
            error = null;
            return true;
        }
        try
        {
            history = JsonSerializer.Deserialize<List<CpuPathTracingHistoryEntry>>(File.ReadAllText(target)) ?? [];
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            history = Array.Empty<CpuPathTracingHistoryEntry>();
            error = $"O histórico anterior foi preservado e não pôde ser lido ({ex.GetType().Name}).";
            return false;
        }
    }

    public static bool TryAppend(CpuPathTracingHistoryEntry entry, out string? error, string? path = null)
    {
        string target = path ?? GetHistoryFilePath();
        if (!TryLoad(out IReadOnlyList<CpuPathTracingHistoryEntry> oldEntries, out error, target)) return false;
        string? directory = Path.GetDirectoryName(Path.GetFullPath(target));
        string temporary = target + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            if (directory is not null) Directory.CreateDirectory(directory);
            var entries = oldEntries.Append(entry).TakeLast(MaximumEntries).ToArray();
            File.WriteAllText(temporary, JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, target, overwrite: true);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
            error = $"A medição foi concluída, mas não pôde ser salva ({ex.GetType().Name}).";
            return false;
        }
    }
}

internal struct PcgRandom
{
    private ulong _state;
    private readonly ulong _increment;

    public PcgRandom(ulong seed)
    {
        _state = 0;
        _increment = 0xDA3E39CB94B95BDBUL;
        NextUInt();
        _state += seed;
        NextUInt();
    }

    public uint NextUInt()
    {
        ulong old = _state;
        _state = old * 6364136223846793005UL + _increment;
        uint shifted = (uint)(((old >> 18) ^ old) >> 27);
        int rotation = (int)(old >> 59);
        return (shifted >> rotation) | (shifted << ((-rotation) & 31));
    }

    public float NextSingle() => (NextUInt() + 0.5f) / 4294967296f;
    public double NextDouble() => (NextUInt() + 0.5d) / 4294967296d;
}
