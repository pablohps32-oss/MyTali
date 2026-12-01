using System.Security.Cryptography;
using System.Text.Json;
using Thalita.Core;

const string keyName = "MyTali.UpdateManifest.v1";
if (args.Length < 2) throw new ArgumentException("key-info OUTPUT | sign-manifest PAYLOAD OUTPUT KEY_ID | verify-manifest ENVELOPE TRUST CURRENT_VERSION");
if (args[0] == "verify-manifest")
{
    if (args.Length != 4) throw new ArgumentException("verify-manifest ENVELOPE TRUST CURRENT_VERSION");
    using var trust = JsonDocument.Parse(File.ReadAllText(args[2]));
    var root = trust.RootElement;
    var policy = new SignedUpdateTrustPolicy("https://github.com/pablohps32-oss/MyTali/releases", new HashSet<string>{"github.com"},
        new Dictionary<string,string>{{root.GetProperty("KeyId").GetString()!,root.GetProperty("PublicKeySpki").GetString()!}},args[3],root.GetProperty("PublisherThumbprint").GetString()!,"beta");
    var result = SignedUpdateManifestVerifier.Verify(File.ReadAllBytes(args[1]), policy, DateTimeOffset.UtcNow);
    Console.WriteLine(JsonSerializer.Serialize(new { manifestVerified = true, result.Version, result.Sha256, result.SizeBytes, url = result.DownloadUri.AbsoluteUri }));
    return 0;
}
if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Local signing requires Windows CNG.");
if (args[0] is not ("key-info" or "sign-manifest")) throw new ArgumentException("Unknown command");
if (!CngKey.Exists(keyName))
{
    if (args[0] != "key-info") throw new InvalidOperationException("Create the local nonexportable manifest key first.");
    using var created = CngKey.Create(CngAlgorithm.ECDsaP256, keyName, new CngKeyCreationParameters
    {
        Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider,
        ExportPolicy = CngExportPolicies.None, KeyUsage = CngKeyUsages.Signing
    });
}
using var key = CngKey.Open(keyName);
if (key.ExportPolicy != CngExportPolicies.None || key.Algorithm.Algorithm != CngAlgorithm.ECDsaP256.Algorithm) throw new InvalidOperationException("Unexpected signing key policy.");
using var signer = new ECDsaCng(key);
byte[] publicKey = signer.ExportSubjectPublicKeyInfo();
string id = "mytali-" + Convert.ToHexString(SHA256.HashData(publicKey))[..16].ToLowerInvariant();
if (args[0] == "key-info")
{
    File.WriteAllText(args[1], JsonSerializer.Serialize(new { KeyId = id, PublicKeySpki = Convert.ToBase64String(publicKey), KeyName = keyName, PrivateKeyExported = false }));
    Console.WriteLine("Manifest key ready; only the public descriptor was written.");
    return 0;
}
if (args.Length != 4 || id != args[3]) throw new InvalidOperationException("Signing key differs from the key embedded in this build.");
byte[] payload = System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(args[1]));
using var data = JsonDocument.Parse(payload);
string publisher = data.RootElement.GetProperty("publisherThumbprint").GetString()!;
byte[] envelope = JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 1, keyId = id, payload = Convert.ToBase64String(payload), signature = Convert.ToBase64String(signer.SignData(payload,HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) });
var verifyPolicy = new SignedUpdateTrustPolicy("https://github.com/pablohps32-oss/MyTali/releases", new HashSet<string>{"github.com"},new Dictionary<string,string>{{id,Convert.ToBase64String(publicKey)}},data.RootElement.GetProperty("minimumVersion").GetString()!,publisher,"beta");
_ = SignedUpdateManifestVerifier.Verify(envelope,verifyPolicy,DateTimeOffset.UtcNow);
File.WriteAllBytes(args[2],envelope);
Console.WriteLine("Signed manifest written and verified. No private key exported.");
return 0;
