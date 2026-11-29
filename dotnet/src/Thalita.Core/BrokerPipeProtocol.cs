using System.Buffers.Binary;

namespace Thalita.Core;

/// <summary>Length-prefixed, bounded framing shared by the UI and the privileged Broker.</summary>
public static class BrokerPipeProtocol
{
    public const int MaximumRequestFrameBytes = 64 * 1024;
    public const int MaximumResponseFrameBytes = 1024 * 1024;
    public const int MaximumConcurrentConnections = 1;
    private const int LengthPrefixBytes = sizeof(int);

    /// <summary>
    /// Reads exactly one little-endian length-prefixed frame. A clean EOF before any
    /// prefix byte returns null; a truncated prefix or body is rejected.
    /// </summary>
    public static async Task<byte[]?> ReadFrameAsync(
        Stream stream,
        int maximumFrameBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ValidateMaximum(maximumFrameBytes);

        byte[] prefix = new byte[LengthPrefixBytes];
        int firstRead = await ReadWithCancellationAsync(stream, prefix.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
        if (firstRead == 0) return null;

        await ReadExactlyAsync(stream, prefix.AsMemory(1), "prefix", cancellationToken).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (length <= 0 || length > maximumFrameBytes)
            throw new InvalidDataException($"Tamanho de quadro inválido: {length} bytes (máximo {maximumFrameBytes}).");

        byte[] payload = GC.AllocateUninitializedArray<byte>(length);
        await ReadExactlyAsync(stream, payload, "conteúdo", cancellationToken).ConfigureAwait(false);
        return payload;
    }

    public static async Task WriteFrameAsync(
        Stream stream,
        ReadOnlyMemory<byte> payload,
        int maximumFrameBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ValidateMaximum(maximumFrameBytes);
        if (payload.Length <= 0 || payload.Length > maximumFrameBytes)
            throw new InvalidDataException($"Tamanho de quadro inválido: {payload.Length} bytes (máximo {maximumFrameBytes}).");

        byte[] prefix = new byte[LengthPrefixBytes];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, payload.Length);
        await stream.WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ReadExactlyAsync(
        Stream stream,
        Memory<byte> destination,
        string part,
        CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < destination.Length)
        {
            int read = await ReadWithCancellationAsync(stream, destination[offset..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
                throw new InvalidDataException($"Quadro IPC truncado durante a leitura do {part}.");
            offset += read;
        }
    }

    private static async ValueTask<int> ReadWithCancellationAsync(
        Stream stream,
        Memory<byte> buffer,
        CancellationToken cancellationToken)
    {
        Task<int> readTask = stream.ReadAsync(buffer, cancellationToken).AsTask();
        try
        {
            return cancellationToken.CanBeCanceled
                ? await readTask.WaitAsync(cancellationToken).ConfigureAwait(false)
                : await readTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _ = ObserveAbandonedReadAsync(readTask);
            throw;
        }
    }

    private static async Task ObserveAbandonedReadAsync(Task<int> readTask)
    {
        try { _ = await readTask.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    private static void ValidateMaximum(int maximumFrameBytes)
    {
        if (maximumFrameBytes is <= 0 or > MaximumResponseFrameBytes)
            throw new ArgumentOutOfRangeException(nameof(maximumFrameBytes));
    }
}
