using Thalita.WindowsIntegration;
using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class ScheduledTaskStartupManagerTests
{
    [Fact]
    public void AllowsIdentifiedThirdPartyApplicationTask()
    {
        ScheduledTaskStartupAssessment result = ScheduledTaskStartupManager.AssessManagement(
            @"\Vendor\Updater", "Vendor Ltd", 1, @"C:\Program Files\Vendor\Updater.exe",
            @"C:\Program Files", @"C:\Program Files (x86)", new string('a', 64));

        Assert.True(result.CanManage);
        Assert.False(result.IsProtected);
        Assert.Contains("execuções agendadas futuras", result.Note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadOnlyInventoryRunsAgainstTheLocalTaskScheduler()
    {
        if (!OperatingSystem.IsWindows()) return;
        IReadOnlyList<StartupEntry> entries = ScheduledTaskStartupManager.ReadEntries();

        Assert.InRange(entries.Count, 0, 2000);
        Assert.All(entries, entry =>
        {
            Assert.Equal(StartupEntry.ScheduledTaskSource, entry.SourceType);
            Assert.StartsWith("task:", entry.Id, StringComparison.OrdinalIgnoreCase);
            // Inventory includes read-only/protected tasks whose paths are outside
            // the deliberately narrower set accepted for privileged management.
            // Such entries must remain visible without becoming editable.
            if (!ScheduledTaskStartupManager.IsValidTaskPath(entry.TaskPath))
            {
                Assert.False(entry.CanManage);
                Assert.True(entry.CriticalProtected);
                Assert.False(string.IsNullOrWhiteSpace(entry.ServiceManagementNote));
            }
            if (entry.CanManage)
            {
                Assert.True(ScheduledTaskStartupManager.IsValidTaskPath(entry.TaskPath));
                Assert.False(entry.CriticalProtected);
            }
        });
    }

    [Theory]
    [InlineData(@"\Microsoft\Windows\Defender\Cleanup", "Microsoft Corporation", 1, @"C:\Program Files\Vendor\Updater.exe")]
    [InlineData(@"\Vendor\Updater", "Vendor Ltd", 2, @"C:\Program Files\Vendor\Updater.exe")]
    [InlineData(@"\Vendor\Updater", "Vendor Ltd", 1, @"C:\Windows\System32\cmd.exe")]
    [InlineData(@"\Vendor\Updater", "Vendor Ltd", 1, @"D:\Apps\Updater.exe")]
    public void ProtectsMicrosoftMultiActionWindowsAndUnknownLocationTasks(string path, string author, int actions, string executable)
    {
        ScheduledTaskStartupAssessment result = ScheduledTaskStartupManager.AssessManagement(
            path, author, actions, executable, @"C:\Program Files", @"C:\Program Files (x86)");

        Assert.False(result.CanManage);
        Assert.True(result.IsProtected);
        Assert.NotEmpty(result.Note);
    }

    [Theory]
    [InlineData(@"\Vendor\Updater", true)]
    [InlineData(@"\Vendor\Folder\Task Name", true)]
    [InlineData(@"\..\Startup", false)]
    [InlineData(@"\Vendor\..\Startup", false)]
    [InlineData(@"\Vendor/Startup", false)]
    [InlineData(@"\Startup", false)]
    public void ValidatesTaskPathsWithoutAcceptingTraversal(string path, bool expected)
    {
        Assert.Equal(expected, ScheduledTaskStartupManager.IsValidTaskPath(path));
    }

    [Fact]
    public void RollbackRestoresOnlyWhenCurrentStateMatchesRecordedChange()
    {
        Assert.Equal(ScheduledTaskRollbackDecision.RestorePrevious,
            ScheduledTaskStartupManager.DecideRollback(false, true, false));
        Assert.Equal(ScheduledTaskRollbackDecision.AlreadyRestored,
            ScheduledTaskStartupManager.DecideRollback(true, true, false));
        Assert.Equal(ScheduledTaskRollbackDecision.Conflict,
            ScheduledTaskStartupManager.DecideRollback(false, true, true));
    }
}
