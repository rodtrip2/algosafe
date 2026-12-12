using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Algosafe.Core.Crypto;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Keys;

/// <summary>
/// Protection par une clé RSA qui ne quitte pas son matériel (puce TPM, clé de sécurité) : une clé AES aléatoire chiffre
/// le secret (AES-256-GCM) et la clé RSA chiffre cette clé AES. Seul le matériel peut la rouvrir.
/// Format : « ALP1 » | longueur (2 octets) | clé AES chiffrée par RSA | secret scellé.
/// </summary>
public abstract class RsaKeyProtection : ILocalKeyProtection
{
    private static readonly byte[] Magic = "ALP1"u8.ToArray();

    public abstract string Kind { get; }
    protected abstract RSAEncryptionPadding Padding { get; }
    protected abstract RSA OpenPublic();

    /// <summary>Clé privée (peut demander un code PIN ou la présence de la clé de sécurité).</summary>
    protected abstract RSA OpenPrivate();

    private byte[] Aad => Primitives.Concat(Magic, Encoding.UTF8.GetBytes(Kind));

    public byte[] Protect(ReadOnlySpan<byte> secret)
    {
        var aes = Primitives.RandomKey();
        try
        {
            byte[] wrapped;
            using (var rsa = OpenPublic()) wrapped = rsa.Encrypt(aes, Padding);
            var sealedSecret = Primitives.Seal(aes, secret, Aad);
            var blob = new byte[Magic.Length + 2 + wrapped.Length + sealedSecret.Length];
            Magic.CopyTo(blob, 0);
            BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(Magic.Length), (ushort)wrapped.Length);
            wrapped.CopyTo(blob, Magic.Length + 2);
            sealedSecret.CopyTo(blob, Magic.Length + 2 + wrapped.Length);
            return blob;
        }
        finally { CryptographicOperations.ZeroMemory(aes); }
    }

    public byte[] Unprotect(byte[] blob)
    {
        if (!blob.AsSpan().StartsWith(Magic) || blob.Length < Magic.Length + 2) throw new InvalidDataException(T("Clé protégée illisible.", "Unreadable protected key."));
        int len = BinaryPrimitives.ReadUInt16BigEndian(blob.AsSpan(Magic.Length));
        int start = Magic.Length + 2;
        if (blob.Length < start + len + Primitives.NonceSize + Primitives.TagSize) throw new InvalidDataException(T("Clé protégée illisible.", "Unreadable protected key."));
        byte[]? aes = null;
        try
        {
            using (var rsa = OpenPrivate()) aes = rsa.Decrypt(blob.AsSpan(start, len).ToArray(), Padding);
            return Primitives.Open(aes, blob.AsSpan(start + len), Aad);
        }
        catch (CryptographicException ex) { throw new UnauthorizedAccessException(T($"La protection « {Kind} » ne s'ouvre pas : {ex.Message}", $"The \"{Kind}\" protection does not open: {ex.Message}"), ex); }
        finally { if (aes is not null) CryptographicOperations.ZeroMemory(aes); }
    }
}

/// <summary>
/// Protection par une clé ECDH (P-256 ou P-384) qui ne quitte pas son matériel (revue du 12/12, F1 : remplace RSA OAEP-SHA1 et
/// PKCS#1 v1.5) : une clé éphémère fait un échange ECDH avec la clé du matériel, la clé AES en est dérivée (SHA-256 sur le
/// secret partagé, par le matériel lui-même) et chiffre le secret (AES-256-GCM).
/// Format : « ALP2 » | longueur (2 octets) | clé publique éphémère (SubjectPublicKeyInfo) | secret scellé.
/// </summary>
public abstract class EcdhKeyProtection : ILocalKeyProtection
{
    private static readonly byte[] Magic = "ALP2"u8.ToArray();
    private static readonly byte[] Label = "ALGS-protection-ecdh-v1"u8.ToArray();

    public abstract string Kind { get; }

    /// <summary>Clé du matériel, dont seule la partie publique sert (aucun code PIN).</summary>
    protected abstract ECDiffieHellman OpenPublic();

    /// <summary>Clé privée (peut demander un code PIN ou la présence de la clé de sécurité).</summary>
    protected abstract ECDiffieHellman OpenPrivate();

    private byte[] Aad => Primitives.Concat(Magic, Encoding.UTF8.GetBytes(Kind));

    private byte[] Context(byte[] ephemeral, byte[] device) => Primitives.Concat(ephemeral, device, Encoding.UTF8.GetBytes(Kind));

    public byte[] Protect(ReadOnlySpan<byte> secret)
    {
        using var device = OpenPublic();
        var devicePublic = device.PublicKey.ExportSubjectPublicKeyInfo();
        using var devicePub = ECDiffieHellman.Create();
        devicePub.ImportSubjectPublicKeyInfo(devicePublic, out _);
        // Même courbe que la clé du matériel (P-256 pour le TPM, P-256 ou P-384 pour une clé de sécurité).
        using var ephemeral = ECDiffieHellman.Create(devicePub.ExportParameters(false).Curve);
        var ephemeralPublic = ephemeral.PublicKey.ExportSubjectPublicKeyInfo();
        var key = ephemeral.DeriveKeyFromHash(devicePub.PublicKey, HashAlgorithmName.SHA256, Label, Context(ephemeralPublic, devicePublic));
        try
        {
            var sealedSecret = Primitives.Seal(key, secret, Aad);
            var blob = new byte[Magic.Length + 2 + ephemeralPublic.Length + sealedSecret.Length];
            Magic.CopyTo(blob, 0);
            BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(Magic.Length), (ushort)ephemeralPublic.Length);
            ephemeralPublic.CopyTo(blob, Magic.Length + 2);
            sealedSecret.CopyTo(blob, Magic.Length + 2 + ephemeralPublic.Length);
            return blob;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public byte[] Unprotect(byte[] blob)
    {
        if (!blob.AsSpan().StartsWith(Magic) || blob.Length < Magic.Length + 2) throw new InvalidDataException(T("Clé protégée illisible.", "Unreadable protected key."));
        int len = BinaryPrimitives.ReadUInt16BigEndian(blob.AsSpan(Magic.Length));
        int start = Magic.Length + 2;
        if (len > 512 || blob.Length < start + len + Primitives.NonceSize + Primitives.TagSize) throw new InvalidDataException(T("Clé protégée illisible.", "Unreadable protected key."));
        var ephemeralPublic = blob.AsSpan(start, len).ToArray();
        byte[]? key = null;
        try
        {
            using var ephemeral = ECDiffieHellman.Create();
            ephemeral.ImportSubjectPublicKeyInfo(ephemeralPublic, out _);
            using (var device = OpenPrivate())
                key = device.DeriveKeyFromHash(ephemeral.PublicKey, HashAlgorithmName.SHA256, Label,
                    Context(ephemeralPublic, device.PublicKey.ExportSubjectPublicKeyInfo()));
            return Primitives.Open(key, blob.AsSpan(start + len), Aad);
        }
        catch (CryptographicException ex) { throw new UnauthorizedAccessException(T($"La protection « {Kind} » ne s'ouvre pas : {ex.Message}", $"The \"{Kind}\" protection does not open: {ex.Message}"), ex); }
        finally { if (key is not null) CryptographicOperations.ZeroMemory(key); }
    }
}

/// <summary>Choix de la protection matérielle la plus moderne que le matériel accepte (revue du 12/12, F1).</summary>
public static class HardwareProtection
{
    /// <summary>Vrai si la protection chiffre puis rouvre un secret d'essai (le matériel accepte cet algorithme).</summary>
    public static bool Works(ILocalKeyProtection p)
    {
        try
        {
            var probe = RandomNumberGenerator.GetBytes(32);
            return p.Unprotect(p.Protect(probe)).AsSpan().SequenceEqual(probe);
        }
        catch (Exception e) when (e is CryptographicException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or PlatformNotSupportedException) { return false; }
    }

    /// <summary>Première protection qui fonctionne, dans l'ordre donné (la dernière est gardée en repli).</summary>
    public static ILocalKeyProtection FirstWorking(params ILocalKeyProtection[] choices)
    {
        foreach (var c in choices[..^1]) if (Works(c)) return c;
        return choices[^1];
    }

    /// <summary>Ancienne protection (RSA OAEP-SHA1 ou PKCS#1 v1.5), à remplacer par une plus moderne.</summary>
    public static bool IsLegacy(string kind) =>
        kind == "tpm" || kind.StartsWith("cle-de-securite:", StringComparison.Ordinal); // TpmKeyProtection.KindName, SmartCardKeyProtection.KindPrefix
}

/// <summary>
/// Puce TPM du poste (fournisseur « Microsoft Platform Crypto Provider ») : clé RSA 2048 créée dans la puce, non exportable.
/// Une copie du profil Windows et du mot de passe ne suffit plus : il faut ce poste-ci.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class TpmKeyProtection(string? keyName = null, bool oaepSha256 = false) : RsaKeyProtection
{
    /// <summary>Ancien nom : OAEP avec SHA-1.</summary>
    public const string KindName = "tpm";
    /// <summary>Même clé RSA, OAEP avec SHA-256 (repli si la puce ne fait pas l'ECDH).</summary>
    public const string Sha256KindName = "tpm-oaep256";
    private static readonly CngProvider Provider = new("Microsoft Platform Crypto Provider");
    private readonly string _keyName = keyName ?? "Algosafe-identite-" + Environment.UserName;

    public override string Kind => oaepSha256 ? Sha256KindName : KindName;

    // Le TPM 2.0 accepte OAEP avec SHA-1 partout ; SHA-256 seulement sur les puces récentes (essayé avant).
    protected override RSAEncryptionPadding Padding => oaepSha256 ? RSAEncryptionPadding.OaepSHA256 : RSAEncryptionPadding.OaepSHA1;

    /// <summary>
    /// Protection TPM la plus moderne que la puce de ce poste accepte : ECDH P-256, sinon RSA OAEP-SHA256, sinon l'ancienne
    /// RSA OAEP-SHA1. Chaque choix est essayé (chiffrement puis ouverture d'un secret d'essai, sans saisie).
    /// </summary>
    public static ILocalKeyProtection Best() =>
        HardwareProtection.FirstWorking(new TpmEcdhKeyProtection(), new TpmKeyProtection(oaepSha256: true), new TpmKeyProtection());

    /// <summary>Vrai si une puce TPM utilisable est présente.</summary>
    public static bool IsAvailable()
    {
        try
        {
            using var _ = CngKey.Open("Algosafe-test-inexistant", Provider);
            return true;
        }
        catch (CryptographicException ex)
        {
            // NTE_BAD_KEYSET (clé absente) : le fournisseur répond, la puce est là.
            return ex.HResult == unchecked((int)0x80090016);
        }
    }

    private CngKey OpenOrCreate()
    {
        if (CngKey.Exists(_keyName, Provider)) return CngKey.Open(_keyName, Provider);
        return CngKey.Create(CngAlgorithm.Rsa, _keyName, new CngKeyCreationParameters
        {
            Provider = Provider,
            KeyUsage = CngKeyUsages.Decryption,
            ExportPolicy = CngExportPolicies.None,
            Parameters = { new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None) },
        });
    }

    protected override RSA OpenPublic() => new RSACng(OpenOrCreate());

    protected override RSA OpenPrivate()
    {
        if (!CngKey.Exists(_keyName, Provider)) throw new CryptographicException(T("Clé absente de la puce TPM de ce poste.", "Key missing from this PC's TPM chip."));
        return new RSACng(CngKey.Open(_keyName, Provider));
    }
}

/// <summary>Puce TPM du poste, clé ECDH P-256 créée dans la puce, non exportable (revue du 12/12, F1).</summary>
[SupportedOSPlatform("windows")]
public sealed class TpmEcdhKeyProtection(string? keyName = null) : EcdhKeyProtection
{
    public const string KindName = "tpm-ecdh";
    private static readonly CngProvider Provider = new("Microsoft Platform Crypto Provider");
    private readonly string _keyName = keyName ?? "Algosafe-identite-ecdh-" + Environment.UserName;

    public override string Kind => KindName;

    private CngKey OpenOrCreate()
    {
        if (CngKey.Exists(_keyName, Provider)) return CngKey.Open(_keyName, Provider);
        return CngKey.Create(CngAlgorithm.ECDiffieHellmanP256, _keyName, new CngKeyCreationParameters
        {
            Provider = Provider,
            KeyUsage = CngKeyUsages.KeyAgreement,
            ExportPolicy = CngExportPolicies.None,
        });
    }

    protected override ECDiffieHellman OpenPublic() => new ECDiffieHellmanCng(OpenOrCreate());

    protected override ECDiffieHellman OpenPrivate()
    {
        if (!CngKey.Exists(_keyName, Provider)) throw new CryptographicException(T("Clé absente de la puce TPM de ce poste.", "Key missing from this PC's TPM chip."));
        return new ECDiffieHellmanCng(CngKey.Open(_keyName, Provider));
    }
}

/// <summary>
/// Clé de sécurité ou carte à puce (YubiKey en mode PIV, par exemple) : certificat RSA du magasin personnel dont la clé
/// privée est sur la clé. Windows demande le code PIN de la clé à chaque ouverture de l'identité.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SmartCardKeyProtection(string thumbprint, bool oaepSha256 = false) : RsaKeyProtection
{
    /// <summary>Ancien nom : PKCS#1 v1.5.</summary>
    public const string KindPrefix = "cle-de-securite:";
    /// <summary>Même certificat RSA, OAEP avec SHA-256 (si le pilote de la carte le permet).</summary>
    public const string Sha256KindPrefix = "cle-de-securite-oaep256:";

    public string Thumbprint { get; } = thumbprint.ToUpperInvariant();
    public override string Kind => (oaepSha256 ? Sha256KindPrefix : KindPrefix) + Thumbprint;

    // PKCS#1 v1.5 : le remplissage que tous les pilotes savent faire, gardé seulement en repli (non conforme ANSSI).
    protected override RSAEncryptionPadding Padding => oaepSha256 ? RSAEncryptionPadding.OaepSHA256 : RSAEncryptionPadding.Pkcs1;

    /// <summary>
    /// Certificats du magasin personnel dont la clé privée est sur une carte à puce ou clé de sécurité : RSA, ou courbe
    /// elliptique P-256/P-384 (<c>Ec</c> vrai, à préférer).
    /// </summary>
    public static IReadOnlyList<(string Thumbprint, string Subject, DateTime NotAfter, bool Ec)> Candidates()
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        var list = new List<(string, string, DateTime, bool)>();
        foreach (var cert in store.Certificates)
        {
            try
            {
                if (!cert.HasPrivateKey || cert.NotAfter < DateTime.Now) continue;
                string? provider = null;
                bool ec = false;
                if (cert.GetRSAPublicKey() is not null)
                {
                    using var key = cert.GetRSAPrivateKey() as RSACng;
                    provider = key?.Key.Provider?.Provider;
                }
                else if (cert.GetECDiffieHellmanPublicKey() is not null)
                {
                    using var key = cert.GetECDiffieHellmanPrivateKey() as ECDiffieHellmanCng;
                    provider = key?.Key.Provider?.Provider;
                    ec = true;
                }
                if (provider == CngProvider.MicrosoftSmartCardKeyStorageProvider.Provider)
                    list.Add((cert.Thumbprint, cert.GetNameInfo(X509NameType.SimpleName, false), cert.NotAfter, ec));
            }
            catch (CryptographicException) { }
            finally { cert.Dispose(); }
        }
        return list.OrderByDescending(c => c.Item4).ToList();
    }

    /// <summary>
    /// Protection pour un certificat de clé de sécurité : ECDH pour un certificat à courbe elliptique ; pour un certificat RSA,
    /// OAEP-SHA256 si la carte l'accepte (essai : un code PIN peut être demandé), sinon l'ancien PKCS#1 v1.5.
    /// </summary>
    public static ILocalKeyProtection For(string thumbprint, bool ec) => ec
        ? new SmartCardEcdhKeyProtection(thumbprint)
        : HardwareProtection.FirstWorking(new SmartCardKeyProtection(thumbprint, oaepSha256: true), new SmartCardKeyProtection(thumbprint));

    internal static X509Certificate2 Certificate(string thumbprint)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        var found = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
        if (found.Count == 0) throw new CryptographicException(T("Certificat de la clé de sécurité introuvable : branchez la clé.", "Security key certificate not found: plug in the key."));
        return found[0];
    }

    private X509Certificate2 Certificate() => Certificate(Thumbprint);

    protected override RSA OpenPublic()
    {
        using var cert = Certificate();
        return cert.GetRSAPublicKey() ?? throw new CryptographicException(T("Ce certificat n'a pas de clé RSA.", "This certificate has no RSA key."));
    }

    protected override RSA OpenPrivate()
    {
        using var cert = Certificate();
        return cert.GetRSAPrivateKey() ?? throw new CryptographicException(T("Clé privée inaccessible : branchez la clé de sécurité.", "Private key unreachable: plug in the security key."));
    }
}

/// <summary>Clé de sécurité ou carte à puce avec un certificat à courbe elliptique (PIV 9d en P-256 ou P-384) : échange ECDH.</summary>
[SupportedOSPlatform("windows")]
public sealed class SmartCardEcdhKeyProtection(string thumbprint) : EcdhKeyProtection
{
    public const string KindPrefix = "cle-de-securite-ecdh:";

    public string Thumbprint { get; } = thumbprint.ToUpperInvariant();
    public override string Kind => KindPrefix + Thumbprint;

    protected override ECDiffieHellman OpenPublic()
    {
        using var cert = SmartCardKeyProtection.Certificate(Thumbprint);
        var pub = cert.GetECDiffieHellmanPublicKey() ?? throw new CryptographicException(T("Ce certificat n'a pas de clé à courbe elliptique.", "This certificate has no elliptic-curve key."));
        return pub;
    }

    protected override ECDiffieHellman OpenPrivate()
    {
        using var cert = SmartCardKeyProtection.Certificate(Thumbprint);
        return cert.GetECDiffieHellmanPrivateKey() ?? throw new CryptographicException(T("Clé privée inaccessible : branchez la clé de sécurité.", "Private key unreachable: plug in the security key."));
    }
}
