using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Reflection;

namespace Thalita.WindowsIntegration;

/// <summary>
/// Performs fail-closed trust checks for the executable that crosses the UAC boundary.
/// Revocation is checked from the Windows cache only so this verifier does not add network
/// activity to the application. A missing cached revocation result rejects the executable.
/// </summary>
public static class BrokerExecutableTrustVerifier
{
    private const uint WtdUiNone = 2;
    private const uint WtdRevokeWholeChain = 1;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdRevocationCheckChain = 0x00000040;
    private const uint WtdCacheOnlyUrlRetrieval = 0x00001000;

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    private static readonly SecurityIdentifier AdministratorsSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier LocalSystemSid = new(WellKnownSidType.LocalSystemSid, null);
    // TrustedInstaller = NT SERVICE\TrustedInstaller = S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464.
    // Use a hardcoded well-known SID so name localization (e.g. pt-BR) / NTAccount.Translate can NEVER turn it into null.
    public static readonly SecurityIdentifier TrustedInstallerSid = CreateTrustedInstallerSid();

    public sealed class TrustLease : IDisposable
    {
        internal TrustLease(bool allowed, string reason, FileStream? lockedFile)
        {
            Allowed = allowed;
            Reason = reason;
            LockedFile = lockedFile;
        }

        public bool Allowed { get; }
        public string Reason { get; }
        public FileStream? LockedFile { get; }
        public void Dispose() => LockedFile?.Dispose();
    }

    public static TrustLease VerifyAndLock(string executablePath, string expectedSha256, string expectedThumbprint)
    {
        if (!OperatingSystem.IsWindows())
            return Reject("A verificação Authenticode só está disponível no Windows.");

        if (!TryNormalizeSha256(expectedSha256, out string normalizedHash))
            return Reject("O SHA-256 esperado do Broker não está configurado no build.");

        if (!TryNormalizeThumbprint(expectedThumbprint, out string normalizedThumbprint))
            return Reject("O thumbprint Authenticode esperado não está configurado no build.");

        FileStream? lockedFile = null;
        try
        {
            string fullPath = Path.GetFullPath(executablePath);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!IsPathWithin(fullPath, programFiles) ||
                !IsPathWithin(Path.GetDirectoryName(fullPath) ?? string.Empty, programFiles))
                return Reject("O Broker não está instalado dentro de Program Files.");

            string? directoryFailure = CheckProtectedDirectoryChain(Path.GetDirectoryName(fullPath)!, programFiles);
            if (directoryFailure is not null) return Reject(directoryFailure);
            string? fileAclFailure = CheckProtectedFileAcl(fullPath);
            if (fileAclFailure is not null) return Reject(fileAclFailure);

            if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                return Reject("O executável do Broker é um link/reparse point; a elevação foi recusada.");

            // Deny write/delete sharing between hashing, signature verification and process start.
            lockedFile = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            string actualHash = Convert.ToHexString(SHA256.HashData(lockedFile));
            lockedFile.Position = 0;
            if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(actualHash), Convert.FromHexString(normalizedHash)))
                return RejectAndDispose(lockedFile, "O SHA-256 do Broker não corresponde ao pin embutido na interface.");

            if (!VerifyAuthenticodeHandle(fullPath, lockedFile.SafeFileHandle, normalizedThumbprint, out string signatureFailure))
                return RejectAndDispose(lockedFile, signatureFailure);

            return new TrustLease(true, "Executável do Broker validado.", lockedFile);
        }
        catch (Exception ex)
        {
            lockedFile?.Dispose();
            return Reject($"A verificação do Broker falhou ({ex.GetType().Name}).");
        }
    }

    public static bool VerifyPublisherAndProtectedPath(string executablePath, string expectedThumbprint, out string failure)
    {
        failure = string.Empty;
        if (!OperatingSystem.IsWindows())
        {
            failure = "A verificação Authenticode só está disponível no Windows.";
            return false;
        }

        if (!TryNormalizeThumbprint(expectedThumbprint, out string normalizedThumbprint))
        {
            failure = "O thumbprint Authenticode esperado não está configurado no build.";
            return false;
        }

        try
        {
            string fullPath = Path.GetFullPath(executablePath);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!IsPathWithin(fullPath, programFiles) ||
                !IsPathWithin(Path.GetDirectoryName(fullPath) ?? string.Empty, programFiles))
            {
                failure = "A interface conectada não está em Program Files.";
                return false;
            }

            string? directoryFailure = CheckProtectedDirectoryChain(Path.GetDirectoryName(fullPath)!, programFiles);
            if (directoryFailure is not null)
            {
                failure = directoryFailure;
                return false;
            }

            string? fileAclFailure = CheckProtectedFileAcl(fullPath);
            if (fileAclFailure is not null)
            {
                failure = fileAclFailure;
                return false;
            }

            if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
            {
                failure = "A interface conectada é um link/reparse point.";
                return false;
            }

            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return VerifyAuthenticodeHandle(fullPath, stream.SafeFileHandle, normalizedThumbprint, out failure);
        }
        catch (Exception ex)
        {
            failure = $"A verificação da interface falhou ({ex.GetType().Name}).";
            return false;
        }
    }

    /// <summary>
    /// Verifies a downloaded installer and keeps its file open without write/delete sharing
    /// through the explicit ShellExecute/UAC handoff. The caller must independently validate
    /// the signed update manifest and the file hash before calling this method.
    /// </summary>
    public static TrustLease VerifyDownloadedInstallerAndLock(string executablePath, string expectedSha256,
        string expectedThumbprint)
    {
        if (!OperatingSystem.IsWindows()) return Reject("A verificação Authenticode só está disponível no Windows.");
        if (!TryNormalizeSha256(expectedSha256, out string normalizedHash))
            return Reject("O SHA-256 do instalador não está configurado corretamente.");
        if (!TryNormalizeThumbprint(expectedThumbprint, out string normalizedThumbprint))
            return Reject("O thumbprint Authenticode do instalador não está configurado corretamente.");

        FileStream? lockedFile = null;
        try
        {
            string fullPath = Path.GetFullPath(executablePath);
            if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                return Reject("O instalador baixado é um link/reparse point.");
            lockedFile = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            string actualHash = Convert.ToHexString(SHA256.HashData(lockedFile));
            lockedFile.Position = 0;
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(actualHash),
                    Convert.FromHexString(normalizedHash)))
                return RejectAndDispose(lockedFile, "O SHA-256 do instalador não corresponde ao manifesto assinado.");
            if (!VerifyAuthenticodeHandle(fullPath, lockedFile.SafeFileHandle, normalizedThumbprint, out string failure))
                return RejectAndDispose(lockedFile, failure);
            return new TrustLease(true, "Hash e Authenticode do instalador conferidos.", lockedFile);
        }
        catch (Exception ex)
        {
            lockedFile?.Dispose();
            return Reject($"A verificação do instalador falhou ({ex.GetType().Name}).");
        }
    }

    public static bool TryNormalizeSha256(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return false;
        string candidate = value.Trim().Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        if (candidate.Length != 64 || candidate.Any(ch => !Uri.IsHexDigit(ch))) return false;
        normalized = candidate;
        return true;
    }

    public static string GetAssemblyMetadata(Assembly assembly, string key) =>
        assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => string.Equals(attribute.Key, key, StringComparison.Ordinal))?.Value ?? string.Empty;

    public static bool TryNormalizeThumbprint(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return false;
        string candidate = value.Trim().Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace(":", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal);
        if (candidate.Length != 40 || candidate.Any(ch => !Uri.IsHexDigit(ch))) return false;
        candidate = candidate.ToUpperInvariant();
        normalized = candidate;
        return true;
    }

    public static bool IsPathWithin(string path, string parent)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(parent)) return false;
        string fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullParent = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return fullPath.Equals(fullParent, StringComparison.OrdinalIgnoreCase) ||
               fullPath.StartsWith(fullParent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string? CheckProtectedDirectoryChain(string directory, string programFiles)
    {
        string current = Path.GetFullPath(directory);
        string root = Path.GetFullPath(programFiles);
        while (IsPathWithin(current, root))
        {
            var info = new DirectoryInfo(current);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                return "A pasta da instalação contém um link/reparse point.";

            // Non-obvious: report WHICH folder in the chain failed (ancestor vs leaf), not just "pasta".
            string? aclFailure = CheckWriteRules(info.GetAccessControl(AccessControlSections.Access), $"pasta ({current})");
            if (aclFailure is not null) return aclFailure;

            if (current.Equals(root, StringComparison.OrdinalIgnoreCase)) break;
            string? parent = Directory.GetParent(current)?.FullName;
            if (parent is null || parent.Equals(current, StringComparison.OrdinalIgnoreCase))
                return "Não foi possível conferir toda a cadeia de pastas da instalação.";
            current = parent;
        }

        return null;
    }

    private static string? CheckProtectedFileAcl(string path)
    {
        var info = new FileInfo(path);
        return CheckWriteRules(info.GetAccessControl(AccessControlSections.Access), "executável");
    }

    private static string? CheckWriteRules(FileSystemSecurity security, string subject)
    {
        AuthorizationRuleCollection rules = security.GetAccessRules(
            includeExplicit: true,
            includeInherited: true,
            targetType: typeof(SecurityIdentifier));
        foreach (FileSystemAccessRule rule in rules)
        {
            if (rule.AccessControlType != AccessControlType.Allow || !GrantsWrite(rule.FileSystemRights)) continue;
            if ((rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (sid.Equals(AdministratorsSid) || sid.Equals(LocalSystemSid) ||
                sid.Equals(TrustedInstallerSid)) continue;
            // Non-obvious diagnostics: report the EXACT subject + identity + mask + propagation + inheritance + AceType,
            // so it's clear whether an ancestor folder, a hereditary ACE, CREATOR OWNER, etc. is responsible.
            // NOT relaxing security; still rejects any non Administrators/SYSTEM/TrustedInstaller write.
            return $"A ACL do(a) {subject} concede escrita a uma identidade que não é Administrators, SYSTEM ou TrustedInstaller. " +
                $"[identidade={sid.Value}; direitos={rule.FileSystemRights}; AceType={rule.AccessControlType}; " +
                $"propagation={rule.PropagationFlags}; inherited={rule.IsInherited}]";
        }

        return null;
    }

    public static bool GrantsWrite(FileSystemRights rights)
    {
        // NON-OBVIOUS BUG FIX: .NET FileSystemRights has COMBINED flags. Write=0x116, Modify=ReadAndExecute|Write|Delete,
        // FullControl=0x1F01FF. ORing Write|Modify|FullControl into the mask sets EVERY bit, making
        // (rights & mask)!=0 true for ANY read-only right (ListDirectory/ReadAttributes/ReadPermissions/ReadAndExecute/CREATOR OWNER...).
        // That produced "A ACL ... concede escrita..." on a properly-locked C:\Program Files\MyTali + C:\Program Files.
        // Correctly test ONLY write-capable bits; FullControl/Modify/Write imply them; NOT read bits. Security NOT relaxed.
        const FileSystemRights writeBits =
            FileSystemRights.WriteData | FileSystemRights.AppendData |              // CreateFiles | CreateDirectories
            FileSystemRights.WriteExtendedAttributes | FileSystemRights.WriteAttributes |
            FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        if ((rights & FileSystemRights.FullControl) == FileSystemRights.FullControl) return true;
        return (rights & writeBits) != 0; // Modify & Write & FullControl all imply write bits; read-only no
    }

    private static bool VerifyAuthenticodeHandle(string path, Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        string expectedThumbprint, out string failure)
    {
        failure = string.Empty;
        IntPtr pathPointer = Marshal.StringToHGlobalUni(path);
        IntPtr fileInfoPointer = IntPtr.Zero;
        IntPtr dataPointer = IntPtr.Zero;
        try
        {
            var fileInfo = new WinTrustFileInfo
            {
                Size = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                FilePath = pathPointer,
                FileHandle = handle.DangerousGetHandle(),
                KnownSubject = IntPtr.Zero
            };
            fileInfoPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(fileInfo, fileInfoPointer, false);

            var data = new WinTrustData
            {
                Size = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = WtdUiNone,
                RevocationChecks = WtdRevokeWholeChain,
                UnionChoice = WtdChoiceFile,
                FileInfo = fileInfoPointer,
                StateAction = WtdStateActionVerify,
                ProviderFlags = WtdRevocationCheckChain | WtdCacheOnlyUrlRetrieval
            };
            dataPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustData>());
            Marshal.StructureToPtr(data, dataPointer, false);

            Guid actionId = GenericVerifyV2;
            int trustStatus = WinVerifyTrust(new IntPtr(-1), ref actionId, dataPointer);
            var verifiedData = Marshal.PtrToStructure<WinTrustData>(dataPointer);
            if (trustStatus != 0)
            {
                failure = $"WinVerifyTrust recusou a assinatura ou não conseguiu validar a revogação em cache (0x{trustStatus:X8}).";
                return false;
            }

#pragma warning disable SYSLIB0057 // Authenticode verification is performed by WinVerifyTrust above; this API extracts its signer certificate.
            using X509Certificate certificate = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            using var certificate2 = new X509Certificate2(certificate);
            string signerThumbprint = certificate2.Thumbprint.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
            if (!string.Equals(signerThumbprint, expectedThumbprint, StringComparison.Ordinal))
            {
                failure = "O certificado do executável não corresponde ao thumbprint fixado no build.";
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or SystemException or ArgumentException)
        {
            failure = $"A verificação Authenticode falhou ({ex.GetType().Name}).";
            return false;
        }
        finally
        {
            if (dataPointer != IntPtr.Zero)
            {
                var data = Marshal.PtrToStructure<WinTrustData>(dataPointer);
                if (data.StateData != IntPtr.Zero)
                {
                    data.StateAction = WtdStateActionClose;
                    Marshal.StructureToPtr(data, dataPointer, false);
                    Guid closeActionId = GenericVerifyV2;
                    _ = WinVerifyTrust(new IntPtr(-1), ref closeActionId, dataPointer);
                }
                Marshal.FreeHGlobal(dataPointer);
            }
            if (fileInfoPointer != IntPtr.Zero) Marshal.FreeHGlobal(fileInfoPointer);
            if (pathPointer != IntPtr.Zero) Marshal.FreeHGlobal(pathPointer);
        }
    }

    private static SecurityIdentifier CreateTrustedInstallerSid()
    {
        const string trustedInstallerSid = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
        try { return new SecurityIdentifier(trustedInstallerSid); }
        catch { /* extremely unlikely; still never null */ }
        try { return (SecurityIdentifier)new NTAccount("NT SERVICE", "TrustedInstaller").Translate(typeof(SecurityIdentifier)); }
        catch { return new SecurityIdentifier(trustedInstallerSid); }
    }

    private static TrustLease Reject(string reason) => new(false, reason, null);
    private static TrustLease RejectAndDispose(FileStream stream, string reason)
    {
        stream.Dispose();
        return Reject(reason);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint Size;
        public IntPtr FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustData
    {
        public uint Size;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr FileInfo;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProviderFlags;
        public uint UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid actionId, IntPtr trustData);
}
