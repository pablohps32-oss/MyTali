using System.Net;
using System.Net.Http;
using System.Text.Json;
using Thalita.Core;

namespace Thalita.WindowsIntegration;

public sealed record GitHubUpdateRelease(string Version, Uri ReleasePage, Uri Installer, Uri? Manifest, long InstallerBytes, string Notes);
public sealed record GitHubUpdateAvailability(GitHubUpdateRelease? Release, string? NewerBetaVersion);

/// <summary>Public discovery is informational. Only a separately signed manifest can authorize an installer.</summary>
public sealed class GitHubUpdateCatalog : IDisposable
{
    public const string Repository = "pablohps32-oss/MyTali";
    public const string ApiUrl = "https://api.github.com/repos/" + Repository + "/releases?per_page=30";
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    public GitHubUpdateCatalog() : this(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) }, true) { }
    public GitHubUpdateCatalog(HttpClient client, bool ownsClient = false) { _client = client; _ownsClient = ownsClient; }
    public async Task<GitHubUpdateRelease?> CheckAsync(string currentVersion, string channel, CancellationToken cancellationToken = default) =>
        (await CheckAvailabilityAsync(currentVersion, channel, cancellationToken).ConfigureAwait(false)).Release;

    public async Task<GitHubUpdateAvailability> CheckAvailabilityAsync(string currentVersion, string channel, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiUrl);
        request.Headers.UserAgent.ParseAdd("MyTali-UpdateCheck/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using HttpResponseMessage response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if ((int)response.StatusCode is >= 300 and < 400) throw new InvalidDataException("A consulta de versões não aceita redirecionamentos.");
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) throw new HttpRequestException("O GitHub limitou as consultas. Tente novamente mais tarde.");
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > 512 * 1024) throw new InvalidDataException("Catálogo de versões muito grande.");
        using Stream input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var bytes = new MemoryStream();
        byte[] buffer = new byte[16384]; int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (bytes.Length + read > 512 * 1024) throw new InvalidDataException("Catálogo de versões muito grande.");
            bytes.Write(buffer, 0, read);
        }
        return SelectAvailability(bytes.ToArray(), currentVersion, channel);
    }
    public static GitHubUpdateRelease? Select(byte[] json, string currentVersion, string channel) =>
        SelectAvailability(json, currentVersion, channel).Release;

    public static GitHubUpdateAvailability SelectAvailability(byte[] json, string currentVersion, string channel)
    {
        if (!ReleaseVersion.TryParse(currentVersion, out var current)) throw new InvalidDataException("Versão instalada inválida.");
        if (channel is not ("stable" or "beta") || json.Length > 512 * 1024) throw new InvalidDataException("Canal ou catálogo inválido.");
        using JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Lista de versões esperada.");
        var candidates = new List<(ReleaseVersion Version, GitHubUpdateRelease Release)>();
        foreach (var release in doc.RootElement.EnumerateArray().Take(30))
        {
            if (!release.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False) continue;
            string? tag = release.GetProperty("tag_name").GetString();
            if (tag is null || !tag.StartsWith('v') || !ReleaseVersion.TryParse(tag[1..], out var version) || version.CompareTo(current) <= 0) continue;
            bool pre = release.GetProperty("prerelease").GetBoolean();
            if (pre != version.IsPrerelease) continue;
            Uri page = new($"https://github.com/{Repository}/releases/tag/{tag}");
            Uri? installer = null, manifest = null; long size = 0;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                string? name = asset.GetProperty("name").GetString();
                if (name is not ("MyTali-Setup-x64.exe" or "update-manifest.json")) continue;
                if (!Uri.TryCreate(asset.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out Uri? uri) ||
                    uri.AbsoluteUri != $"https://github.com/{Repository}/releases/download/{tag}/{name}") continue;
                if (name == "MyTali-Setup-x64.exe") { installer = uri; size = asset.GetProperty("size").GetInt64(); }
                else manifest = uri;
            }
            if (installer is null || size is <= 0 or > SignedUpdateManifestVerifier.MaximumInstallerBytes) continue;
            string notes = release.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
            notes = new string(notes.Take(4000).Where(c => !char.IsControl(c) || c is '\n' or '\r' or '\t').ToArray());
            candidates.Add((version, new(version.ToString(), page, installer, manifest, size, notes)));
        }
        var ordered = candidates.OrderByDescending(candidate => candidate.Version).ToArray();
        var releaseInChannel = ordered.FirstOrDefault(candidate => channel == "beta" || !candidate.Version.IsPrerelease).Release;
        var newerBeta = releaseInChannel is null && channel == "stable" && current.IsPrerelease
            ? ordered.FirstOrDefault(candidate => candidate.Version.IsPrerelease).Release?.Version
            : null;
        return new(releaseInChannel, newerBeta);
    }
    public void Dispose() { if (_ownsClient) _client.Dispose(); }
}
