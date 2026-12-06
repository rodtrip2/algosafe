using System.Security.Cryptography;
using Algosafe.Core.Crypto;

namespace Algosafe.Core.Signing;

/// <summary>
/// Clé de signature personnelle. Signe les versions de fichiers et les modifications du fichier de clé de dossier.
/// La clé privée est stockée sur le partage, protégée par DPAPI-NG pour le seul compte de l'utilisateur (voir
/// <see cref="Keys.IdentityStore"/>).
/// <para>
/// Deux sortes : ECDSA P-256 (clés créées jusqu'ici, signature de 64 octets) et hybride ECDSA P-384 + ML-DSA-87
/// (post-quantique, voir <see cref="PostQuantum"/>). La sorte se reconnaît au début de la clé publique ; la
/// vérification accepte les deux.
/// </para>
/// </summary>
public sealed class SigningKey : IDisposable
{
    /// <summary>Taille d'une signature ECDSA P-256 (anciennes clés).</summary>
    public const int SignatureSize = 64;
    private readonly ECDsa? _ecdsa;
    private readonly PostQuantum.HybridSigner? _hybrid;

    private SigningKey(ECDsa ecdsa) { _ecdsa = ecdsa; PublicKey = ecdsa.ExportSubjectPublicKeyInfo(); }
    private SigningKey(PostQuantum.HybridSigner hybrid) { _hybrid = hybrid; PublicKey = hybrid.PublicKey; }

    /// <summary>Clé publique : SubjectPublicKeyInfo (DER) pour P-256, encodage « ALGH » pour une clé hybride.</summary>
    public byte[] PublicKey { get; }

    /// <summary>Vrai pour une clé hybride post-quantique.</summary>
    public bool IsHybrid => _hybrid is not null;

    /// <summary>Taille des signatures produites par cette clé.</summary>
    public int SignatureLength => IsHybrid ? PostQuantum.SignatureSize : SignatureSize;

    /// <summary>Empreinte de la clé publique (voir <see cref="SigningPublicKey.FingerprintOf"/>).</summary>
    public byte[] Fingerprint => SigningPublicKey.FingerprintOf(PublicKey);

    /// <summary>Nouvelle clé ECDSA P-256.</summary>
    public static SigningKey Generate() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    /// <summary>Nouvelle clé hybride ECDSA P-384 + ML-DSA-87.</summary>
    public static SigningKey GenerateHybrid()
    {
        var (_, privateKey) = PostQuantum.GenerateSigningKeyPair();
        try { return new SigningKey(new PostQuantum.HybridSigner(privateKey)); }
        finally { CryptographicOperations.ZeroMemory(privateKey); }
    }

    /// <summary>Ouvre une clé privée exportée par <see cref="ExportPrivate"/> (PKCS#8 P-256 ou hybride).</summary>
    public static SigningKey ImportPrivate(ReadOnlySpan<byte> privateKey)
    {
        if (PostQuantum.IsSigningPrivateKey(privateKey)) return new SigningKey(new PostQuantum.HybridSigner(privateKey));
        var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(privateKey, out _);
        return new SigningKey(ecdsa);
    }

    public byte[] ExportPrivate() => _hybrid?.ExportPrivate() ?? _ecdsa!.ExportPkcs8PrivateKey();

    /// <summary>Signature : IEEE P1363 (64 octets) pour P-256, encodage « ALGs » pour une clé hybride.</summary>
    public byte[] Sign(ReadOnlySpan<byte> data) =>
        _hybrid?.Sign(data) ?? _ecdsa!.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    public void Dispose() { _ecdsa?.Dispose(); _hybrid?.Dispose(); }
}

public static class SigningPublicKey
{
    /// <summary>
    /// Empreinte d'une clé publique : SHA-256 (32 octets) pour une clé P-256, comme jusqu'ici ; SHA-384 (48 octets)
    /// pour une clé hybride, niveau recommandé par l'ANSSI en contexte post-quantique.
    /// </summary>
    public static byte[] FingerprintOf(ReadOnlySpan<byte> publicKey) =>
        PostQuantum.IsSigningPublicKey(publicKey) ? SHA384.HashData(publicKey) : SHA256.HashData(publicKey);

    /// <summary>Vrai pour une clé publique hybride post-quantique.</summary>
    public static bool IsHybrid(ReadOnlySpan<byte> publicKey) => PostQuantum.IsSigningPublicKey(publicKey);

    /// <summary>Taille des signatures attendues pour cette clé publique.</summary>
    public static int SignatureLengthFor(ReadOnlySpan<byte> publicKey) =>
        IsHybrid(publicKey) ? PostQuantum.SignatureSize : SigningKey.SignatureSize;

    /// <summary>Vérifie une signature ; la sorte de signature doit correspondre à la sorte de clé.</summary>
    public static bool Verify(byte[] publicKey, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        if (IsHybrid(publicKey)) return PostQuantum.Verify(publicKey, data, signature);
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
