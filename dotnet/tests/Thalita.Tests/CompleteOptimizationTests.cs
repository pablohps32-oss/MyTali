using Thalita.Core;
using Thalita.Broker;
using Thalita.SecurityCore;
using Xunit;
using System.Text;
using System.Text.Json;

namespace Thalita.Tests;

public sealed class CompleteOptimizationTests
{
    [Fact]
    public void EveryCatalogDefinitionMatchesThe89ItemsFromTheOriginalPublishedApplication()
    {
        using var expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "OriginalCatalog.json")));
        var actual = CatalogRepository.AllItems.ToDictionary(item => item.Id);
        Assert.Equal(89, actual.Count);
        Assert.Equal(89, expected.RootElement.GetArrayLength());
        foreach (var item in expected.RootElement.EnumerateArray())
        {
            string id = item.GetProperty("Id").GetString()!;
            Assert.True(actual.ContainsKey(id), id);
            using var current = JsonDocument.Parse(JsonSerializer.Serialize(actual[id]));
            Assert.Equal(item.EnumerateObject().Count(), current.RootElement.EnumerateObject().Count());
            foreach (var field in item.EnumerateObject())
            {
                var value = current.RootElement.GetProperty(field.Name);
                Assert.Equal(field.Value.ValueKind, value.ValueKind);
                Assert.Equal(field.Value.ValueKind == JsonValueKind.String ? field.Value.GetString() : field.Value.GetRawText(),
                    value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText());
            }
        }
    }

    [Fact]
    public void TypedSelectionSurvivesIpcAndRejectsMalformedCollections()
    {
        var request = new BrokerRequest(BrokerCommandType.PrepareOptimization, null, null, true, SelectedCatalogIds: new[] { "ESS-01", "EXM-A2-AMD-FRT" });
        var parsed = BrokerRequestProtocol.Deserialize(JsonSerializer.SerializeToUtf8Bytes(request));
        Assert.Equal(request.SelectedCatalogIds, parsed.SelectedCatalogIds);
        var invalid = JsonSerializer.Serialize(request).Replace("[\"ESS-01\",\"EXM-A2-AMD-FRT\"]", "42");
        Assert.Throws<InvalidDataException>(() => BrokerRequestProtocol.Deserialize(Encoding.UTF8.GetBytes(invalid)));
    }

    [Fact]
    public async Task FailureStopsBeforeTheNextAdjustmentAndReplayCannotApplyAgain()
    {
        var run = new ApprovedOptimization(new[] { "first", "second", "third" });
        var calls = new List<string>();
        Task<OptimizationOutcome> Execute(string id) { calls.Add(id); return Task.FromResult(new OptimizationOutcome(id, id != "second", "result")); }
        Assert.True((await run.ExecuteNextAsync(0, Execute))!.Success);
        await Assert.ThrowsAsync<InvalidOperationException>(() => run.ExecuteNextAsync(0, Execute));
        Assert.False((await run.ExecuteNextAsync(1, Execute))!.Success);
        Assert.Null(await run.ExecuteNextAsync(2, Execute));
        Assert.Equal(new[] { "first", "second" }, calls);
        Assert.Equal(OptimizationRunState.Failed, run.State);
    }

    [Fact]
    public async Task StopDuringAnAdjustmentFinishesItAndPreventsTheFollowingOne()
    {
        var run = new ApprovedOptimization(new[] { "first", "second" });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        async Task<OptimizationOutcome> Execute(string id) { calls++; started.SetResult(); await finish.Task; return new(id, true, "done"); }
        Task<OptimizationOutcome?> pending = run.ExecuteNextAsync(0, Execute);
        await started.Task;
        run.RequestStop();
        Assert.False(pending.IsCompleted);
        finish.SetResult();
        Assert.True((await pending)!.Success);
        Assert.Equal(OptimizationRunState.Stopped, run.State);
        Assert.Null(await run.ExecuteNextAsync(1, Execute));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CopiesTheApprovedSelectionAndDoesNotAcceptLaterAdditions()
    {
        string[] ids = { "approved" };
        var run = new ApprovedOptimization(ids);
        ids[0] = "injected";
        var result = await run.ExecuteNextAsync(0, id => Task.FromResult(new OptimizationOutcome(id, true, "done")));
        Assert.Equal("approved", result!.ItemId);
        Assert.Equal(OptimizationRunState.Completed, run.State);
    }

    [Fact]
    public void PreservesThe89UniqueIdsAndUsesSpecificRegistryValuesForConflictChecks()
    {
        Assert.Equal(89, CatalogRepository.AllItems.Count);
        Assert.Equal(89, CatalogRepository.AllItems.Select(item => item.Id).Distinct().Count());
        Assert.Contains(CatalogRepository.AllItems, item => item.Id == "EXM-A2-AMD-FRT");
        Assert.Equal(BrokerDispatcher.OptimizationTargets("GAM-01"), BrokerDispatcher.OptimizationTargets("GAM-02"));
        Assert.NotEqual(BrokerDispatcher.OptimizationTargets("EXM-A2-AMD-FRT")[0], BrokerDispatcher.OptimizationTargets("EXM-A2-AMD-STUTTER")[0]);
    }

    [Fact]
    public void RejectsInvalidSelectionsAndUnrelatedCommandsWithSelectionParameters()
    {
        Assert.Throws<ArgumentException>(() => new ApprovedOptimization(Array.Empty<string>()));
        Assert.Throws<ArgumentException>(() => new ApprovedOptimization(new[] { "ESS-01", "ess-01" }));
        var request = new BrokerRequest(BrokerCommandType.PingStatus, null, null, false, SelectedCatalogIds: new[] { "ESS-01" });
        Assert.False(BrokerDispatcher.ValidateAndDispatch(request, null).Success);
        Assert.False(BrokerDispatcher.ValidateAndDispatch(new(BrokerCommandType.ContinueOptimization, null, null, true, OptimizationPlanId: Guid.NewGuid().ToString("N"), ExpectedIndex: 0), null).Success);
        Assert.False(BrokerDispatcher.ValidateAndDispatch(new(BrokerCommandType.PurgeQuarantineSelection, null, null, true, SelectedQuarantine: new[] { new QuarantineReference("../outside", "session") }), null).Success);
    }

    [Fact]
    public async Task LockedQuarantineFileDoesNotHideOtherFilesAndCanBeRetriedAfterUnlock()
    {
        var ct = TestContext.Current.CancellationToken;
        string parent = Environment.GetEnvironmentVariable("THALITA_TEST_ROOT") ?? Path.GetTempPath();
        string root = Path.Combine(parent, "MyTali-Quarantine-" + Guid.NewGuid().ToString("N"));
        string safe = Path.Combine(root, "input");
        Directory.CreateDirectory(safe);
        try
        {
            string first = Path.Combine(safe, "locked.tmp"), second = Path.Combine(safe, "other.tmp"), third = Path.Combine(safe, "restore.tmp");
            await File.WriteAllTextAsync(first, "locked", ct);
            await File.WriteAllTextAsync(second, "other", ct);
            await File.WriteAllTextAsync(third, "restore", ct);
            var wal = new WalQuarantineManager(Path.Combine(root, "data"), safe);
            var moved = await wal.QuarantineFilesAsync("quarantine-test", "Temp", safe, new[] { first, second, third }, ct);
            Assert.Equal(3, moved.MovedCount);
            var inventory = await wal.GetInventoryAsync(ct);
            var wanted = inventory.Single(item => item.OriginalPath == first);
            string destination = Directory.EnumerateFiles(Path.GetDirectoryName(moved.ManifestPath)!, "*", SearchOption.AllDirectories).Single(file => file.EndsWith("locked.tmp", StringComparison.Ordinal));
            using (var locked = new FileStream(destination, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var current = await wal.GetInventoryAsync(ct);
                Assert.Equal(3, current.Count);
                Assert.False(current.Single(item => item.ItemId == wanted.ItemId).IntegrityVerified);
                Assert.True(current.Single(item => item.OriginalPath == second).IntegrityVerified);
                Assert.False((await wal.PurgeQuarantinedFileAsync(wanted, ct)).Success);
                Assert.True((await wal.PurgeQuarantinedFileAsync(current.Single(item => item.OriginalPath == second), ct)).Success);
            }
            Assert.True((await wal.PurgeQuarantinedFileAsync(wanted, ct)).Success);
            var remaining = Assert.Single(await wal.GetInventoryAsync(ct));
            Assert.Equal(third, remaining.OriginalPath);
            Assert.True(remaining.IntegrityVerified);
            var restored = await wal.RestoreFromManifestAsync(moved.ManifestPath, ct);
            Assert.Equal(1, restored.Restored);
            Assert.Equal("restore", await File.ReadAllTextAsync(third, ct));
            Assert.False(File.Exists(second));
            Assert.False(File.Exists(first));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
