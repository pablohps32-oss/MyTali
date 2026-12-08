using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Thalita.Core;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class GitHubUpdateTests
{
    [Theory]
    [InlineData("3.2.3-beta.1", "3.2.3-beta.2")]
    [InlineData("3.2.3-beta.9", "3.2.3-beta.10")]
    [InlineData("3.2.3-beta.10", "3.2.3-rc.1")]
    [InlineData("3.2.3-rc.1", "3.2.3")]
    [InlineData("3.2.3", "3.2.4-beta.1")]
    public void Versions_ComparePrereleasePrecedence(string older, string newer)
    {
        Assert.True(ReleaseVersion.TryParse(older, out var a)); Assert.True(ReleaseVersion.TryParse(newer, out var b));
        Assert.True(a.CompareTo(b) < 0); Assert.True(b.CompareTo(a) > 0);
    }
    [Theory]
    [InlineData("03.2.3")][InlineData("3.2")][InlineData("3.2.3-beta.01")][InlineData("3.2.3-")][InlineData("3.2.3+")][InlineData("3.2.3 beta")]
    public void Versions_RejectAmbiguousInput(string text) => Assert.False(ReleaseVersion.TryParse(text, out _));

    [Fact]
    public void Catalog_SeparatesChannelsAndIgnoresDraftsDowngradesAndWrongAssets()
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new[] { Entry("3.2.4-beta.1", true), Entry("3.2.3", false), Entry("9.0.0", false, draft: true), Entry("8.0.0", false, wrongHost: true), Entry("3.2.1", false) });
        Assert.Equal("3.2.3", GitHubUpdateCatalog.Select(json, "3.2.2", "stable")!.Version);
        Assert.Equal("3.2.4-beta.1", GitHubUpdateCatalog.Select(json, "3.2.2", "beta")!.Version);
        Assert.Null(GitHubUpdateCatalog.Select(json, "3.2.3", "stable"));
    }
    [Theory]
    [InlineData("3.2.3-beta.3", false, "3.2.3-beta.4", null)]
    [InlineData("3.2.3-beta.3", true, null, "3.2.3")]
    [InlineData("3.2.2", false, null, null)]
    public void Catalog_AdvisesInstalledBetaAboutOtherChannelWithoutOfferingInstallation(
        string installed, bool publishStable, string? expectedBeta, string? expectedRelease)
    {
        var entries = new List<object> { Entry("3.2.3-beta.4", true), Entry("3.2.3-beta.5", true, wrongHost: true) };
        if (publishStable) entries.Add(Entry("3.2.3", false));

        var availability = GitHubUpdateCatalog.SelectAvailability(JsonSerializer.SerializeToUtf8Bytes(entries), installed, "stable");

        Assert.Equal(expectedBeta, availability.NewerBetaVersion);
        Assert.Equal(expectedRelease, availability.Release?.Version);
    }

    [Fact]
    public void Catalog_OffersStableAfterSameCoreBetaAndOrdersByVersion()
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new[] { Entry("3.2.3-beta.2", true), Entry("3.2.3", false), Entry("3.2.3-beta.1", true) });
        var result = GitHubUpdateCatalog.Select(json, "3.2.3-beta.1", "beta");
        Assert.Equal("3.2.3", result!.Version); Assert.NotNull(result.Manifest);
    }
    [Fact]
    public void Catalog_DoesNotPromoteBetaMarkedAsStable()
    {
        Assert.Null(GitHubUpdateCatalog.Select(JsonSerializer.SerializeToUtf8Bytes(new[] { Entry("9.0.0-beta.1", false) }), "3.2.3", "stable"));
    }
    [Fact]
    public void Preferences_DefaultToManualStableAndRateLimitOptedInChecks()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.False(UpdatePreferencesStore.ShouldCheck(new(), now));
        Assert.True(UpdatePreferencesStore.ShouldCheck(new(CheckAutomatically: true), now));
        Assert.False(UpdatePreferencesStore.ShouldCheck(new(CheckAutomatically: true, LastCheckUtc: now.AddHours(-23)), now));
        Assert.True(UpdatePreferencesStore.ShouldCheck(new(CheckAutomatically: true, LastCheckUtc: now.AddHours(-25)), now));
    }
    [Theory]
    [InlineData("https://release-assets.githubusercontent.com/a?token=short-lived", true)]
    [InlineData("https://objects.githubusercontent.com/a?token=x", true)]
    [InlineData("http://release-assets.githubusercontent.com/a", false)]
    [InlineData("https://release-assets.githubusercontent.com.evil.test/a", false)]
    [InlineData("https://user@release-assets.githubusercontent.com/a", false)]
    [InlineData("https://127.0.0.1/a", false)]
    [InlineData("https://release-assets.githubusercontent.com:444/a", false)]
    [InlineData("https://release-assets.githubusercontent.com/a#fragment", false)]
    public void Redirects_RestrictExactCdnHostsAndHttps(string value, bool expected) => Assert.Equal(expected, SignedUpdateClient.IsAllowedGitHubRedirect(new Uri(value)));

    [Fact]
    public async Task SignedFeed_FollowsOfficialCdnAndValidatesBetaAndPublisherTransition()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        string url = "https://github.com/pablohps32-oss/MyTali/releases/download/v3.2.3-beta.2/update-manifest.json";
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 1, version = "3.2.3-beta.2", minimumVersion = "3.2.0", sha256 = new string('C', 64), sizeBytes = 12345, downloadUrl = "https://github.com/pablohps32-oss/MyTali/releases/download/v3.2.3-beta.2/MyTali-Setup-x64.exe", expiresUtc = now.AddDays(2).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), publisherThumbprint = new string('B',40), notes = "Beta" });
        byte[] envelope = JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 1, keyId = "test", payload = Convert.ToBase64String(payload), signature = Convert.ToBase64String(key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) });
        var policy = new SignedUpdateTrustPolicy(url, new HashSet<string>{"github.com"}, new Dictionary<string,string>{{"test",Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())}}, "3.2.3-beta.1", new string('A',40), "beta", new HashSet<string>{new string('B',40)});
        using var handler = new FeedHandler(envelope);
        using var client = new SignedUpdateClient(new HttpClient(handler));
        var result = await client.CheckAsync(policy, now, TestContext.Current.CancellationToken);
        Assert.True(result.IsUpdateAvailable); Assert.Equal(2, handler.Calls);
        Assert.Throws<InvalidDataException>(() => SignedUpdateManifestVerifier.Verify(envelope, policy with { Channel = "stable" }, now));
        Assert.Throws<InvalidDataException>(() => SignedUpdateManifestVerifier.Verify(envelope, policy with { AdditionalPublisherThumbprints = null }, now));
    }
    [Fact]
    public async Task SignedFeed_RejectsRedirectLoops()
    {
        using var handler = new FeedHandler([], loop: true);
        using var client = new SignedUpdateClient(new HttpClient(handler));
        var policy = new SignedUpdateTrustPolicy("https://github.com/pablohps32-oss/MyTali/releases/download/v3.2.3/update-manifest.json", new HashSet<string>{"github.com"}, new Dictionary<string,string>(), "3.2.2", new string('A',40));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.CheckAsync(policy, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken));
        Assert.Equal(4, handler.Calls);
    }
    private static object Entry(string version, bool pre, bool draft = false, bool wrongHost = false) => new
    {
        tag_name = "v" + version, prerelease = pre, draft, body = "Notes",
        assets = new[] { new { name = "MyTali-Setup-x64.exe", size = 12345, browser_download_url = $"https://{(wrongHost ? "evil.test" : "github.com")}/pablohps32-oss/MyTali/releases/download/v{version}/MyTali-Setup-x64.exe" }, new { name = "update-manifest.json", size = 1000, browser_download_url = $"https://github.com/pablohps32-oss/MyTali/releases/download/v{version}/update-manifest.json" } }
    };
    private sealed class FeedHandler(byte[] envelope, bool loop = false) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(loop || Calls == 1 ? new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://release-assets.githubusercontent.com/asset?token=x") } } : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(envelope) });
        }
    }
}
