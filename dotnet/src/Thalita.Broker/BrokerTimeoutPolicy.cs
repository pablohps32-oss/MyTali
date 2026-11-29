namespace Thalita.Broker;

/// <summary>Finite waits that keep missing UI responses or a stalled helper from blocking forever.</summary>
public static class BrokerTimeoutPolicy
{
    public static TimeSpan ConfirmationPrompt { get; } = TimeSpan.FromSeconds(60);

    public static TimeSpan ResponseFor(BrokerCommandType command) => command switch
    {
        // DISM /CheckHealth and SFC /verifyonly can take up to 12 minutes together.
        BrokerCommandType.VerifySystemHealth => TimeSpan.FromMinutes(12),
        BrokerCommandType.PurgeQuarantineSelection or BrokerCommandType.PurgeQuarantineAll or BrokerCommandType.QuarantineSafePaths => TimeSpan.FromMinutes(15),
        BrokerCommandType.PurgeQuarantine => TimeSpan.FromMinutes(5),
        BrokerCommandType.ExportDriversPnputil => TimeSpan.FromMinutes(30),
        BrokerCommandType.RepairSystemHealth => TimeSpan.FromHours(2),
        _ => TimeSpan.FromMinutes(4)
    };
}
