using System.Net;
using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Thalita.Core;

namespace Thalita.WindowsIntegration;

public sealed record UpdateDownloadProgress(long ReceivedBytes, long TotalBytes);

public sealed class VerifiedUpdateInstaller : IDisposable
{
    private readonly BrokerExecutableTrustVerifier.TrustLease _trustLease;

    internal VerifiedUpdateInstaller(string path, BrokerExecutableTrustVerifier.TrustLease trustLease)
    {
        InstallerPath = path;
        _trustLease = trustLease;
    }

    public string InstallerPath { get; }
    public void Dispose() => _trustLease.Dispose();

    public void DeleteAfterTrustLeaseIsReleased()
    {
        Dispose();
        try { File.Delete(InstallerPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Performs network work only when explicitly invoked by the About screen.</summary>
public sealed class SignedUpdateClient : IDisposable
{
    private const int MaximumManifestBytes = SignedUpdateManifestVerifier.MaximumEnvelopeBytes;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;

    public SignedUpdateClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None
        };
        _httpClient = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromMinutes(3)
        };
        _ownsClient = true;
    }

    public SignedUpdateClient(HttpClient testClient)
    {
        _httpClient = testClient ?? throw new ArgumentNullException(nameof(testClient));
        _ownsClient = false;
    }

    public async Task<SignedUpdateManifest> CheckAsync(SignedUpdateTrustPolicy policy,
        DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        Uri manifestUri = SignedUpdateManifestVerifier.ValidateManifestUri(policy.ManifestUrl, policy.AllowedHosts);
        using HttpResponseMessage response = await SendAsync(manifestUri, "application/json", cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        byte[] body = await ReadBoundedAsync(response.Content, MaximumManifestBytes, cancellationToken).ConfigureAwait(false);
        return SignedUpdateManifestVerifier.Verify(body, policy, nowUtc);
    }

    public async Task<VerifiedUpdateInstaller> DownloadAndVerifyAsync(SignedUpdateManifest manifest,
        IReadOnlySet<string> allowedHosts, CancellationToken cancellationToken = default,
        IProgress<UpdateDownloadProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        _ = SignedUpdateManifestVerifier.ValidateManifestUri(manifest.DownloadUri.AbsoluteUri, allowedHosts);
        if (!manifest.IsUpdateAvailable || manifest.SizeBytes is <= 0 or > SignedUpdateManifestVerifier.MaximumInstallerBytes ||
            manifest.Sha256.Length != 64 || manifest.Sha256.Any(ch => !Uri.IsHexDigit(ch)))
            throw new InvalidDataException("Os dados do instalador não passaram pela validação local.");
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("A atualização de desktop só é suportada no Windows.");

        string stagingDirectory = CreateProtectedStagingDirectory();
        string installerPath = Path.Combine(stagingDirectory, $"MyTali-Setup-{Guid.NewGuid():N}.exe");
        try
        {
            using HttpResponseMessage response = await SendAsync(manifest.DownloadUri, "application/octet-stream", cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long reportedLength && reportedLength != manifest.SizeBytes)
                throw new InvalidDataException("O tamanho recebido não corresponde ao manifesto assinado.");

            await using (var destination = new FileStream(installerPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
            await using (Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            {
                byte[] buffer = new byte[64 * 1024];
                long total = 0;
                while (true)
                {
                    int read = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;
                    total = checked(total + read);
                    if (total > manifest.SizeBytes || total > SignedUpdateManifestVerifier.MaximumInstallerBytes)
                        throw new InvalidDataException("O download excedeu o tamanho assinado ou o limite local.");
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    progress?.Report(new(total, manifest.SizeBytes));
                }
                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
                destination.Flush(flushToDisk: true);
                if (total != manifest.SizeBytes)
                    throw new InvalidDataException("O download terminou com tamanho diferente do manifesto.");
            }

            ApplyFileAcl(installerPath);
            BrokerExecutableTrustVerifier.TrustLease trust =
                BrokerExecutableTrustVerifier.VerifyDownloadedInstallerAndLock(installerPath,
                    manifest.Sha256, manifest.PublisherThumbprint);
            if (!trust.Allowed) throw new InvalidDataException(trust.Reason);
            return new VerifiedUpdateInstaller(installerPath, trust);
        }
        catch
        {
            try { File.Delete(installerPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    public void Dispose()
    {
        if (_ownsClient) _httpClient.Dispose();
    }

    private async Task<HttpResponseMessage> SendAsync(Uri original, string accept, CancellationToken cancellationToken)
    {
        Uri current = original;
        bool githubAsset = IsProjectReleaseAsset(original);
        for (int hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.Accept.ParseAdd(accept);
            request.Headers.UserAgent.ParseAdd("MyTali-UpdateCheck/1.0");
            HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if ((int)response.StatusCode is < 300 or >= 400) return response;
            Uri? location = response.Headers.Location;
            int status = (int)response.StatusCode;
            response.Dispose();
            if (!githubAsset || hop >= 3 || status is not (301 or 302 or 303 or 307 or 308) ||
                location is null || !location.IsAbsoluteUri || !IsAllowedGitHubRedirect(location))
                throw new InvalidDataException("Redirecionamento de atualização não autorizado.");
            current = location;
        }
    }

    public static bool IsProjectReleaseAsset(Uri uri)
    {
        if (!SafeHttps(uri) || uri.Host != "github.com" || uri.Query.Length != 0) return false;
        string prefix = "/" + GitHubUpdateCatalog.Repository + "/releases/download/";
        if (!uri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal)) return false;
        string[] parts = uri.AbsolutePath[prefix.Length..].Split('/');
        return parts.Length == 2 && parts[0].StartsWith('v') && ReleaseVersion.TryParse(parts[0][1..], out _) &&
            parts[1] is "MyTali-Setup-x64.exe" or "update-manifest.json";
    }

    // GitHub's CDN URLs contain short-lived signed query parameters. They are never persisted as feed URLs.
    public static bool IsAllowedGitHubRedirect(Uri uri) => SafeHttps(uri) &&
        uri.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";
    private static bool SafeHttps(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == "https" && uri.Port == 443 &&
        uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && !IPAddress.TryParse(uri.IdnHost, out _);

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, int maximumBytes, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long length && (length <= 0 || length > maximumBytes))
            throw new InvalidDataException("O manifesto excede o tamanho permitido ou está vazio.");
        await using Stream source = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        byte[] buffer = new byte[8192];
        while (true)
        {
            int read = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            if (output.Length + read > maximumBytes)
                throw new InvalidDataException("O manifesto excede o tamanho permitido.");
            output.Write(buffer, 0, read);
        }
        if (output.Length == 0) throw new InvalidDataException("O servidor retornou um manifesto vazio.");
        return output.ToArray();
    }

    private static string CreateProtectedStagingDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData)) throw new UnauthorizedAccessException("LocalAppData não está disponível.");
        string root = Path.GetFullPath(Path.Combine(localAppData, "ProjectThalita", "updates"));
        Directory.CreateDirectory(root);
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException("A pasta temporária de atualização não pode ser um link.");

        SecurityIdentifier userSid = WindowsIdentity.GetCurrent().User ??
            throw new UnauthorizedAccessException("Não foi possível identificar o usuário atual.");
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const FileSystemRights fullControl = FileSystemRights.FullControl;
        const InheritanceFlags inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(userSid, fullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), fullControl, inheritance,
            PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), fullControl, inheritance,
            PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(root).SetAccessControl(security);
        return root;
    }

    private static void ApplyFileAcl(string path)
    {
        SecurityIdentifier userSid = WindowsIdentity.GetCurrent().User ??
            throw new UnauthorizedAccessException("Não foi possível identificar o usuário atual.");
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(userSid, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(security);
    }
}
