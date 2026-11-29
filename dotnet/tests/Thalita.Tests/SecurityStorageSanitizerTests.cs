using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Thalita.Core;
using Thalita.SecurityCore;
using Xunit;

namespace Thalita.Tests;

public sealed class SecurityStorageSanitizerTests
{
    [Fact]
    public void LogSanitizer_RemovesSensitiveIdentifiersAndLineBreaks()
    {
        string sanitized = LogSanitizer.Sanitize(
            "owner=alice@example.test SID=S-1-5-21-123-456-789-1001 IP=192.0.2.2\nnode-id=123e4567-e89b-12d3-a456-426614174000",
            additionalSensitiveValues: ["owner-name"], maskMachineIdentity: false);

        Assert.DoesNotContain("alice@example.test", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("S-1-5-21-123-456-789-1001", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("192.0.2.2", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("123e4567-e89b-12d3-a456-426614174000", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain('\n', sanitized);
        Assert.Contains("<email>", sanitized);
        Assert.Contains("<SID>", sanitized);
    }

    [Fact]
    public void LogSanitizer_ReplacesCallerProvidedValuesAndUserPaths()
    {
        string sanitized = LogSanitizer.Sanitize(
            "contact=alice@example.test path=C:\\Users\\Alice\\Documents\\private.txt; marker=Alice",
            additionalSensitiveValues: ["Alice"], maskMachineIdentity: false);

        Assert.DoesNotContain("Alice", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private.txt", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("alice@example.test", sanitized, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LegacyJournalMigration_CopiesReadOnlyAndLeavesOriginalUntouched()
    {
        string root = Path.Combine(Path.GetTempPath(), "MyTali-LegacyJournalTests", Guid.NewGuid().ToString("N"));
        string source = Path.Combine(root, "legacy", "sessions");
        string destination = Path.Combine(root, "protected", "legacy-journals");
        Directory.CreateDirectory(source);
        try
        {
            string original = Path.Combine(source, "session-01.jsonl");
            byte[] bytes = Encoding.UTF8.GetBytes("{\"schema\":2,\"type\":\"header\"}\r\n");
            File.WriteAllBytes(original, bytes);
            File.WriteAllText(Path.Combine(source, "invalid name.jsonl"), "not copied");

            LegacyJournalMigrationResult result = LegacyJournalMigration.CopyReadOnly(source, destination);
            string copy = Path.Combine(destination, "session-01.jsonl");

            Assert.Equal(1, result.Copied);
            Assert.Equal(1, result.Skipped);
            Assert.True(LegacyJournalMigration.ContainsReadOnlyCopy(destination, "session-01"));
            Assert.Equal(bytes, File.ReadAllBytes(copy));
            Assert.Equal(bytes, File.ReadAllBytes(original));
            Assert.True((File.GetAttributes(copy) & FileAttributes.ReadOnly) != 0);
            Assert.Contains("NÃO foram autenticados", File.ReadAllText(Path.Combine(destination, "AVISO-LEGADO.txt")), StringComparison.OrdinalIgnoreCase);

            LegacyJournalMigrationResult second = LegacyJournalMigration.CopyReadOnly(source, destination);
            Assert.Equal(0, second.Copied);
        }
        finally
        {
            if (Directory.Exists(root))
                foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, FileAttributes.Normal);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void HmacJournalWriter_SanitizesHumanReadableAuditFieldsButKeepsRecoveryData()
    {
        string root = Path.Combine(Path.GetTempPath(), "MyTali-JournalSanitizerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string journal = Path.Combine(root, "session.jsonl");
        byte[] key = Enumerable.Range(0, 32).Select(value => (byte)value).ToArray();
        const string privateAddress = "alice@example.test";
        try
        {
            using (var writer = new HmacJournalWriter(journal, "session-01", key))
            {
                writer.AppendHeader("Essencial", "PC-TEST", null, "S-1-5-21-123-456-789-1001", "alice", "26200");
                writer.AppendRaw(new Dictionary<string, object?>
                {
                    ["type"] = "intent",
                    ["desc"] = $"Contato {privateAddress}",
                    ["originalPath"] = "C:\\Users\\Alice\\source.txt"
                });
            }

            string content = File.ReadAllText(journal);
            Assert.DoesNotContain(privateAddress, content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("S-1-5-21-123-456-789-1001", content, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("source.txt", content, StringComparison.Ordinal);
            Assert.Contains("email", content, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SysRootAclGuard_ProtectedDescriptorContainsOnlySystemAndAdministrators()
    {
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        DirectorySecurity descriptor = SysRootAclGuard.CreateProtectedDirectorySecurity(system, administrators);
        var rules = descriptor.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();

        Assert.True(descriptor.AreAccessRulesProtected);
        Assert.Equal(administrators, descriptor.GetOwner(typeof(SecurityIdentifier)));
        Assert.Equal(2, rules.Length);
        Assert.All(rules, rule =>
        {
            Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
            Assert.Equal(FileSystemRights.FullControl, rule.FileSystemRights);
            Assert.Contains((SecurityIdentifier)rule.IdentityReference, new[] { system, administrators });
        });
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void SysRootAclGuard_ExistingDirectoriesAreRestrictedWhenElevated()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("ACL NTFS exige Windows.");
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            Assert.Skip("Este teste de integração exige processo elevado.");

        string root = Path.Combine(Path.GetTempPath(), "MyTali-AclIntegration", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "sessions"));
        try
        {
            SysRootAclGuard.InitializeSysRoot(root);
            var security = new DirectoryInfo(root).GetAccessControl();
            var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
            Assert.True(security.AreAccessRulesProtected);
            Assert.All(rules, rule => Assert.Contains((SecurityIdentifier)rule.IdentityReference,
                new[] { new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) }));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
