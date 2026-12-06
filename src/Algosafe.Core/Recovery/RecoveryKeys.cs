using System.Security.Cryptography;
using System.Text;
using Algosafe.Core.Crypto;
using Konscious.Security.Cryptography;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Recovery;

/// <summary>
/// Partie publique d'une clé de récupération (responsable de service, responsable des services, direction…).
/// <see cref="PublicKey"/> est la clé RSA (SubjectPublicKeyInfo), ou pour une clé hybride l'encodage « ALGR » qui
/// réunit la clé RSA et une clé d'encapsulation ECDH P-384 + ML-KEM-1024 (voir <see cref="RecoveryKeys"/>).
/// </summary>
public sealed record RecoveryPublicKey(string Label, byte[] PublicKey)
{
    [System.Text.Json.Serialization.JsonIgnore] public byte[] Fingerprint => RecoveryKeys.IsHybrid(PublicKey) ? Primitives.Sha384(PublicKey) : Primitives.Sha256(PublicKey);
}

/// <summary>
/// Clé de récupération ouverte par son code papier : clé RSA (avis de récupération signés RSA-PSS, anciennes enveloppes
/// RSA-OAEP) et, pour une clé hybride, la clé privée ECDH P-384 + ML-KEM-1024 des enveloppes post-quantiques.
/// </summary>
public sealed class RecoveryKey : IDisposable
{
    private readonly byte[]? _kemPrivate;

    internal RecoveryKey(RSA rsa, byte[]? kemPrivate)
    {
        Rsa = rsa;
        _kemPrivate = kemPrivate;
        var rsaPublic = rsa.ExportSubjectPublicKeyInfo();
        PublicKey = kemPrivate is null ? rsaPublic : RecoveryKeys.EncodeHybridPublic(rsaPublic, PostQuantum.KemPublicKeyOf(kemPrivate));
    }

    /// <summary>Clé RSA : signature des avis de récupération.</summary>
    public RSA Rsa { get; }

    /// <summary>Clé publique, telle que notée dans les listes des services et les fichiers de clé de dossier.</summary>
    public byte[] PublicKey { get; }

    public bool IsHybrid => _kemPrivate is not null;

    /// <summary>Ouvre une enveloppe faite par <see cref="RecoveryKeys.Wrap"/> pour cette clé.</summary>
    public byte[] Unwrap(byte[] envelope)
    {
        if (PostQuantum.IsEnvelope(envelope))
            return (_kemPrivate is null ? null : PostQuantum.TryOpen(_kemPrivate, envelope, RecoveryKeys.EnvelopeContext))
                ?? throw new CryptographicException(T("Enveloppe de récupération illisible pour cette clé.", "Recovery envelope unreadable for this key."));
        return Rsa.Decrypt(envelope, RSAEncryptionPadding.OaepSHA256);
    }

    public void Dispose()
    {
        Rsa.Dispose();
        if (_kemPrivate is not null) CryptographicOperations.ZeroMemory(_kemPrivate);
    }
}

/// <summary>Paramètres Argon2id appliqués au code papier.</summary>
public sealed record Argon2Parameters(int MemoryKiB, int Iterations, int Parallelism)
{
    /// <summary>64 Mio, 3 passes : environ une seconde sur un poste courant.</summary>
    public static Argon2Parameters Default { get; } = new(64 * 1024, 3, 1);
}

/// <summary>
/// Clé privée de récupération chiffrée par le code papier (Argon2id puis AES-256-GCM).
/// Ce fichier peut être stocké sur le partage : sans le code, il est inutilisable.
/// </summary>
public sealed record RecoveryPrivateFile(string Label, byte[] PublicKey, byte[] Salt,
    Argon2Parameters Argon2, byte[] EncryptedPrivateKey);

/// <summary>
/// Clés de récupération RSA-OAEP 3072 (compatibles YubiKey PIV pour la suite).
/// Elles emballent la clé de dossier ; leur usage est signalé aux administrateurs du dossier.
/// <para>
/// Clé hybride (post-quantique) : la clé RSA reste (signature des avis) et une clé ECDH P-384 + ML-KEM-1024 s'y
/// ajoute ; les enveloppes sont alors celles de <see cref="PostQuantum.Seal"/>. Clé publique : « ALGR » 1, longueur
/// de la clé RSA (2), clé RSA (SubjectPublicKeyInfo), clé hybride. Clé privée chiffrée : « ALGr » 1, longueur du
/// PKCS#8 RSA (2), PKCS#8 RSA, clé privée hybride.
/// </para>
/// </summary>
public static class RecoveryKeys
{
    public const int CodeDigits = 48;
    private const int RsaBits = 3072;
    private static readonly byte[] HybridPublicMagic = "ALGR"u8.ToArray();
    private static readonly byte[] HybridPrivateMagic = "ALGr"u8.ToArray();
    internal const string EnvelopeContext = "recuperation";

    /// <summary>Vrai pour la clé publique d'une clé de récupération hybride.</summary>
    public static bool IsHybrid(ReadOnlySpan<byte> publicKey) => publicKey.StartsWith(HybridPublicMagic);

    /// <summary>Clé RSA d'une clé publique de récupération (elle-même pour une ancienne clé).</summary>
    public static byte[] RsaPublicKey(byte[] publicKey) => IsHybrid(publicKey) ? Split(HybridPublicMagic, publicKey).First : publicKey;

    internal static byte[] EncodeHybridPublic(byte[] rsaPublic, byte[] kemPublic) => Join(HybridPublicMagic, rsaPublic, kemPublic);

    /// <summary>Crée une clé de récupération et renvoie le code papier à remettre au détenteur.</summary>
    /// <param name="hybrid">Ajoute la clé post-quantique (ECDH P-384 + ML-KEM-1024).</param>
    public static (RecoveryPublicKey Public, RecoveryPrivateFile Private, string Code) Generate(
        string label, Argon2Parameters? argon2 = null, bool hybrid = false)
    {
        argon2 ??= Argon2Parameters.Default;
        using var rsa = RSA.Create(RsaBits);
        var rsaPublic = rsa.ExportSubjectPublicKeyInfo();
        var code = NewCode();
        var salt = RandomNumberGenerator.GetBytes(16);
        var pkcs8 = rsa.ExportPkcs8PrivateKey();
        byte[] publicKey = rsaPublic, privateKey = pkcs8;
        if (hybrid)
        {
            var (kemPublic, kemPrivate) = PostQuantum.GenerateKemKeyPair();
            publicKey = EncodeHybridPublic(rsaPublic, kemPublic);
            privateKey = Join(HybridPrivateMagic, pkcs8, kemPrivate);
            CryptographicOperations.ZeroMemory(kemPrivate);
        }
        var kek = DeriveKey(code, salt, argon2);
        try
        {
            var encrypted = Primitives.Seal(kek, privateKey, Aad(label, publicKey));
            return (new RecoveryPublicKey(label, publicKey),
                new RecoveryPrivateFile(label, publicKey, salt, argon2, encrypted), FormatCode(code));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pkcs8);
            CryptographicOperations.ZeroMemory(privateKey);
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    /// <summary>Ouvre la clé privée avec le code papier (espaces et tirets ignorés).</summary>
    public static RecoveryKey Open(RecoveryPrivateFile file, string code)
    {
        var digits = NormalizeCode(code);
        var kek = DeriveKey(digits, file.Salt, file.Argon2);
        byte[] plain;
        try { plain = Primitives.Open(kek, file.EncryptedPrivateKey, Aad(file.Label, file.PublicKey)); }
        catch (CryptographicException) { throw new UnauthorizedAccessException(T("Code de récupération incorrect.", "Incorrect recovery code.")); }
        finally { CryptographicOperations.ZeroMemory(kek); }
        byte[] pkcs8 = plain;
        byte[]? kemPrivate = null;
        try
        {
            if (plain.AsSpan().StartsWith(HybridPrivateMagic)) (pkcs8, kemPrivate) = Split(HybridPrivateMagic, plain);
            var rsa = RSA.Create();
            try
            {
                rsa.ImportPkcs8PrivateKey(pkcs8, out _);
                var key = new RecoveryKey(rsa, kemPrivate);
                if (!key.PublicKey.AsSpan().SequenceEqual(file.PublicKey))
                    throw new InvalidDataException(T("Fichier de clé de récupération incohérent.", "Inconsistent recovery key file."));
                kemPrivate = null; // appartient désormais à la clé ouverte
                return key;
            }
            catch { rsa.Dispose(); throw; }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            CryptographicOperations.ZeroMemory(pkcs8);
            if (kemPrivate is not null) CryptographicOperations.ZeroMemory(kemPrivate);
        }
    }

    /// <summary>
    /// Passe une clé de récupération existante en post-quantique en gardant son code papier et sa clé RSA : elle ouvre
    /// toujours les anciennes enveloppes, et la nouvelle clé publique (« ALGR ») sert aux enveloppes suivantes. La
    /// liste des services doit ensuite noter la nouvelle clé publique (empreinte nouvelle, à vérifier de nouveau).
    /// </summary>
    public static (RecoveryPublicKey Public, RecoveryPrivateFile Private) Upgrade(RecoveryPrivateFile file, string code)
    {
        if (IsHybrid(file.PublicKey)) throw new InvalidOperationException(T("Cette clé de récupération est déjà post-quantique.", "This recovery key is already post-quantum."));
        using var opened = Open(file, code);
        var digits = NormalizeCode(code);
        var pkcs8 = opened.Rsa.ExportPkcs8PrivateKey();
        var (kemPublic, kemPrivate) = PostQuantum.GenerateKemKeyPair();
        var publicKey = EncodeHybridPublic(opened.Rsa.ExportSubjectPublicKeyInfo(), kemPublic);
        var privateKey = Join(HybridPrivateMagic, pkcs8, kemPrivate);
        var salt = RandomNumberGenerator.GetBytes(16);
        var kek = DeriveKey(digits, salt, file.Argon2);
        try
        {
            var encrypted = Primitives.Seal(kek, privateKey, Aad(file.Label, publicKey));
            return (new RecoveryPublicKey(file.Label, publicKey), new RecoveryPrivateFile(file.Label, publicKey, salt, file.Argon2, encrypted));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pkcs8);
            CryptographicOperations.ZeroMemory(kemPrivate);
            CryptographicOperations.ZeroMemory(privateKey);
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    /// <summary>Emballe un secret pour une clé de récupération : enveloppe hybride si la clé l'est, sinon RSA-OAEP-SHA256.</summary>
    public static byte[] Wrap(byte[] publicKey, ReadOnlySpan<byte> secret)
    {
        if (IsHybrid(publicKey)) return PostQuantum.Seal(Split(HybridPublicMagic, publicKey).Second, EnvelopeContext, secret);
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(publicKey, out _);
        return rsa.Encrypt(secret.ToArray(), RSAEncryptionPadding.OaepSHA256);
    }

    public static byte[] Unwrap(RecoveryKey privateKey, byte[] envelope) => privateKey.Unwrap(envelope);

    private static byte[] Join(byte[] magic, byte[] first, byte[] second)
    {
        var result = new byte[magic.Length + 1 + 2 + first.Length + second.Length];
        magic.CopyTo(result, 0);
        result[magic.Length] = 1;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(magic.Length + 1), (ushort)first.Length);
        first.CopyTo(result, magic.Length + 3);
        second.CopyTo(result, magic.Length + 3 + first.Length);
        return result;
    }

    private static (byte[] First, byte[] Second) Split(byte[] magic, byte[] data)
    {
        if (data.Length < magic.Length + 3 || !data.AsSpan().StartsWith(magic) || data[magic.Length] != 1)
            throw new InvalidDataException(T("Clé de récupération illisible.", "Unreadable recovery key."));
        int len = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(magic.Length + 1));
        if (data.Length <= magic.Length + 3 + len) throw new InvalidDataException(T("Clé de récupération illisible.", "Unreadable recovery key."));
        return (data[(magic.Length + 3)..(magic.Length + 3 + len)], data[(magic.Length + 3 + len)..]);
    }

    internal static string NewCode()
    {
        var sb = new StringBuilder(CodeDigits);
        for (int i = 0; i < CodeDigits; i++) sb.Append((char)('0' + RandomNumberGenerator.GetInt32(10)));
        return sb.ToString();
    }

    /// <summary>Présentation papier : 8 groupes de 6 chiffres.</summary>
    public static string FormatCode(string digits) =>
        string.Join("-", Enumerable.Range(0, digits.Length / 6).Select(i => digits.Substring(i * 6, 6)));

    internal static string NormalizeCode(string code)
    {
        var digits = new string(code.Where(c => c != ' ' && c != '-').ToArray());
        if (digits.Length != CodeDigits || !digits.All(char.IsAsciiDigit))
            throw new UnauthorizedAccessException(T($"Le code doit comporter {CodeDigits} chiffres.", $"The code must have {CodeDigits} digits."));
        return digits;
    }

    internal static byte[] DeriveKey(string digits, byte[] salt, Argon2Parameters p)
    {
        Files.ShareLimits.Check(p); // paramètres lus dans un fichier qui peut venir du partage
        var password = Encoding.ASCII.GetBytes(digits);
        try
        {
            using var argon = new Argon2id(password)
            {
                Salt = salt, MemorySize = p.MemoryKiB, Iterations = p.Iterations, DegreeOfParallelism = p.Parallelism,
            };
            return argon.GetBytes(Primitives.KeySize);
        }
        finally { CryptographicOperations.ZeroMemory(password); }
    }

    private static byte[] Aad(string label, byte[] publicKey) =>
        Primitives.Concat("ALGS-recuperation-v1"u8.ToArray(), Encoding.UTF8.GetBytes(label), publicKey);
}
