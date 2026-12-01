using System.Security.Cryptography;
using System.Text;
using Algosafe.Core.Crypto;
using Konscious.Security.Cryptography;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Recovery;

/// <summary>Partie publique d'une clé de récupération (responsable de service, responsable des services, direction…).</summary>
public sealed record RecoveryPublicKey(string Label, byte[] PublicKey)
{
    [System.Text.Json.Serialization.JsonIgnore] public byte[] Fingerprint => Primitives.Sha256(PublicKey);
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
/// </summary>
public static class RecoveryKeys
{
    public const int CodeDigits = 48;
    private const int RsaBits = 3072;

    /// <summary>Crée une clé de récupération et renvoie le code papier à remettre au détenteur.</summary>
    public static (RecoveryPublicKey Public, RecoveryPrivateFile Private, string Code) Generate(
        string label, Argon2Parameters? argon2 = null)
    {
        argon2 ??= Argon2Parameters.Default;
        using var rsa = RSA.Create(RsaBits);
        var publicKey = rsa.ExportSubjectPublicKeyInfo();
        var code = NewCode();
        var salt = RandomNumberGenerator.GetBytes(16);
        var pkcs8 = rsa.ExportPkcs8PrivateKey();
        var kek = DeriveKey(code, salt, argon2);
        try
        {
            var encrypted = Primitives.Seal(kek, pkcs8, Aad(label, publicKey));
            return (new RecoveryPublicKey(label, publicKey),
                new RecoveryPrivateFile(label, publicKey, salt, argon2, encrypted), FormatCode(code));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pkcs8);
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    /// <summary>Ouvre la clé privée avec le code papier (espaces et tirets ignorés).</summary>
    public static RSA Open(RecoveryPrivateFile file, string code)
    {
        var digits = NormalizeCode(code);
        var kek = DeriveKey(digits, file.Salt, file.Argon2);
        byte[] pkcs8;
        try { pkcs8 = Primitives.Open(kek, file.EncryptedPrivateKey, Aad(file.Label, file.PublicKey)); }
        catch (CryptographicException) { throw new UnauthorizedAccessException(T("Code de récupération incorrect.", "Incorrect recovery code.")); }
        finally { CryptographicOperations.ZeroMemory(kek); }
        try
        {
            var rsa = RSA.Create();
            rsa.ImportPkcs8PrivateKey(pkcs8, out _);
            return rsa;
        }
        finally { CryptographicOperations.ZeroMemory(pkcs8); }
    }

    public static byte[] Wrap(byte[] publicKey, ReadOnlySpan<byte> secret)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(publicKey, out _);
        return rsa.Encrypt(secret.ToArray(), RSAEncryptionPadding.OaepSHA256);
    }

    public static byte[] Unwrap(RSA privateKey, byte[] envelope) =>
        privateKey.Decrypt(envelope, RSAEncryptionPadding.OaepSHA256);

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
