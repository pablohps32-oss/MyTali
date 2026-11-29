using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.IO;
using System.Text;
using System.Text.Json;
using Thalita.Core;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class SignedUpdateManifestTests
{
    private const string Host = "updates.example.test";
    private const string Publisher = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    [Fact]
    public void Verify_AcceptsSignedP256ManifestAndReportsNewVersion()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        DateTimeOffset now = DateTimeOffset.Parse("2026-11-22T12:00:00Z");
        SignedUpdateManifest result = Verify(CreateEnvelope(key, ValidPayload(now.AddDays(1))), key, now);

        Assert.Equal("3.2.1", result.Version);
        Assert.True(result.IsUpdateAvailable);
        Assert.Equal(12345, result.SizeBytes);
        Assert.Equal(Publisher, result.PublisherThumbprint);
        Assert.Equal(Host, result.DownloadUri.Host);
    }

    [Fact]
    public void Verify_RejectsChangedSignature()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] envelope = CreateEnvelope(key, ValidPayload(DateTimeOffset.UtcNow.AddDays(1)));
        envelope[^4] ^= 0x5A;
        Assert.ThrowsAny<Exception>(() => SignedUpdateManifestVerifier.Verify(envelope, Policy(key), DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Verify_RejectsExpiredManifest()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<InvalidDataException>(() => Verify(CreateEnvelope(key, ValidPayload(DateTimeOffset.UtcNow.AddMinutes(-1))), key, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Verify_RejectsDowngradeAndUnsupportedMinimumVersion()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        DateTimeOffset expiry = DateTimeOffset.UtcNow.AddDays(1);
        Assert.Throws<InvalidDataException>(() => Verify(CreateEnvelope(key, ValidPayload(expiry, version: "3.1.9")), key, DateTimeOffset.UtcNow));
        Assert.Throws<InvalidDataException>(() => Verify(CreateEnvelope(key, ValidPayload(expiry, minimumVersion: "3.3.0")), key, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Verify_RejectsWrongHostAndPublisherThumbprint()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        DateTimeOffset expiry = DateTimeOffset.UtcNow.AddDays(1);
        Assert.Throws<InvalidDataException>(() => Verify(CreateEnvelope(key,
            ValidPayload(expiry, downloadUrl: "https://evil.example.test/setup.exe")), key, DateTimeOffset.UtcNow));
        Assert.Throws<InvalidDataException>(() => Verify(CreateEnvelope(key,
            ValidPayload(expiry, publisher: "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB")), key, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Verify_RejectsDuplicateAndUnknownJsonFieldsEvenWhenSigned()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        DateTimeOffset expiry = DateTimeOffset.UtcNow.AddDays(1);
        string duplicate = ValidPayloadJson(expiry).Replace("\"version\":\"3.2.1\",", "\"version\":\"3.2.1\",\"version\":\"3.2.1\",", StringComparison.Ordinal);
        string unknown = ValidPayloadJson(expiry).Replace("\"notes\":\"Release notes\"", "\"notes\":\"Release notes\",\"extra\":true", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => Verify(CreateEnvelope(key, Encoding.UTF8.GetBytes(duplicate)), key, DateTimeOffset.UtcNow));
        Assert.Throws<InvalidDataException>(() => Verify(CreateEnvelope(key, Encoding.UTF8.GetBytes(unknown)), key, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task CheckAsync_RejectsRedirectInsteadOfFollowingIt()
    {
        using var handler = new RedirectHandler();
        using var client = new SignedUpdateClient(new HttpClient(handler));
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        await Assert.ThrowsAsync<InvalidDataException>(() => client.CheckAsync(Policy(key), DateTimeOffset.UtcNow,
            TestContext.Current.CancellationToken));
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public void ValidateManifestUri_RequiresExactHttpsHostWithoutQueryOrFragment()
    {
        var hosts = new HashSet<string>(new[] { Host }, StringComparer.OrdinalIgnoreCase);
        Assert.Throws<InvalidDataException>(() => SignedUpdateManifestVerifier.ValidateManifestUri("http://updates.example.test/manifest.json", hosts));
        Assert.Throws<InvalidDataException>(() => SignedUpdateManifestVerifier.ValidateManifestUri("https://updates.example.test/manifest.json?token=x", hosts));
        Assert.Throws<InvalidDataException>(() => SignedUpdateManifestVerifier.ValidateManifestUri("https://sub.updates.example.test/manifest.json", hosts));
    }

    [Fact]
    public void InstallerTrustCheck_RejectsWrongFileHashBeforeAuthenticode()
    {
        string path = Path.Combine(AppContext.BaseDirectory, $"update-hash-{Guid.NewGuid():N}.exe");
        byte[] bytes = Encoding.ASCII.GetBytes("not a signed installer");
        try
        {
            File.WriteAllBytes(path, bytes);
            using BrokerExecutableTrustVerifier.TrustLease trust =
                BrokerExecutableTrustVerifier.VerifyDownloadedInstallerAndLock(path, new string('0', 64), Publisher);
            Assert.False(trust.Allowed);
            Assert.Contains("SHA-256", trust.Reason, StringComparison.Ordinal);
        }
        finally { try { File.Delete(path); } catch (IOException) { } }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void InstallerTrustCheck_RejectsUnsignedExecutable()
    {
        if (!OperatingSystem.IsWindows()) return;
        string path = Path.Combine(AppContext.BaseDirectory, $"update-signature-{Guid.NewGuid():N}.exe");
        byte[] bytes = Encoding.ASCII.GetBytes("not a PE image and not Authenticode signed");
        try
        {
            File.WriteAllBytes(path, bytes);
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            using BrokerExecutableTrustVerifier.TrustLease trust =
                BrokerExecutableTrustVerifier.VerifyDownloadedInstallerAndLock(path, hash, Publisher);
            Assert.False(trust.Allowed);
            Assert.NotEmpty(trust.Reason);
        }
        finally { try { File.Delete(path); } catch (IOException) { } }
    }

    private static SignedUpdateManifest Verify(byte[] envelope, ECDsa key, DateTimeOffset now) =>
        SignedUpdateManifestVerifier.Verify(envelope, Policy(key), now);

    private static SignedUpdateTrustPolicy Policy(ECDsa key) => new(
        $"https://{Host}/manifest.json",
        new HashSet<string>(new[] { Host }, StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, string>(StringComparer.Ordinal) { ["test-key"] = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) },
        "3.2.0", Publisher);

    private static byte[] CreateEnvelope(ECDsa key, byte[] payload)
    {
        byte[] signature = key.SignData(payload, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1,
            keyId = "test-key",
            payload = Convert.ToBase64String(payload),
            signature = Convert.ToBase64String(signature)
        });
    }

    private static byte[] ValidPayload(DateTimeOffset expiry, string version = "3.2.1",
        string minimumVersion = "3.2.0", string downloadUrl = "https://updates.example.test/MyTali_Setup.exe",
        string publisher = Publisher) => Encoding.UTF8.GetBytes(ValidPayloadJson(expiry, version, minimumVersion, downloadUrl, publisher));

    private static string ValidPayloadJson(DateTimeOffset expiry, string version = "3.2.1",
        string minimumVersion = "3.2.0", string downloadUrl = "https://updates.example.test/MyTali_Setup.exe",
        string publisher = Publisher) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        version,
        minimumVersion,
        sha256 = new string('B', 64),
        sizeBytes = 12345L,
        downloadUrl,
        expiresUtc = expiry.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
        publisherThumbprint = publisher,
        notes = "Release notes"
    });

    private sealed class RedirectHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            var response = new HttpResponseMessage(HttpStatusCode.Found)
            {
                RequestMessage = request,
                Headers = { Location = new Uri("https://other.example.test/manifest.json") }
            };
            return Task.FromResult(response);
        }
    }
}
