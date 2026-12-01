using System.Globalization;
using System.Net;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;

namespace Thalita.Core;

public sealed record SignedUpdateTrustPolicy(
    string ManifestUrl,
    IReadOnlySet<string> AllowedHosts,
    IReadOnlyDictionary<string, string> PublicKeysById,
    string CurrentVersion,
    string ExpectedPublisherThumbprint,
    string Channel = "stable",
    IReadOnlySet<string>? AdditionalPublisherThumbprints = null);

public sealed record SignedUpdateManifest(
    string Version,
    string MinimumVersion,
    string Sha256,
    long SizeBytes,
    Uri DownloadUri,
    DateTimeOffset ExpiresUtc,
    string PublisherThumbprint,
    string Notes,
    bool IsUpdateAvailable);

/// <summary>Strict, network-free validation for the user's explicitly requested update check.</summary>
public static class SignedUpdateManifestVerifier
{
    public const int MaximumEnvelopeBytes = 128 * 1024;
    public const int MaximumPayloadBytes = 64 * 1024;
    public const long MaximumInstallerBytes = 1024L * 1024 * 1024;
    private const string P256Oid = "1.2.840.10045.3.1.7";

    public static SignedUpdateManifest Verify(ReadOnlySpan<byte> envelopeBytes,
        SignedUpdateTrustPolicy policy, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (envelopeBytes.Length is <= 0 or > MaximumEnvelopeBytes)
            throw new InvalidDataException("O manifesto excede o limite permitido ou está vazio.");
        if (!ReleaseVersion.TryParse(policy.CurrentVersion, out ReleaseVersion? current))
            throw new InvalidDataException("A versão atual do aplicativo está inválida.");
        if (!TryNormalizeThumbprint(policy.ExpectedPublisherThumbprint, out string expectedPublisher))
            throw new InvalidDataException("O thumbprint do instalador não está configurado corretamente.");

        using JsonDocument envelope = JsonDocument.Parse(envelopeBytes.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
        JsonElement root = envelope.RootElement;
        RequireExactFields(root, "schemaVersion", "keyId", "payload", "signature");
        if (root.GetProperty("schemaVersion").GetInt32() != 1)
            throw new InvalidDataException("Versão do envelope de atualização não suportada.");
        string keyId = RequiredString(root, "keyId", 64);
        string payloadEncoded = RequiredString(root, "payload", MaximumPayloadBytes * 2);
        string signatureEncoded = RequiredString(root, "signature", 256);
        if (!policy.PublicKeysById.TryGetValue(keyId, out string? publicKeyBase64) || string.IsNullOrWhiteSpace(publicKeyBase64))
            throw new InvalidDataException("O identificador da chave de assinatura não é confiável.");

        byte[] payloadBytes;
        byte[] signature;
        byte[] publicKey;
        try
        {
            payloadBytes = Convert.FromBase64String(payloadEncoded);
            signature = Convert.FromBase64String(signatureEncoded);
            publicKey = Convert.FromBase64String(publicKeyBase64);
        }
        catch (FormatException ex) { throw new InvalidDataException("O envelope contém Base64 inválido.", ex); }
        if (payloadBytes.Length is <= 0 or > MaximumPayloadBytes || signature.Length != 64)
            throw new InvalidDataException("O payload ou a assinatura têm tamanho inválido.");

        using (ECDsa verifier = ECDsa.Create())
        {
            verifier.ImportSubjectPublicKeyInfo(publicKey, out int bytesRead);
            if (bytesRead != publicKey.Length || verifier.KeySize != 256 ||
                verifier.ExportParameters(false).Curve.Oid.Value != P256Oid)
                throw new InvalidDataException("A chave pública não é uma chave ECDSA P-256 válida.");
            if (!verifier.VerifyData(payloadBytes, signature, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                throw new InvalidDataException("A assinatura do manifesto não confere.");
        }

        using JsonDocument payload = JsonDocument.Parse(payloadBytes, new JsonDocumentOptions { MaxDepth = 8 });
        JsonElement data = payload.RootElement;
        RequireExactFields(data, "schemaVersion", "version", "minimumVersion", "sha256", "sizeBytes",
            "downloadUrl", "expiresUtc", "publisherThumbprint", "notes");
        if (data.GetProperty("schemaVersion").GetInt32() != 1)
            throw new InvalidDataException("Versão do payload de atualização não suportada.");

        string versionText = RequiredString(data, "version", 128);
        string minimumText = RequiredString(data, "minimumVersion", 128);
        if (!ReleaseVersion.TryParse(versionText, out ReleaseVersion? target) || !ReleaseVersion.TryParse(minimumText, out ReleaseVersion? minimum))
            throw new InvalidDataException("O manifesto contém uma versão inválida.");
        if (policy.Channel is not ("stable" or "beta") || (target.IsPrerelease && policy.Channel != "beta"))
            throw new InvalidDataException("Esta versão não pertence ao canal selecionado.");
        if (target.CompareTo(current) < 0)
            throw new InvalidDataException("O manifesto tenta instalar uma versão anterior à atual.");
        if (minimum.CompareTo(current) > 0)
            throw new InvalidDataException("Esta atualização exige uma versão intermediária do aplicativo.");

        string hash = RequiredString(data, "sha256", 64).ToUpperInvariant();
        if (hash.Length != 64 || hash.Any(ch => !Uri.IsHexDigit(ch)))
            throw new InvalidDataException("O SHA-256 do instalador é inválido.");
        long sizeBytes = data.GetProperty("sizeBytes").GetInt64();
        if (sizeBytes is <= 0 or > MaximumInstallerBytes)
            throw new InvalidDataException("O tamanho do instalador está fora do limite permitido.");

        Uri downloadUri = ValidateHttpsUrl(RequiredString(data, "downloadUrl", 2048), policy.AllowedHosts);
        string publisher = NormalizeThumbprint(RequiredString(data, "publisherThumbprint", 80));
        if (!string.Equals(publisher, expectedPublisher, StringComparison.Ordinal) &&
            !(policy.AdditionalPublisherThumbprints?.Any(item =>
                TryNormalizeThumbprint(item, out string normalized) && normalized == publisher) ?? false))
            throw new InvalidDataException("O manifesto não corresponde ao thumbprint Authenticode fixado no aplicativo.");
        string expiryText = RequiredString(data, "expiresUtc", 64);
        if (!DateTimeOffset.TryParse(expiryText, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset expires) ||
            !expiryText.EndsWith("Z", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A validade do manifesto deve estar expressa em UTC com sufixo Z.");
        if (expires <= nowUtc.ToUniversalTime())
            throw new InvalidDataException("O manifesto de atualização expirou.");
        string notes = RequiredString(data, "notes", 2048, allowEmpty: true);

        return new SignedUpdateManifest(versionText, minimumText, hash, sizeBytes, downloadUri,
            expires, publisher, notes, target.CompareTo(current) > 0);
    }

    public static Uri ValidateManifestUri(string value, IReadOnlySet<string> allowedHosts) =>
        ValidateHttpsUrl(value, allowedHosts);

    private static Uri ValidateHttpsUrl(string value, IReadOnlySet<string> allowedHosts)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment) ||
            !string.IsNullOrEmpty(uri.Query) || uri.Port != 443 || IPAddress.TryParse(uri.Host, out _) ||
            allowedHosts is null || !allowedHosts.Contains(uri.IdnHost))
            throw new InvalidDataException("A URL deve usar HTTPS na porta 443 e um host exato permitido pelo build.");
        return uri;
    }

    private static void RequireExactFields(JsonElement element, params string[] expected)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Objeto JSON esperado.");
        var actual = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
            if (!actual.Add(property.Name)) throw new InvalidDataException("Campo JSON duplicado no manifesto.");
        if (!actual.SetEquals(expected)) throw new InvalidDataException("O manifesto contém campos ausentes ou desconhecidos.");
    }

    private static string RequiredString(JsonElement parent, string name, int maxLength, bool allowEmpty = false)
    {
        JsonElement value = parent.GetProperty(name);
        if (value.ValueKind != JsonValueKind.String) throw new InvalidDataException($"Campo '{name}' deve ser texto.");
        string result = value.GetString() ?? string.Empty;
        if ((!allowEmpty && string.IsNullOrWhiteSpace(result)) || result.Length > maxLength ||
            result.Any(char.IsControl))
            throw new InvalidDataException($"Campo '{name}' está vazio, excede o limite ou contém controles.");
        return result;
    }

    private static bool TryParseVersion(string value, [NotNullWhen(true)] out Version? version)
    {
        version = null;
        string[] parts = value.Split('.');
        return parts.Length == 3 && parts.All(part => int.TryParse(part, NumberStyles.None,
                   CultureInfo.InvariantCulture, out int component) && component >= 0) &&
               Version.TryParse(value, out version);
    }

    private static string NormalizeThumbprint(string value)
    {
        if (!TryNormalizeThumbprint(value, out string normalized))
            throw new InvalidDataException("O thumbprint Authenticode do manifesto é inválido.");
        return normalized;
    }

    private static bool TryNormalizeThumbprint(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return false;
        string candidate = value.Trim().Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace(":", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();
        if (candidate.Length != 40 || candidate.Any(ch => !Uri.IsHexDigit(ch))) return false;
        normalized = candidate;
        return true;
    }
}
