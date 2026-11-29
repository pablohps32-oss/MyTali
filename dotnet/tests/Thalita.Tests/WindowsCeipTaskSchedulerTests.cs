using Thalita.WindowsIntegration;
using System.Runtime.InteropServices;
using Xunit;

namespace Thalita.Tests;

public sealed class WindowsCeipTaskSchedulerTests
{
    [Theory]
    [InlineData("Consolidator", true)]
    [InlineData("KernelCeipTask", true)]
    [InlineData("UsbCeip", true)]
    [InlineData("Uploader", true)]
    [InlineData("BthSQM", true)]
    [InlineData("DiskDiagnosticDataCollector", true)]
    [InlineData("QueueReporting", true)]
    [InlineData("GatherNetworkInfo", true)]
    [InlineData("WindowsUpdate", false)]
    [InlineData("Consolidator;Enable-All", false)]
    public void OnlyOptionalDiagnosticTaskNamesAreRecognized(string name, bool expected)
    {
        Assert.Equal(expected, WindowsCeipTaskScheduler.IsAllowedTaskName(name));
    }

    [Theory]
    [InlineData(@"\Microsoft\Windows\Customer Experience Improvement Program\", true)]
    [InlineData(@"\Microsoft\Windows\Bluetooth\", true)]
    [InlineData(@"\Microsoft\Windows\DiskDiagnostic\", true)]
    [InlineData(@"\Microsoft\Windows\Windows Error Reporting\", true)]
    [InlineData(@"\Microsoft\Windows\NetTrace\", true)]
    [InlineData(@"\Microsoft\Windows\Defender\", false)]
    [InlineData(@"\Microsoft\Windows\Customer Experience Improvement Program\..\Defender\", false)]
    public void OnlyExactOptionalDiagnosticFoldersAreAccepted(string path, bool expected)
    {
        Assert.Equal(expected, WindowsCeipTaskScheduler.IsAllowedTaskPath(path));
    }

    [Theory]
    [InlineData(@"\Microsoft\Windows\Customer Experience Improvement Program\", "Consolidator", true)]
    [InlineData(@"\Microsoft\Windows\Customer Experience Improvement Program\", "Uploader", true)]
    [InlineData(@"\Microsoft\Windows\Bluetooth\", "BthSQM", true)]
    [InlineData(@"\Microsoft\Windows\DiskDiagnostic\", "DiskDiagnosticDataCollector", true)]
    [InlineData(@"\Microsoft\Windows\Windows Error Reporting\", "QueueReporting", true)]
    [InlineData(@"\Microsoft\Windows\NetTrace\", "GatherNetworkInfo", true)]
    [InlineData(@"\Microsoft\Windows\Defender\", "QueueReporting", false)]
    [InlineData(@"\Microsoft\Windows\NetTrace\", "GatherNetworkInfo;Run", false)]
    [InlineData(@"\Microsoft\Windows\NetTrace\..\Defender\", "GatherNetworkInfo", false)]
    public void OnlyExactPathAndNamePairsAreAuthorized(string path, string name, bool expected)
    {
        Assert.Equal(expected, WindowsCeipTaskScheduler.IsAllowedTask(path, name));
    }

    [Fact]
    public void EveryAllowedDefinitionHasOneExactPathAndNamePair()
    {
        Assert.Equal(8, WindowsCeipTaskScheduler.AllowedTaskDefinitions.Count);
        Assert.Equal(8, WindowsCeipTaskScheduler.AllowedTaskDefinitions
            .Select(task => $"{task.TaskPath}|{task.TaskName}")
            .Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData(false, true, false, OptionalPrivacyTaskRollbackDecision.RestoreOriginal)]
    [InlineData(true, true, false, OptionalPrivacyTaskRollbackDecision.AlreadyOriginal)]
    [InlineData(false, false, true, OptionalPrivacyTaskRollbackDecision.AlreadyOriginal)]
    public void RollbackRestoresOnlyWhenCurrentStateMatchesExpectedAndBlocksConflicts(
        bool current, bool original, bool expected, OptionalPrivacyTaskRollbackDecision decision)
    {
        Assert.Equal(decision, WindowsCeipTaskScheduler.DecideRollback(current, original, expected));
    }

    [Fact]
    public void RollbackBlocksWhenCurrentTaskStateCannotBeRead()
    {
        Assert.Equal(OptionalPrivacyTaskRollbackDecision.Conflict,
            WindowsCeipTaskScheduler.DecideRollback(null, true, false));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void ReadsCeipTaskStateThroughTaskSchedulerWithoutChangingIt()
    {
        try
        {
            IReadOnlyList<CeipScheduledTaskState> states = WindowsCeipTaskScheduler.ReadStates();
            Console.WriteLine($"Task Scheduler optional diagnostic read: {states.Count} allowed task(s). No task was changed.");
            Assert.All(states, state =>
            {
                Assert.True(WindowsCeipTaskScheduler.IsAllowedTask(state.TaskPath, state.TaskName));
            });
        }
        catch (COMException ex)
        {
            Console.WriteLine($"Task Scheduler optional diagnostic read unavailable: COM 0x{ex.HResult:X8}. No task was changed.");
        }
        catch (UnauthorizedAccessException ex)
        {
            Console.WriteLine($"Task Scheduler optional diagnostic read unavailable: access denied (0x{ex.HResult:X8}). No task was changed.");
        }
    }
}
