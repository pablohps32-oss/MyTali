using System.Text;
using System.Text.Json;
using Thalita.Broker;
using Xunit;

namespace Thalita.Tests;

public sealed class BrokerRequestProtocolTests
{
    private const string RequiredFields = "\"TargetId\":null,\"SessionId\":null,\"SimulationOnly\":true";

    [Fact]
    public void AcceptsOnlyKnownTypedBrokerRequest()
    {
        var request = BrokerRequestProtocol.Deserialize(Encoding.UTF8.GetBytes("{\"Command\":0," + RequiredFields + "}"));

        Assert.Equal(BrokerCommandType.PingStatus, request.Command);
        Assert.True(request.SimulationOnly);
    }

    [Theory]
    [InlineData("{\"Command\":999,\"TargetId\":null,\"SessionId\":null,\"SimulationOnly\":true}")]
    [InlineData("{\"Command\":\"PingStatus\",\"TargetId\":null,\"SessionId\":null,\"SimulationOnly\":true}")]
    [InlineData("{\"Command\":0,\"Command\":0,\"TargetId\":null,\"SessionId\":null,\"SimulationOnly\":true}")]
    [InlineData("{\"Command\":0,\"TargetId\":false,\"SessionId\":null,\"SimulationOnly\":true}")]
    [InlineData("{\"Command\":0,\"TargetId\":null,\"SessionId\":null,\"SimulationOnly\":1}")]
    [InlineData("{\"Command\":0,\"TargetId\":null,\"SessionId\":null,\"SimulationOnly\":true,\"Unknown\":1}")]
    [InlineData("{\"Command\":0,\"TargetId\":\"\\u0001\",\"SessionId\":null,\"SimulationOnly\":true}")]
    [InlineData("{\"Command\":0,\"TargetId\":null,\"SessionId\":null,\"SimulationOnly\":true,,}")]
    public void RejectsMalformedAmbiguousOrUnexpectedJson(string json)
    {
        Assert.Throws<InvalidDataException>(() => BrokerRequestProtocol.Deserialize(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void SerializerRoundTripPreservesTheCurrentContract()
    {
        var original = new BrokerRequest(
            BrokerCommandType.PingStatus,
            "catalog",
            "session-1",
            SimulationOnly: true,
            Profile: "Essencial",
            OperationId: null,
            StartupServiceStartMode: null,
            ScheduledTaskEnabled: null);

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(original);
        BrokerRequest parsed = BrokerRequestProtocol.Deserialize(payload);

        Assert.Equal(original, parsed);
    }
}
