using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Kems;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using static Algosafe.Core.Text.Lang;
using BcSecureRandom = Org.BouncyCastle.Security.SecureRandom;

namespace Algosafe.Core.Crypto;

/// <summary>
/// Mécanismes hybrides (classique + post-quantique) recommandés par le guide ANSSI des mécanismes cryptographiques
/// v3.00 (mars 2026) : un attaquant doit casser les deux composantes pour réussir.
/// <list type="bullet">
/// <item>Encapsulation de clé : ECDH éphémère P-384 + ML-KEM-1024 (FIPS 203), secrets combinés par HKDF-SHA-384 avec
/// les deux chiffrés et la clé publique du destinataire (combinaison « CatKDF »).</item>
/// <item>Signature : ML-DSA-87 (FIPS 204) sur le message, puis ECDSA P-384 / SHA-384 sur le message et la signature
/// ML-DSA (imbrication décrite par le guide ANSSI).</item>
/// </list>
/// ML-KEM et ML-DSA viennent de BouncyCastle (code géré, identique sous Windows 10/11, Linux et Android), car les
/// versions intégrées à .NET 10 dépendent de la version du système.
/// </summary>
public static class PostQuantum
{
    /// <summary>Clé publique hybride d'encapsulation : « ALGK » 1, P-384 (SubjectPublicKeyInfo), ML-KEM-1024.</summary>
    internal static readonly byte[] KemPublicMagic = "ALGK"u8.ToArray();
    /// <summary>Clé privée hybride d'encapsulation : « ALGk » 1, P-384 (PKCS#8), graine ML-KEM (64).</summary>
    internal static readonly byte[] KemPrivateMagic = "ALGk"u8.ToArray();
    /// <summary>Chiffré hybride : « ALGC » 1, P-384 éphémère (SubjectPublicKeyInfo), chiffré ML-KEM-1024 (1568).</summary>
    internal static readonly byte[] KemCiphertextMagic = "ALGC"u8.ToArray();
    /// <summary>Clé publique de signature hybride : « ALGH » 1, P-384 (SubjectPublicKeyInfo), ML-DSA-87 (2592).</summary>
    internal static readonly byte[] SigPublicMagic = "ALGH"u8.ToArray();
    /// <summary>Clé privée de signature hybride : « ALGh » 1, P-384 (PKCS#8), graine ML-DSA (32).</summary>
    internal static readonly byte[] SigPrivateMagic = "ALGh"u8.ToArray();
    /// <summary>Signature hybride : « ALGs » 1, ECDSA P-384 (96, IEEE P1363), ML-DSA-87 (4627).</summary>
    internal static readonly byte[] SignatureMagic = "ALGs"u8.ToArray();

    private const byte Version = 1;
    public const int SharedKeySize = 32;
    public const int EcdsaSignatureSize = 96;
    private static readonly MLKemParameters Kem = MLKemParameters.ml_kem_1024;
    private static readonly MLDsaParameters Dsa = MLDsaParameters.ml_dsa_87;
    private static readonly byte[] SigDomain = "ALGS-signature-hybride-v1"u8.ToArray();
    private const string KemInfo = "ALGS-kem-hybride-v1/";

    public static int MlDsaSignatureSize => 4627;
    public static int SignatureSize => SignatureMagic.Length + 1 + EcdsaSignatureSize + MlDsaSignatureSize;

    // ---------- Encapsulation ----------

    /// <summary>Crée une paire hybride ; renvoie (clé publique, clé privée), toutes deux encodées.</summary>
    public static (byte[] PublicKey, byte[] PrivateKey) GenerateKemKeyPair()
    {
        using var ec = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);
        var gen = new MLKemKeyPairGenerator();
        gen.Init(new MLKemKeyGenerationParameters(new BcSecureRandom(), Kem));
        var pair = gen.GenerateKeyPair();
        var pq = (MLKemPrivateKeyParameters)pair.Private;
        var ecPrivate = ec.ExportPkcs8PrivateKey();
        var seed = pq.GetSeed();
        try
        {
            return (Encode(KemPublicMagic, ec.ExportSubjectPublicKeyInfo(), ((MLKemPublicKeyParameters)pair.Public).GetEncoded()),
                    Encode(KemPrivateMagic, ecPrivate, seed));
        }
        finally { CryptographicOperations.ZeroMemory(ecPrivate); CryptographicOperations.ZeroMemory(seed); }
    }

    public static bool IsKemPublicKey(ReadOnlySpan<byte> key) => key.StartsWith(KemPublicMagic);

    /// <summary>Clé publique correspondant à une clé privée hybride (vérification d'une copie de secours).</summary>
    public static byte[] KemPublicKeyOf(ReadOnlySpan<byte> privateKey)
    {
        var (ecPrivate, seed) = Decode(KemPrivateMagic, privateKey);
        try
        {
            using var ec = ECDiffieHellman.Create();
            ec.ImportPkcs8PrivateKey(ecPrivate, out _);
            var pq = MLKemPrivateKeyParameters.FromSeed(Kem, seed);
            return Encode(KemPublicMagic, ec.ExportSubjectPublicKeyInfo(), pq.GetPublicKeyEncoded());
        }
        finally { CryptographicOperations.ZeroMemory(ecPrivate); CryptographicOperations.ZeroMemory(seed); }
    }

    /// <summary>
    /// Encapsule une clé de <see cref="SharedKeySize"/> octets pour <paramref name="recipientPublicKey"/>.
    /// <paramref name="context"/> sépare les usages (ex. « membre », « récupération »).
    /// </summary>
    public static (byte[] Ciphertext, byte[] SharedKey) Encapsulate(byte[] recipientPublicKey, string context)
    {
        var (ecPublic, pqPublic) = Decode(KemPublicMagic, recipientPublicKey);
        using var peer = ECDiffieHellman.Create();
        peer.ImportSubjectPublicKeyInfo(ecPublic, out _);
        if (peer.KeySize != 384) throw new CryptographicException(T("Clé publique hybride invalide.", "Invalid hybrid public key."));
        using var ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);
        var ss1 = ephemeral.DeriveRawSecretAgreement(peer.PublicKey);

        var encapsulator = new MLKemEncapsulator(Kem);
        encapsulator.Init(new Org.BouncyCastle.Crypto.Parameters.ParametersWithRandom(
            MLKemPublicKeyParameters.FromEncoding(Kem, pqPublic), new BcSecureRandom()));
        var ct2 = new byte[encapsulator.EncapsulationLength];
        var ss2 = new byte[encapsulator.SecretLength];
        encapsulator.Encapsulate(ct2, ss2);

        var ciphertext = Encode(KemCiphertextMagic, ephemeral.ExportSubjectPublicKeyInfo(), ct2);
        try { return (ciphertext, Combine(ss1, ss2, ciphertext, recipientPublicKey, context)); }
        finally { CryptographicOperations.ZeroMemory(ss1); CryptographicOperations.ZeroMemory(ss2); }
    }

    /// <summary>Retrouve la clé encapsulée ; lève <see cref="CryptographicException"/> si le chiffré est invalide.</summary>
    public static byte[] Decapsulate(ReadOnlySpan<byte> privateKey, byte[] ciphertext, string context)
    {
        var (ecPrivate, seed) = Decode(KemPrivateMagic, privateKey);
        var (ephemeralPublic, ct2) = Decode(KemCiphertextMagic, ciphertext);
        byte[]? ss1 = null;
        var ss2 = Array.Empty<byte>();
        try
        {
            using var me = ECDiffieHellman.Create();
            me.ImportPkcs8PrivateKey(ecPrivate, out _);
            using var peer = ECDiffieHellman.Create();
            peer.ImportSubjectPublicKeyInfo(ephemeralPublic, out _);
            if (peer.KeySize != 384) throw new CryptographicException(T("Chiffré hybride invalide.", "Invalid hybrid ciphertext."));
            ss1 = me.DeriveRawSecretAgreement(peer.PublicKey);

            var pq = MLKemPrivateKeyParameters.FromSeed(Kem, seed);
            var decapsulator = new MLKemDecapsulator(Kem);
            decapsulator.Init(pq);
            if (ct2.Length != decapsulator.EncapsulationLength) throw new CryptographicException(T("Chiffré hybride invalide.", "Invalid hybrid ciphertext."));
            ss2 = new byte[decapsulator.SecretLength];
            decapsulator.Decapsulate(ct2, ss2);
            var publicKey = Encode(KemPublicMagic, me.ExportSubjectPublicKeyInfo(), pq.GetPublicKeyEncoded());
            return Combine(ss1, ss2, ciphertext, publicKey, context);
        }
        catch (Exception e) when (e is not CryptographicException) { throw new CryptographicException(T("Chiffré hybride invalide.", "Invalid hybrid ciphertext."), e); }
        finally
        {
            CryptographicOperations.ZeroMemory(ecPrivate); CryptographicOperations.ZeroMemory(seed);
            if (ss1 is not null) CryptographicOperations.ZeroMemory(ss1);
            CryptographicOperations.ZeroMemory(ss2);
        }
    }

    /// <summary>Enveloppe hybride : « ALGE » 1, longueur du chiffré KEM (2), chiffré KEM, AES-256-GCM du secret.</summary>
    internal static readonly byte[] EnvelopeMagic = "ALGE"u8.ToArray();

    public static bool IsEnvelope(ReadOnlySpan<byte> blob) => blob.StartsWith(EnvelopeMagic);

    /// <summary>
    /// Chiffre <paramref name="secret"/> (une clé de dossier…) pour une clé publique hybride : encapsulation, puis
    /// AES-256-GCM avec la clé obtenue. <paramref name="context"/> lie l'enveloppe à son usage et à son destinataire.
    /// </summary>
    public static byte[] Seal(byte[] recipientPublicKey, string context, ReadOnlySpan<byte> secret)
    {
        var (ciphertext, key) = Encapsulate(recipientPublicKey, context);
        try
        {
            var sealedSecret = Primitives.Seal(key, secret, EnvelopeAad(context));
            var blob = new byte[EnvelopeMagic.Length + 1 + 2 + ciphertext.Length + sealedSecret.Length];
            EnvelopeMagic.CopyTo(blob, 0);
            blob[EnvelopeMagic.Length] = Version;
            BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(EnvelopeMagic.Length + 1), (ushort)ciphertext.Length);
            ciphertext.CopyTo(blob, EnvelopeMagic.Length + 3);
            sealedSecret.CopyTo(blob, EnvelopeMagic.Length + 3 + ciphertext.Length);
            return blob;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>Ouvre une enveloppe de <see cref="Seal"/> ; null si elle est destinée à une autre clé, à un autre usage, ou altérée.</summary>
    public static byte[]? TryOpen(ReadOnlySpan<byte> privateKey, byte[] blob, string context)
    {
        if (!IsEnvelope(blob) || blob.Length < EnvelopeMagic.Length + 3 || blob[EnvelopeMagic.Length] != Version) return null;
        int len = BinaryPrimitives.ReadUInt16BigEndian(blob.AsSpan(EnvelopeMagic.Length + 1));
        int start = EnvelopeMagic.Length + 3;
        if (blob.Length < start + len + Primitives.NonceSize + Primitives.TagSize) return null;
        byte[]? key = null;
        try
        {
            key = Decapsulate(privateKey, blob.AsSpan(start, len).ToArray(), context);
            return Primitives.Open(key, blob.AsSpan(start + len), EnvelopeAad(context));
        }
        catch (CryptographicException) { return null; }
        finally { if (key is not null) CryptographicOperations.ZeroMemory(key); }
    }

    private static byte[] EnvelopeAad(string context) => Primitives.Concat(EnvelopeMagic, Encoding.UTF8.GetBytes(context));

    // ML-KEM rejette implicitement un chiffré altéré (secret pseudo-aléatoire) : la clé obtenue est alors fausse et
    // l'AES-GCM qui suit échoue. Le contexte, les chiffrés et la clé publique entrent dans la dérivation.
    private static byte[] Combine(byte[] ss1, byte[] ss2, byte[] ciphertext, byte[] recipientPublicKey, string context)
    {
        var ikm = Primitives.Concat(ss1, ss2);
        try
        {
            var salt = SHA384.HashData(Primitives.Concat(ciphertext, recipientPublicKey));
            return HKDF.DeriveKey(HashAlgorithmName.SHA384, ikm, SharedKeySize, salt, Encoding.UTF8.GetBytes(KemInfo + context));
        }
        finally { CryptographicOperations.ZeroMemory(ikm); }
    }

    // ---------- Signature ----------

    public static (byte[] PublicKey, byte[] PrivateKey) GenerateSigningKeyPair()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var gen = new MLDsaKeyPairGenerator();
        gen.Init(new MLDsaKeyGenerationParameters(new BcSecureRandom(), Dsa));
        var pair = gen.GenerateKeyPair();
        var ecPrivate = ec.ExportPkcs8PrivateKey();
        var seed = ((MLDsaPrivateKeyParameters)pair.Private).GetSeed();
        try
        {
            return (Encode(SigPublicMagic, ec.ExportSubjectPublicKeyInfo(), ((MLDsaPublicKeyParameters)pair.Public).GetEncoded()),
                    Encode(SigPrivateMagic, ecPrivate, seed));
        }
        finally { CryptographicOperations.ZeroMemory(ecPrivate); CryptographicOperations.ZeroMemory(seed); }
    }

    public static bool IsSigningPublicKey(ReadOnlySpan<byte> key) => key.StartsWith(SigPublicMagic);
    public static bool IsSigningPrivateKey(ReadOnlySpan<byte> key) => key.StartsWith(SigPrivateMagic);
    public static bool IsSignature(ReadOnlySpan<byte> signature) => signature.StartsWith(SignatureMagic);

    /// <summary>Clé privée de signature hybride ouverte (ECDSA P-384 + ML-DSA-87).</summary>
    public sealed class HybridSigner : IDisposable
    {
        private readonly ECDsa _ec;
        private readonly MLDsaPrivateKeyParameters _pq;
        public byte[] PublicKey { get; }

        public HybridSigner(ReadOnlySpan<byte> privateKey)
        {
            var (ecPrivate, seed) = Decode(SigPrivateMagic, privateKey);
            try
            {
                _ec = ECDsa.Create();
                _ec.ImportPkcs8PrivateKey(ecPrivate, out _);
                if (_ec.KeySize != 384) throw new CryptographicException(T("Clé de signature hybride invalide.", "Invalid hybrid signing key."));
                _pq = MLDsaPrivateKeyParameters.FromSeed(Dsa, (byte[])seed.Clone()); // BouncyCastle garde le tableau reçu
                PublicKey = Encode(SigPublicMagic, _ec.ExportSubjectPublicKeyInfo(), _pq.GetPublicKeyEncoded());
            }
            finally { CryptographicOperations.ZeroMemory(ecPrivate); CryptographicOperations.ZeroMemory(seed); }
        }

        public byte[] ExportPrivate()
        {
            var ecPrivate = _ec.ExportPkcs8PrivateKey();
            try { return Encode(SigPrivateMagic, ecPrivate, _pq.GetSeed()); } // GetSeed peut renvoyer le tableau interne : pas d'effacement
            finally { CryptographicOperations.ZeroMemory(ecPrivate); }
        }

        public byte[] Sign(ReadOnlySpan<byte> data)
        {
            var message = Primitives.Concat(SigDomain, data.ToArray());
            var signer = new MLDsaSigner(Dsa, deterministic: false);
            signer.Init(true, new ParametersWithRandom(_pq, new BcSecureRandom()));
            signer.BlockUpdate(message);
            var pqSignature = signer.GenerateSignature();
            var ecSignature = _ec.SignData(Primitives.Concat(message, pqSignature), HashAlgorithmName.SHA384,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return Primitives.Concat(SignatureMagic, [Version], ecSignature, pqSignature);
        }

        public void Dispose() => _ec.Dispose();
    }

    /// <summary>Vrai seulement si les DEUX signatures (ML-DSA-87 et ECDSA P-384) sont valides.</summary>
    public static bool Verify(byte[] publicKey, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        try
        {
            if (signature.Length != SignatureSize || !IsSignature(signature) || signature[SignatureMagic.Length] != Version) return false;
            var (ecPublic, pqPublic) = Decode(SigPublicMagic, publicKey);
            var ecSignature = signature.Slice(SignatureMagic.Length + 1, EcdsaSignatureSize);
            var pqSignature = signature[(SignatureMagic.Length + 1 + EcdsaSignatureSize)..].ToArray();
            var message = Primitives.Concat(SigDomain, data.ToArray());

            var verifier = new MLDsaSigner(Dsa, deterministic: false);
            verifier.Init(false, MLDsaPublicKeyParameters.FromEncoding(Dsa, pqPublic));
            verifier.BlockUpdate(message);
            if (!verifier.VerifySignature(pqSignature)) return false;

            using var ec = ECDsa.Create();
            ec.ImportSubjectPublicKeyInfo(ecPublic, out _);
            if (ec.KeySize != 384) return false;
            return ec.VerifyData(Primitives.Concat(message, pqSignature), ecSignature, HashAlgorithmName.SHA384,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException or InvalidDataException) { return false; }
    }

    // ---------- Encodage commun : magie (4), version (1), longueur de la partie classique (2), classique, post-quantique ----------

    private static byte[] Encode(byte[] magic, byte[] classical, byte[] postQuantum)
    {
        var result = new byte[magic.Length + 1 + 2 + classical.Length + postQuantum.Length];
        magic.CopyTo(result, 0);
        result[magic.Length] = Version;
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(magic.Length + 1), (ushort)classical.Length);
        classical.CopyTo(result, magic.Length + 3);
        postQuantum.CopyTo(result, magic.Length + 3 + classical.Length);
        return result;
    }

    private static (byte[] Classical, byte[] PostQuantum) Decode(byte[] magic, ReadOnlySpan<byte> data)
    {
        if (data.Length < magic.Length + 3 || !data.StartsWith(magic) || data[magic.Length] != Version)
            throw new CryptographicException(T("Clé ou chiffré hybride invalide.", "Invalid hybrid key or ciphertext."));
        int len = BinaryPrimitives.ReadUInt16BigEndian(data[(magic.Length + 1)..]);
        if (data.Length < magic.Length + 3 + len + 1)
            throw new CryptographicException(T("Clé ou chiffré hybride invalide.", "Invalid hybrid key or ciphertext."));
        return (data.Slice(magic.Length + 3, len).ToArray(), data[(magic.Length + 3 + len)..].ToArray());
    }
}
