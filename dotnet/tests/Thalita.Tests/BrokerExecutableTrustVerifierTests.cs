using Thalita.WindowsIntegration;
using Thalita.Broker;
using Xunit;

namespace Thalita.Tests;

public sealed class BrokerExecutableTrustVerifierTests
{
    [Fact]
    public void Sha256PinRequiresExactly64HexadecimalCharacters()
    {
        Assert.True(BrokerExecutableTrustVerifier.TryNormalizeSha256(new string('a', 64), out string normalized));
        Assert.Equal(new string('A', 64), normalized);

        Assert.False(BrokerExecutableTrustVerifier.TryNormalizeSha256(new string('A', 63), out _));
        Assert.False(BrokerExecutableTrustVerifier.TryNormalizeSha256(new string('A', 63) + "G", out _));
        Assert.False(BrokerExecutableTrustVerifier.TryNormalizeSha256("[PREENCHER]", out _));
        Assert.False(BrokerExecutableTrustVerifier.TryNormalizeSha256(null, out _));
    }

    [Fact]
    public void AuthenticodeThumbprintAcceptsWindowsSeparatorsButRejectsOtherText()
    {
        string thumbprint = new string('a', 40);
        Assert.True(BrokerExecutableTrustVerifier.TryNormalizeThumbprint(
            string.Join(':', Enumerable.Range(0, 20).Select(_ => "aa")), out string normalized));
        Assert.Equal(thumbprint.ToUpperInvariant(), normalized);

        Assert.False(BrokerExecutableTrustVerifier.TryNormalizeThumbprint(new string('A', 39), out _));
        Assert.False(BrokerExecutableTrustVerifier.TryNormalizeThumbprint(new string('A', 39) + "G", out _));
        Assert.False(BrokerExecutableTrustVerifier.TryNormalizeThumbprint("[PREENCHER]" + thumbprint, out _));
    }

    [Fact]
    public void ProgramFilesContainmentUsesAPathBoundary()
    {
        Assert.True(BrokerExecutableTrustVerifier.IsPathWithin(
            @"C:\Program Files\My Tali\Thalita.Broker.exe", @"C:\Program Files"));
        Assert.False(BrokerExecutableTrustVerifier.IsPathWithin(
            @"C:\Program Files-User\My Tali\Thalita.Broker.exe", @"C:\Program Files"));
        Assert.False(BrokerExecutableTrustVerifier.IsPathWithin(
            @"C:\Users\TestUser\Downloads\MyTali\Thalita.Broker.exe", @"C:\Program Files"));
    }

    [Fact]
    public void MissingReleasePinsFailClosedBeforeOpeningAnExecutable()
    {
        using BrokerExecutableTrustVerifier.TrustLease result =
            BrokerExecutableTrustVerifier.VerifyAndLock("missing.exe", string.Empty, string.Empty);

        Assert.False(result.Allowed);
        Assert.Contains("SHA-256", result.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.LockedFile);
    }

    [Fact]
    public void BrokerStartupArgumentsRequireOwnerIdentityAndPinnedHash()
    {
        string hash = new string('A', 64);
        string sid = "S-1-5-21-111-222-333-1001";
        string[] args = [$"--owner-pid={Environment.ProcessId}", $"--owner-sid={sid}", $"--broker-sha256={hash}"];

        Assert.True(BrokerDispatcher.TryGetOwnerIdentity(args, out int processId, out string ownerSid, out string expectedHash));
        Assert.Equal(Environment.ProcessId, processId);
        Assert.Equal(sid, ownerSid);
        Assert.Equal(hash, expectedHash);
    }

    [Theory]
    [InlineData("--broker-sha256=not-a-hash")]
    [InlineData("--broker-sha256=")]
    public void BrokerStartupArgumentsRejectInvalidHash(string hashArgument)
    {
        string[] args = ["--owner-pid=1234", "--owner-sid=S-1-5-21-111-222-333-1001", hashArgument];

        Assert.False(BrokerDispatcher.TryGetOwnerIdentity(args, out _, out _, out _));
    }

    [Fact]
    public void BrokerStartupArgumentsRejectExtraArguments()
    {
        string[] args =
        [
            "--owner-pid=1234",
            "--owner-sid=S-1-5-21-111-222-333-1001",
            $"--broker-sha256={new string('A', 64)}",
            "--run-command=anything"
        ];

        Assert.False(BrokerDispatcher.TryGetOwnerIdentity(args, out _, out _, out _));
    }


    // ---- ACL audit fixes (non-obvious): TrustedInstaller never null; write-mask; diagnostic ----
    [Fact]
    public void TrustedInstallerSid_IsNeverNull_AndIsWellKnownSid()
    {
        var sid = BrokerExecutableTrustVerifier.TrustedInstallerSid;
        Assert.NotNull(sid);
        Assert.Equal("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", sid.Value);
    }

    [Theory]
    [InlineData(System.Security.AccessControl.FileSystemRights.FullControl, true)]
    [InlineData(System.Security.AccessControl.FileSystemRights.Modify, true)]
    [InlineData(System.Security.AccessControl.FileSystemRights.Write, true)]
    [InlineData(System.Security.AccessControl.FileSystemRights.CreateFiles, true)]
    [InlineData(System.Security.AccessControl.FileSystemRights.CreateDirectories, true)]
    [InlineData(System.Security.AccessControl.FileSystemRights.WriteAttributes, true)]
    [InlineData(System.Security.AccessControl.FileSystemRights.WriteExtendedAttributes, true)]
    [InlineData(System.Security.AccessControl.FileSystemRights.Delete, true)]
    [InlineData(System.Security.AccessControl.FileSystemRights.DeleteSubdirectoriesAndFiles, true)]
    [InlineData(System.Security.AccessControl.FileSystemRights.ChangePermissions, true)]
    [InlineData(System.Security.AccessControl.FileSystemRights.TakeOwnership, true)]
    [InlineData(System.Security.AccessControl.FileSystemRights.ReadAndExecute, false)]
    [InlineData(System.Security.AccessControl.FileSystemRights.Read, false)]
    [InlineData(System.Security.AccessControl.FileSystemRights.ReadAttributes, false)]
    [InlineData(System.Security.AccessControl.FileSystemRights.ReadPermissions, false)]
    [InlineData(System.Security.AccessControl.FileSystemRights.ListDirectory, false)]
    [InlineData(System.Security.AccessControl.FileSystemRights.Synchronize, false)]
    public void GrantsWrite_DetectsAllWriteCapableMasks(System.Security.AccessControl.FileSystemRights rights, bool expected)
        => Assert.Equal(expected, BrokerExecutableTrustVerifier.GrantsWrite(rights));
}

