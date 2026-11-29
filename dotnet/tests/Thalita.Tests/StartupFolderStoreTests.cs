using Thalita.Core;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class StartupFolderStoreTests
{
    [Fact]
    public void DisableAndRestoreMoveExactBytesAndVerifyHash()
    {
        using var roots = new TestRoots();
        byte[] original = [0, 1, 2, 3, 8, 13, 21, 34, 55];
        string source = Path.Combine(roots.UserStartup, "Vendor.lnk");
        File.WriteAllBytes(source, original);
        var store = roots.CreateStore();

        StartupEntry active = Assert.Single(store.ReadEntries());
        Assert.True(active.CanManage);
        Assert.Null(active.Command);

        StartupChangeResult disabled = store.SetEnabled(active, enabled: false);

        Assert.True(disabled.Success);
        Assert.False(File.Exists(source));
        StartupEntry saved = Assert.Single(store.ReadEntries());
        Assert.False(saved.Enabled);
        Assert.True(saved.CanManage);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original)).ToLowerInvariant(), saved.ContentSha256);

        StartupChangeResult restored = store.SetEnabled(saved, enabled: true);

        Assert.True(restored.Success);
        Assert.Equal(original, File.ReadAllBytes(source));
        StartupEntry restoredEntry = Assert.Single(store.ReadEntries());
        Assert.True(restoredEntry.Enabled);
    }

    [Fact]
    public void DisableRejectsAFileChangedAfterInventoryWasRead()
    {
        using var roots = new TestRoots();
        string source = Path.Combine(roots.UserStartup, "Vendor.url");
        File.WriteAllText(source, "https://example.invalid/old");
        var store = roots.CreateStore();
        StartupEntry stale = Assert.Single(store.ReadEntries());
        File.WriteAllText(source, "https://example.invalid/new");

        StartupChangeResult result = store.SetEnabled(stale, enabled: false);

        Assert.False(result.Success);
        Assert.Equal("https://example.invalid/new", File.ReadAllText(source));
        StartupEntry saved = Assert.Single(store.ReadEntries());
    }

    [Fact]
    public void RestoreDoesNotOverwriteAFileCreatedSinceDisable()
    {
        using var roots = new TestRoots();
        byte[] original = [10, 20, 30];
        string source = Path.Combine(roots.UserStartup, "Vendor.exe");
        File.WriteAllBytes(source, original);
        var store = roots.CreateStore();
        StartupEntry active = Assert.Single(store.ReadEntries());
        Assert.True(store.SetEnabled(active, enabled: false).Success);
        StartupEntry saved = Assert.Single(store.ReadEntries());
        byte[] newOwner = [99, 98, 97];
        File.WriteAllBytes(source, newOwner);

        StartupChangeResult result = store.SetEnabled(saved, enabled: true);

        Assert.False(result.Success);
        Assert.Equal(newOwner, File.ReadAllBytes(source));
        StartupEntry preservedCopy = Assert.Single(store.ReadEntries(), entry => !entry.Enabled);
        Assert.True(preservedCopy.CanManage);
    }

    [Fact]
    public void SharedStartupFolderIsVisibleButCannotBeChanged()
    {
        using var roots = new TestRoots();
        File.WriteAllBytes(Path.Combine(roots.CommonStartup, "Shared.lnk"), [1, 2, 3]);
        var store = roots.CreateStore();
        StartupEntry shared = Assert.Single(store.ReadEntries());

        Assert.Equal(StartupEntry.CommonStartupFolderSource, shared.SourceType);
        Assert.False(shared.CanManage);
        Assert.False(store.SetEnabled(shared, enabled: false).Success);
        Assert.True(File.Exists(shared.FilePath));
    }

    [Fact]
    public void StartupInventoryOmitsWindowsDesktopMetadataFiles()
    {
        using var roots = new TestRoots();
        File.WriteAllText(Path.Combine(roots.UserStartup, "desktop.ini"), "[.ShellClassInfo]");
        File.WriteAllText(Path.Combine(roots.CommonStartup, "DESKTOP.INI"), "[.ShellClassInfo]");
        File.WriteAllBytes(Path.Combine(roots.UserStartup, "Vendor.lnk"), [1, 2, 3]);

        StartupEntry entry = Assert.Single(roots.CreateStore().ReadEntries());

        Assert.Equal("Vendor.lnk", entry.Name);
        Assert.True(entry.CanManage);
    }

    [Fact]
    public void TamperedBackupIsShownButCannotBeRestored()
    {
        using var roots = new TestRoots();
        string source = Path.Combine(roots.UserStartup, "Vendor.lnk");
        File.WriteAllBytes(source, [1, 2, 3, 4]);
        var store = roots.CreateStore();
        StartupEntry active = Assert.Single(store.ReadEntries());
        Assert.True(store.SetEnabled(active, enabled: false).Success);
        Assert.Single(store.ReadEntries());
        string backupFile = Directory.EnumerateFiles(roots.Backup, "Vendor.lnk", SearchOption.AllDirectories).Single();
        File.WriteAllBytes(backupFile, [4, 3, 2, 1]);

        StartupEntry tampered = Assert.Single(store.ReadEntries());

        Assert.False(tampered.CanManage);
        Assert.False(store.SetEnabled(tampered, enabled: true).Success);
        Assert.True(File.Exists(backupFile));
    }

    private sealed class TestRoots : IDisposable
    {
        private readonly string _root;
        private readonly string _allowedRoot;

        public TestRoots()
        {
            string configured = Environment.GetEnvironmentVariable("THALITA_TEST_ROOT") ?? Path.Combine(Path.GetTempPath(), "mytali-tests");
            _allowedRoot = Path.GetFullPath(configured).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            _root = Path.Combine(_allowedRoot, "startup-folder-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            UserStartup = Path.Combine(_root, "UserStartup");
            CommonStartup = Path.Combine(_root, "CommonStartup");
            Backup = Path.Combine(_root, "Backup");
            Directory.CreateDirectory(UserStartup);
            Directory.CreateDirectory(CommonStartup);
        }

        public string UserStartup { get; }
        public string CommonStartup { get; }
        public string Backup { get; }
        public StartupFolderStore CreateStore() => new(UserStartup, CommonStartup, Backup);

        public void Dispose()
        {
            string full = Path.GetFullPath(_root);
            if (!full.StartsWith(_allowedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Test cleanup path escaped its dedicated root.");
            if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
        }
    }
}
