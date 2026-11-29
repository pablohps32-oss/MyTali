using System.Management;
using Thalita.Broker;
using Thalita.Core;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class RestorePointPolicyTests
{
    [Fact]
    public void RestorePointWmiDeadlinesAreFiniteAndBounded()
    {
        Assert.True(RestorePointTimeoutPolicy.Query > TimeSpan.Zero);
        Assert.True(RestorePointTimeoutPolicy.Create >= RestorePointTimeoutPolicy.Query);
        Assert.True(RestorePointTimeoutPolicy.Create < TimeSpan.FromMinutes(2));
        Assert.NotEqual(ManagementOptions.InfiniteTimeout, RestorePointTimeoutPolicy.Query);
        Assert.NotEqual(ManagementOptions.InfiniteTimeout, RestorePointTimeoutPolicy.Create);
    }

    [Fact]
    public void BrokerPromptAndResponseDeadlinesAreFiniteAndLongTasksHaveMoreTime()
    {
        Assert.True(BrokerTimeoutPolicy.ConfirmationPrompt > TimeSpan.Zero);
        Assert.True(BrokerTimeoutPolicy.ConfirmationPrompt <= TimeSpan.FromMinutes(2));
        Assert.True(BrokerTimeoutPolicy.ResponseFor(BrokerCommandType.ApplyCatalogItem) > TimeSpan.Zero);
        Assert.True(BrokerTimeoutPolicy.ResponseFor(BrokerCommandType.QuarantineSafePaths) >
            BrokerTimeoutPolicy.ResponseFor(BrokerCommandType.ApplyCatalogItem));
        Assert.True(BrokerTimeoutPolicy.ResponseFor(BrokerCommandType.VerifySystemHealth) >
            BrokerTimeoutPolicy.ResponseFor(BrokerCommandType.ApplyCatalogItem));
        Assert.Equal(TimeSpan.FromMinutes(12), BrokerTimeoutPolicy.ResponseFor(BrokerCommandType.VerifySystemHealth));
        Assert.True(BrokerTimeoutPolicy.ResponseFor(BrokerCommandType.RepairSystemHealth) >
            BrokerTimeoutPolicy.ResponseFor(BrokerCommandType.QuarantineSafePaths));
        Assert.True(BrokerTimeoutPolicy.ResponseFor(BrokerCommandType.ApplyCatalogItem) < TimeSpan.FromMinutes(10));
    }

    [Theory]
    [InlineData(0, UsbSelectiveSuspendAction.AlreadyDisabled)]
    [InlineData(1, UsbSelectiveSuspendAction.Apply)]
    [InlineData(-1, UsbSelectiveSuspendAction.Unknown)]
    [InlineData(2, UsbSelectiveSuspendAction.Unknown)]
    public void UsbSelectiveSuspendPolicyDoesNotMutateWhenStateIsUnknownOrAlreadyDisabled(
        int acIndex, UsbSelectiveSuspendAction expected)
    {
        Assert.Equal(expected, UsbSelectiveSuspendPolicy.GetAction(acIndex));
    }

    [Fact]
    public void AcceptedFallbackIsRememberedForTheBrokerSession()
    {
        var consent = new OneTimeRestorePointFallbackConsent();
        int promptCount = 0;

        Assert.True(consent.TryConfirm(() => { promptCount++; return true; }));
        Assert.True(consent.TryConfirm(() => { promptCount++; return false; }));

        Assert.Equal(1, promptCount);
    }

    [Fact]
    public void RejectedFallbackIsRememberedForTheBrokerSession()
    {
        var consent = new OneTimeRestorePointFallbackConsent();
        int promptCount = 0;

        Assert.False(consent.TryConfirm(() => { promptCount++; return false; }));
        Assert.False(consent.TryConfirm(() => { promptCount++; return true; }));

        Assert.Equal(1, promptCount);
    }

    [Fact]
    public void EveryCatalogItemHasAConcreteBrokerRoute()
    {
        foreach (CatalogItem item in CatalogRepository.Items)
        {
            bool operationImplemented = BrokerDispatcher.IsCatalogOperationImplemented(item.Id);
            if (NetworkMutationPolicy.IsCatalogMutationBlocked(item.Id))
                Assert.False(operationImplemented, $"{item.Id} must remain disabled by network policy.");
            else
                Assert.True(operationImplemented, $"{item.Id} has no concrete Broker route.");
        }

        Assert.False(BrokerDispatcher.IsCatalogOperationImplemented("UNKNOWN-99"));
    }

    [Fact]
    public void EveryMutableCatalogRouteCanBeExplicitlyAuthorizedWithoutRestorePoint()
    {
        foreach (CatalogItem item in CatalogRepository.Items)
        {
            string? fallback = SystemRestorePointPolicy.DescribeJournalOnlyFallback(BrokerCommandType.ApplyCatalogItem, item.Id);
            if (item.Id.Equals("NET-04", StringComparison.OrdinalIgnoreCase) ||
                NetworkMutationPolicy.IsCatalogMutationBlocked(item.Id))
            {
                Assert.Null(fallback);
                Assert.False(SystemRestorePointPolicy.CatalogItemRequiresRestorePoint(item.Id));
            }
            else
                Assert.NotNull(fallback);
        }

        Assert.Null(SystemRestorePointPolicy.DescribeJournalOnlyFallback(BrokerCommandType.ApplyCatalogItem, "UNKNOWN-99"));
    }

    [Theory]
    [InlineData(BrokerCommandType.ManageStartupService)]
    [InlineData(BrokerCommandType.ManageScheduledTask)]
    [InlineData(BrokerCommandType.ApplyLegacyRepair)]
    [InlineData(BrokerCommandType.RepairSystemHealth)]
    public void ValidatedWindowsCommandsCanUseTheOneTimeFallback(BrokerCommandType command) =>
        Assert.False(string.IsNullOrWhiteSpace(SystemRestorePointPolicy.DescribeJournalOnlyFallback(command, null)));

    [Theory]
    [InlineData(BrokerCommandType.VerifySystemHealth)]
    [InlineData(BrokerCommandType.PurgeQuarantine)]
    [InlineData(BrokerCommandType.PurgeQuarantineAll)]
    public void ReadOnlyAndFilePurgeCommandsDoNotUseSystemRestoreFallback(BrokerCommandType command) =>
        Assert.Null(SystemRestorePointPolicy.DescribeJournalOnlyFallback(command, null));

    [Theory]
    [InlineData("reg")]
    [InlineData("fsutil-trim")]
    [InlineData("service-startup")]
    [InlineData("scheduled-task-startup")]
    [InlineData("scheduled-task")]
    [InlineData("net-rsc")]
    [InlineData("net-rss")]
    [InlineData("net-advanced-property")]
    [InlineData("tcp-autotuning")]
    [InlineData("power-plan")]
    [InlineData("usb-selective")]
    [InlineData("accessibility-hotkeys")]
    public void ReversingWindowsChangesRequiresRestorePoint(string kind) =>
        Assert.True(SystemRestorePointPolicy.JournalKindRequiresRestorePoint(kind));

    [Theory]
    [InlineData("quarantine")]
    [InlineData("file-purge")]
    [InlineData("")]
    public void FileOperationsDoNotClaimSystemRestoreProtection(string kind) =>
        Assert.False(SystemRestorePointPolicy.JournalKindRequiresRestorePoint(kind));

    [Fact]
    public void OnlyNetworkMtuAuditIsExcludedFromCatalogRestorePointGate()
    {
        Assert.False(SystemRestorePointPolicy.CatalogItemRequiresRestorePoint("NET-04"));
        Assert.True(SystemRestorePointPolicy.CatalogItemRequiresRestorePoint("USB-01"));
        Assert.True(SystemRestorePointPolicy.CatalogItemRequiresRestorePoint("ESS-01"));
    }
}
