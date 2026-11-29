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
/// Puce TPM du poste (fournisseur « Microsoft Platform Crypto Provider ») : clé RSA 2048 créée dans la puce, non exportable.
/// Une copie du profil Windows et du mot de passe ne suffit plus : il faut ce poste-ci.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class TpmKeyProtection(string? keyName = null) : RsaKeyProtection
{
    public const string KindName = "tpm";
    private static readonly CngProvider Provider = new("Microsoft Platform Crypto Provider");
    private readonly string _keyName = keyName ?? "Algosafe-identite-" + Environment.UserName;

    public override string Kind => KindName;

    // Le TPM 2.0 accepte OAEP avec SHA-1 partout ; la clé chiffrée est aléatoire, SHA-1 n'y affaiblit rien.
    protected override RSAEncryptionPadding Padding => RSAEncryptionPadding.OaepSHA1;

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

/// <summary>
/// Clé de sécurité ou carte à puce (YubiKey en mode PIV, par exemple) : certificat RSA du magasin personnel dont la clé
/// privée est sur la clé. Windows demande le code PIN de la clé à chaque ouverture de l'identité.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SmartCardKeyProtection(string thumbprint) : RsaKeyProtection
{
    public const string KindPrefix = "cle-de-securite:";

    public string Thumbprint { get; } = thumbprint.ToUpperInvariant();
    public override string Kind => KindPrefix + Thumbprint;

    // Les cartes PIV déchiffrent en RSA brut ; PKCS#1 v1.5 est le remplissage que tous les pilotes savent faire.
    protected override RSAEncryptionPadding Padding => RSAEncryptionPadding.Pkcs1;

    /// <summary>Certificats RSA du magasin personnel dont la clé privée est sur une carte à puce ou clé de sécurité.</summary>
    public static IReadOnlyList<(string Thumbprint, string Subject, DateTime NotAfter)> Candidates()
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        var list = new List<(string, string, DateTime)>();
        foreach (var cert in store.Certificates)
        {
            try
            {
                if (!cert.HasPrivateKey || cert.GetRSAPublicKey() is null || cert.NotAfter < DateTime.Now) continue;
                using var key = cert.GetRSAPrivateKey() as RSACng;
                if (key?.Key.Provider?.Provider == CngProvider.MicrosoftSmartCardKeyStorageProvider.Provider)
                    list.Add((cert.Thumbprint, cert.GetNameInfo(X509NameType.SimpleName, false), cert.NotAfter));
            }
            catch (CryptographicException) { }
            finally { cert.Dispose(); }
        }
        return list;
    }

    private X509Certificate2 Certificate()
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        var found = store.Certificates.Find(X509FindType.FindByThumbprint, Thumbprint, validOnly: false);
        if (found.Count == 0) throw new CryptographicException(T("Certificat de la clé de sécurité introuvable : branchez la clé.", "Security key certificate not found: plug in the key."));
        return found[0];
    }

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
