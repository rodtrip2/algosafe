using System.Security.Cryptography;

namespace Algosafe.Core.Signing;

/// <summary>
/// Clé de signature personnelle (ECDSA P-256). Signe les versions de fichiers et les
/// modifications du fichier de clé de dossier. La clé privée est stockée sur le partage,
/// protégée par DPAPI-NG pour le seul compte de l'utilisateur (voir <see cref="Keys.IdentityStore"/>).
/// </summary>
public sealed class SigningKey : IDisposable
{
    public const int SignatureSize = 64;
    private readonly ECDsa _ecdsa;

    private SigningKey(ECDsa ecdsa) { _ecdsa = ecdsa; PublicKey = ecdsa.ExportSubjectPublicKeyInfo(); }

    /// <summary>Clé publique au format SubjectPublicKeyInfo (DER).</summary>
    public byte[] PublicKey { get; }

    /// <summary>Empreinte : SHA-256 de la clé publique.</summary>
    public byte[] Fingerprint => SigningPublicKey.FingerprintOf(PublicKey);

    public static SigningKey Generate() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    public static SigningKey ImportPrivate(ReadOnlySpan<byte> pkcs8)
    {
        var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(pkcs8, out _);
        return new SigningKey(ecdsa);
    }

    public byte[] ExportPrivate() => _ecdsa.ExportPkcs8PrivateKey();

    /// <summary>Signature au format IEEE P1363 (64 octets, taille fixe).</summary>
    public byte[] Sign(ReadOnlySpan<byte> data) =>
        _ecdsa.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    public void Dispose() => _ecdsa.Dispose();
}

public static class SigningPublicKey
{
    public static byte[] FingerprintOf(ReadOnlySpan<byte> publicKey) => SHA256.HashData(publicKey);

    public static bool Verify(byte[] publicKey, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        if (signature.Length != SigningKey.SignatureSize) return false;
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(publicKey, out _);
            return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException) { return false; }
    }
}
