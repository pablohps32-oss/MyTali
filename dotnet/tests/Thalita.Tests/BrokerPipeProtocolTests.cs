using System.Buffers.Binary;
using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class BrokerPipeProtocolTests
{
    [Fact]
    public async Task FrameUsesFourByteLittleEndianLengthAndRoundTrips()
    {
        byte[] payload = [0x7B, 0x22, 0x7D];
        using var stream = new MemoryStream();

        await BrokerPipeProtocol.WriteFrameAsync(stream, payload, BrokerPipeProtocol.MaximumRequestFrameBytes,
            TestContext.Current.CancellationToken);

        Assert.Equal(7, stream.Length);
        Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(stream.GetBuffer()));
        stream.Position = 0;
        Assert.Equal(payload, await BrokerPipeProtocol.ReadFrameAsync(stream, BrokerPipeProtocol.MaximumRequestFrameBytes,
            TestContext.Current.CancellationToken));
        Assert.Null(await BrokerPipeProtocol.ReadFrameAsync(stream, BrokerPipeProtocol.MaximumRequestFrameBytes,
            TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65537)]
    public async Task ReaderRejectsZeroNegativeAndOversizedFrameLengths(int length)
    {
        using var stream = new MemoryStream();
        byte[] prefix = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, length);
        await stream.WriteAsync(prefix, TestContext.Current.CancellationToken);
        stream.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            BrokerPipeProtocol.ReadFrameAsync(stream, BrokerPipeProtocol.MaximumRequestFrameBytes,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReaderRejectsTruncatedLengthPrefixAndBody()
    {
        using var prefixStream = new MemoryStream([0x02, 0x00]);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            BrokerPipeProtocol.ReadFrameAsync(prefixStream, BrokerPipeProtocol.MaximumRequestFrameBytes,
                TestContext.Current.CancellationToken));

        using var bodyStream = new MemoryStream([0x05, 0x00, 0x00, 0x00, 0x7B]);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            BrokerPipeProtocol.ReadFrameAsync(bodyStream, BrokerPipeProtocol.MaximumRequestFrameBytes,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WriterRejectsPayloadLargerThanConfiguredLimit()
    {
        using var stream = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            BrokerPipeProtocol.WriteFrameAsync(stream, new byte[BrokerPipeProtocol.MaximumRequestFrameBytes + 1],
                BrokerPipeProtocol.MaximumRequestFrameBytes,
                TestContext.Current.CancellationToken));
        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public void SimultaneousBrokerConnectionLimitIsOne()
    {
        Assert.Equal(1, BrokerPipeProtocol.MaximumConcurrentConnections);
    }
}
