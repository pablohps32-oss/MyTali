using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Thalita.Broker;
using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class BrokerPipeFuzzIntegrationTests
{
    private const int DeterministicSeed = 0x54414C49;

    [Fact]
    [Trait("Category", "Integration")]
    public async Task DeterministicMalformedAndHighRateFramesAreBoundedOnRealNamedPipes()
    {
        if (!OperatingSystem.IsWindows()) return;

        var random = new Random(DeterministicSeed);
        byte[] randomInvalidJson = new byte[96];
        random.NextBytes(randomInvalidJson);

        byte[][] malformedPayloads =
        [
            randomInvalidJson,
            Encoding.UTF8.GetBytes("{\"Command\":999,\"TargetId\":null,\"SessionId\":null,\"SimulationOnly\":true}"),
            Encoding.UTF8.GetBytes("{\"Command\":0,\"Command\":0,\"TargetId\":null,\"SessionId\":null,\"SimulationOnly\":true}"),
            Encoding.UTF8.GetBytes("{\"Command\":0,\"TargetId\":\"\\u0001\",\"SessionId\":null,\"SimulationOnly\":true}"),
            Encoding.UTF8.GetBytes("{\"Command\":\"wrong-type\",\"TargetId\":null,\"SessionId\":null,\"SimulationOnly\":true}")
        ];

        foreach (byte[] malformed in malformedPayloads)
            Assert.False(await SendFrameToRealPipeAsync(malformed));

        Assert.False(await SendOversizedHeaderToRealPipeAsync(BrokerPipeProtocol.MaximumRequestFrameBytes + 1));
        Assert.False(await SendTruncatedFrameToRealPipeAsync());

        // Repeated benign pings exercise framing/validation only. The test harness never calls dispatch.
        int accepted = await SendHighRatePingsToRealPipeAsync(256);
        Assert.Equal(256, accepted);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task PartialPrefixTimesOutWithoutDispatchingARequest()
    {
        if (!OperatingSystem.IsWindows()) return;

        string pipeName = UniquePipeName();
        using var server = NewServer(pipeName);
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        Task serverTask = server.WaitForConnectionAsync(TestContext.Current.CancellationToken);
        await client.ConnectAsync(5000, TestContext.Current.CancellationToken);
        await serverTask;

        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, TestContext.Current.CancellationToken);
        Task<byte[]?> pendingRead = BrokerPipeProtocol.ReadFrameAsync(
            server, BrokerPipeProtocol.MaximumRequestFrameBytes, linked.Token);
        await client.WriteAsync(new byte[] { 0x08, 0x00 }, TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pendingRead);
    }

    private static async Task<bool> SendFrameToRealPipeAsync(byte[] payload)
    {
        string pipeName = UniquePipeName();
        using var server = NewServer(pipeName);
        Task<bool> parseTask = ParseOneFrameAsync(server);
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000, TestContext.Current.CancellationToken);
        await BrokerPipeProtocol.WriteFrameAsync(client, payload, BrokerPipeProtocol.MaximumRequestFrameBytes,
            TestContext.Current.CancellationToken);
        return await parseTask;
    }

    private static async Task<bool> SendOversizedHeaderToRealPipeAsync(int length)
    {
        string pipeName = UniquePipeName();
        using var server = NewServer(pipeName);
        Task<bool> parseTask = ParseOneFrameAsync(server);
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000, TestContext.Current.CancellationToken);
        byte[] prefix = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, length);
        await client.WriteAsync(prefix, TestContext.Current.CancellationToken);
        await client.FlushAsync(TestContext.Current.CancellationToken);
        return await parseTask;
    }

    private static async Task<bool> SendTruncatedFrameToRealPipeAsync()
    {
        string pipeName = UniquePipeName();
        using var server = NewServer(pipeName);
        Task<bool> parseTask = ParseOneFrameAsync(server);
        var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000, TestContext.Current.CancellationToken);
        byte[] prefix = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, 200);
        await client.WriteAsync(prefix, TestContext.Current.CancellationToken);
        await client.WriteAsync(Encoding.UTF8.GetBytes("{\"Command\":0"), TestContext.Current.CancellationToken);
        await client.FlushAsync(TestContext.Current.CancellationToken);
        client.Dispose();
        return await parseTask;
    }

    private static async Task<int> SendHighRatePingsToRealPipeAsync(int count)
    {
        string pipeName = UniquePipeName();
        using var server = NewServer(pipeName);
        Task<int> parseTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync(TestContext.Current.CancellationToken);
            int accepted = 0;
            for (int i = 0; i < count; i++)
            {
                byte[]? payload = await BrokerPipeProtocol.ReadFrameAsync(server, BrokerPipeProtocol.MaximumRequestFrameBytes,
                    TestContext.Current.CancellationToken);
                if (payload is null) break;
                try
                {
                    BrokerRequest request = BrokerRequestProtocol.Deserialize(payload);
                    if (request.Command == BrokerCommandType.PingStatus) accepted++;
                }
                catch (InvalidDataException) { }
            }
            return accepted;
        });

        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000, TestContext.Current.CancellationToken);
        byte[] ping = JsonSerializer.SerializeToUtf8Bytes(
            new BrokerRequest(BrokerCommandType.PingStatus, null, null, SimulationOnly: true));
        for (int i = 0; i < count; i++)
            await BrokerPipeProtocol.WriteFrameAsync(client, ping, BrokerPipeProtocol.MaximumRequestFrameBytes,
                TestContext.Current.CancellationToken);
        return await parseTask;
    }

    private static async Task<bool> ParseOneFrameAsync(NamedPipeServerStream server)
    {
        try
        {
            await server.WaitForConnectionAsync(TestContext.Current.CancellationToken);
            byte[]? payload = await BrokerPipeProtocol.ReadFrameAsync(server, BrokerPipeProtocol.MaximumRequestFrameBytes,
                TestContext.Current.CancellationToken);
            if (payload is null) return false;
            BrokerRequest request = BrokerRequestProtocol.Deserialize(payload);
            // This harness proves framing/validation only; it never dispatches even a valid ping.
            return request.Command == BrokerCommandType.PingStatus;
        }
        catch (InvalidDataException) { return false; }
    }

    private static NamedPipeServerStream NewServer(string pipeName) => new(
        pipeName,
        PipeDirection.InOut,
        BrokerPipeProtocol.MaximumConcurrentConnections,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous);

    private static string UniquePipeName() => $"MyTali-IpcFuzz-{Guid.NewGuid():N}";
}
