using Thalita.Core;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class StartupEntryManagerTests
{
    [Fact]
    public void DisableStoresExactCommandAndTypeThenRestoreReturnsIt()
    {
        var store = new FakeStartupRegistryStore();
        store.SeedEnabled(new StartupRegistryValue("UserApp", "\"%LOCALAPPDATA%\\Apps\\user.exe\" /quiet", "ExpandString"));
        var manager = new StartupEntryManager(store);
        StartupEntry active = Assert.Single(manager.ReadEntries());

        StartupChangeResult disabled = manager.SetEnabled(active, enabled: false);

        Assert.True(disabled.Success);
        Assert.Null(store.ReadEnabledValue("UserApp"));
        StartupRegistryBackup saved = Assert.IsType<StartupRegistryBackup>(store.ReadBackup("UserApp"));
        Assert.Equal("ExpandString", saved.Value.Kind);
        Assert.Equal("\"%LOCALAPPDATA%\\Apps\\user.exe\" /quiet", saved.Value.Data);

        StartupEntry disabledEntry = Assert.Single(manager.ReadEntries());
        Assert.False(disabledEntry.Enabled);
        StartupChangeResult restored = manager.SetEnabled(disabledEntry, enabled: true);

        Assert.True(restored.Success);
        Assert.Equal(saved.Value, store.ReadEnabledValue("UserApp"));
        Assert.Null(store.ReadBackup("UserApp"));
    }

    [Fact]
    public void DisableRefusesToRemoveAValueChangedAfterTheListWasRead()
    {
        var store = new FakeStartupRegistryStore();
        store.SeedEnabled(new StartupRegistryValue("UserApp", "old.exe", "String"));
        var manager = new StartupEntryManager(store);
        StartupEntry staleEntry = Assert.Single(manager.ReadEntries());
        store.SeedEnabled(new StartupRegistryValue("UserApp", "new.exe", "String"));

        StartupChangeResult result = manager.SetEnabled(staleEntry, enabled: false);

        Assert.False(result.Success);
        Assert.Equal("new.exe", store.ReadEnabledValue("UserApp")?.Data);
        Assert.Null(store.ReadBackup("UserApp"));
    }

    [Fact]
    public void RestoreRefusesToOverwriteANameCreatedByAnotherProgram()
    {
        var store = new FakeStartupRegistryStore();
        store.SeedEnabled(new StartupRegistryValue("UserApp", "original.exe", "String"));
        var manager = new StartupEntryManager(store);
        StartupEntry active = Assert.Single(manager.ReadEntries());
        Assert.True(manager.SetEnabled(active, enabled: false).Success);
        StartupEntry savedEntry = Assert.Single(manager.ReadEntries());
        store.SeedEnabled(new StartupRegistryValue("UserApp", "new-owner.exe", "String"));

        StartupChangeResult result = manager.SetEnabled(savedEntry, enabled: true);

        Assert.False(result.Success);
        Assert.Equal("new-owner.exe", store.ReadEnabledValue("UserApp")?.Data);
        Assert.Equal("original.exe", store.ReadBackup("UserApp")?.Value.Data);
    }

    [Fact]
    public void ProtectsWindowsSecurityEntriesAndDoesNotManageNonTextRegistryValues()
    {
        var store = new FakeStartupRegistryStore();
        store.SeedEnabled(new StartupRegistryValue("WindowsDefenderStartup", "security.exe", "String"));
        store.SeedEnabled(new StartupRegistryValue("Counter", "[Tipo não textual: DWord]", "DWord"));
        var manager = new StartupEntryManager(store);
        StartupEntry[] entries = manager.ReadEntries().ToArray();

        StartupChangeResult protectedResult = manager.SetEnabled(entries.Single(x => x.Name == "WindowsDefenderStartup"), false);
        StartupChangeResult unsupportedResult = manager.SetEnabled(entries.Single(x => x.Name == "Counter"), false);

        Assert.False(protectedResult.Success);
        Assert.False(unsupportedResult.Success);
        Assert.Equal(2, store.ReadEnabledValues().Count);
        Assert.Empty(store.ReadBackups());
    }

    [Fact]
    public void RegistryEntryNameAndCommandAreNotParsedOrRewrittenDuringDisable()
    {
        var store = new FakeStartupRegistryStore();
        const string rawCommand = "\"C:\\Program Files\\Vendor App\\app.exe\" --flag=one two";
        store.SeedEnabled(new StartupRegistryValue("Vendor.App (User)", rawCommand, "String"));
        var manager = new StartupEntryManager(store);
        StartupEntry entry = Assert.Single(manager.ReadEntries());

        Assert.True(manager.SetEnabled(entry, enabled: false).Success);

        StartupRegistryBackup backup = Assert.IsType<StartupRegistryBackup>(store.ReadBackups().SingleOrDefault());
        Assert.Equal("Vendor.App (User)", backup.Value.Name);
        Assert.Equal(rawCommand, backup.Value.Data);
    }

    [Fact]
    public void ManagerCombinesRegistryAndStartupFolderEntriesAndDelegatesFolderChanges()
    {
        var registry = new FakeStartupRegistryStore();
        registry.SeedEnabled(new StartupRegistryValue("RegistryApp", "app.exe", "String"));
        var folderEntry = new StartupEntry("folder-id", "Shortcut.lnk", "Não identificado",
            "Pasta Inicializar · usuário atual", true, false)
        {
            SourceType = StartupEntry.UserStartupFolderSource,
            FilePath = @"C:\Users\Public\Startup\Shortcut.lnk",
            ContentSha256 = new string('a', 64),
            CanManage = true
        };
        var folderStore = new FakeStartupFolderStore(folderEntry);
        var manager = new StartupEntryManager(registry, folderStore);

        StartupEntry[] entries = manager.ReadEntries().ToArray();
        Assert.Equal(2, entries.Length);
        StartupEntry selectedFolder = entries.Single(entry => entry.SourceType == StartupEntry.UserStartupFolderSource);
        StartupChangeResult result = manager.SetEnabled(selectedFolder, enabled: false);

        Assert.True(result.Success);
        Assert.Equal(StartupEntry.UserStartupFolderSource, folderStore.LastChangedEntry?.SourceType);
        Assert.False(folderStore.ReadEntries().Single().Enabled);
        Assert.NotNull(registry.ReadEnabledValue("RegistryApp"));
    }

    private sealed class FakeStartupRegistryStore : IStartupRegistryStore
    {
        private readonly Dictionary<string, StartupRegistryValue> _enabled = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, StartupRegistryBackup> _backups = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<StartupRegistryValue> ReadEnabledValues() => _enabled.Values.ToArray();
        public StartupRegistryValue? ReadEnabledValue(string name) => _enabled.GetValueOrDefault(name);
        public IReadOnlyList<StartupRegistryBackup> ReadBackups() => _backups.Values.ToArray();
        public StartupRegistryBackup? ReadBackup(string name) => _backups.GetValueOrDefault(name);
        public void SeedEnabled(StartupRegistryValue value) => _enabled[value.Name] = value;

        public bool TryWriteBackup(StartupRegistryBackup backup)
        {
            if (_backups.ContainsKey(backup.Value.Name)) return false;
            _backups.Add(backup.Value.Name, backup);
            return true;
        }

        public bool TryDeleteBackup(string name, StartupRegistryValue expectedValue)
        {
            return _backups.TryGetValue(name, out StartupRegistryBackup? current) && current.Value == expectedValue && _backups.Remove(name);
        }

        public bool TryDeleteEnabledValue(string name, StartupRegistryValue expectedValue)
        {
            return _enabled.TryGetValue(name, out StartupRegistryValue? current) && current == expectedValue && _enabled.Remove(name);
        }

        public bool TryWriteEnabledValue(StartupRegistryValue value)
        {
            if (_enabled.ContainsKey(value.Name)) return false;
            _enabled.Add(value.Name, value);
            return true;
        }
    }

    private sealed class FakeStartupFolderStore(StartupEntry entry) : IStartupFolderStore
    {
        private StartupEntry _entry = entry;
        public StartupEntry? LastChangedEntry { get; private set; }
        public IReadOnlyList<StartupEntry> ReadEntries() => [_entry];
        public StartupChangeResult SetEnabled(StartupEntry selectedEntry, bool enabled)
        {
            LastChangedEntry = selectedEntry;
            if (selectedEntry.Id != _entry.Id || selectedEntry.Enabled == enabled)
                return new(false, "stale");
            _entry = _entry with { Enabled = enabled };
            return new(true, "changed");
        }
    }
}
