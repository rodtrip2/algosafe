using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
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
    Argon2Parameters Argon2, byte[] EncryptedPrivateKey,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<RecoverySecurityKey>? SecurityKeys = null);

/// <summary>
/// Clé de sécurité FIDO2 (YubiKey…) qui ouvre une clé de récupération sans son code papier (0.36.0). La même clé privée est
/// chiffrée une deuxième fois (AES-256-GCM) par une clé tirée du secret PRF / hmac-secret de la clé de sécurité, qui ne
/// sort jamais d'elle et demande son code PIN et un toucher. Le code papier reste valable : il est le secours ultime.
/// Champ facultatif : un agent plus ancien l'ignore et ouvre toujours la clé avec le code.
/// </summary>
/// <param name="Label">Nom donné par le détenteur (« YubiKey principale »…).</param>
/// <param name="RpId">Identifiant FIDO2 sous lequel l'identifiant de clé a été créé.</param>
/// <param name="CredentialId">Identifiant de clé FIDO2 (non résidente : rien n'est stocké sur la clé de sécurité).</param>
/// <param name="EncryptedPrivateKey">Clé privée de récupération scellée par la clé tirée du secret PRF.</param>
public sealed record RecoverySecurityKey(string Label, string RpId, byte[] CredentialId, byte[] EncryptedPrivateKey);

/// <summary>Clé de sécurité FIDO2 qui sait calculer le secret PRF (hmac-secret) d'un identifiant de clé.</summary>
public interface IPrfSecurityKey
{
    /// <summary>Crée un identifiant de clé (PIN + toucher) avec PRF activé ; renvoie son identifiant.</summary>
    byte[] Register(string rpId, string label);

    /// <summary>
    /// Demande une clé de sécurité qui connaît l'un des <paramref name="credentialIds"/> (PIN + toucher) et renvoie l'identifiant
    /// utilisé et le secret PRF (32 octets) calculé pour <paramref name="salt"/>.
    /// </summary>
    (byte[] CredentialId, byte[] Output) Evaluate(string rpId, IReadOnlyList<byte[]> credentialIds, byte[] salt);
}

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
        var plain = DecryptWithCode(file, code);
        try { return FromPlain(file, plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private static byte[] DecryptWithCode(RecoveryPrivateFile file, string code)
    {
        var digits = NormalizeCode(code);
        var kek = DeriveKey(digits, file.Salt, file.Argon2);
        try { return Primitives.Open(kek, file.EncryptedPrivateKey, Aad(file.Label, file.PublicKey)); }
        catch (CryptographicException) { throw new UnauthorizedAccessException(T("Code de récupération incorrect.", "Incorrect recovery code.")); }
        finally { CryptographicOperations.ZeroMemory(kek); }
    }

    /// <summary>Clé ouverte à partir de la clé privée en clair (PKCS#8 RSA, ou « ALGr » pour une clé hybride) ; vérifie la clé publique.</summary>
    private static RecoveryKey FromPlain(RecoveryPrivateFile file, byte[] plain)
    {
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
            if (!ReferenceEquals(pkcs8, plain)) CryptographicOperations.ZeroMemory(pkcs8);
            if (kemPrivate is not null) CryptographicOperations.ZeroMemory(kemPrivate);
        }
    }

    /// <summary>Identifiant FIDO2 des clés de sécurité de récupération (domaine de l'éditeur ; aucune page web n'est appelée).</summary>
    public const string SecurityKeyRpId = "algosafe.fr";

    /// <summary>Vrai si au moins une clé de sécurité peut ouvrir cette clé de récupération.</summary>
    public static bool HasSecurityKeys(RecoveryPrivateFile file) => file.SecurityKeys is { Count: > 0 };

    /// <summary>
    /// Ajoute une clé de sécurité FIDO2 qui ouvrira la clé de récupération sans le code papier. Le code est demandé une fois
    /// (il prouve qu'on détient la clé) ; il reste valable ensuite. Renvoie le fichier à réécrire.
    /// </summary>
    public static RecoveryPrivateFile AddSecurityKey(RecoveryPrivateFile file, string code, IPrfSecurityKey device, string label)
    {
        label = label.Trim();
        if (label.Length == 0) throw new ArgumentException(T("Donnez un nom à la clé de sécurité (par exemple « YubiKey principale »).", "Name the security key (for example \"Main YubiKey\")."));
        var existing = file.SecurityKeys ?? [];
        if (existing.Any(k => string.Equals(k.Label, label, StringComparison.CurrentCultureIgnoreCase)))
            throw new ArgumentException(T($"Une clé de sécurité « {label} » est déjà enregistrée pour cette clé de récupération.", $"A security key \"{label}\" is already registered for this recovery key."));
        var plain = DecryptWithCode(file, code);
        try
        {
            using (FromPlain(file, plain)) { } // vérifie que la clé privée correspond bien à la clé publique
            var credentialId = device.Register(SecurityKeyRpId, label);
            var (usedId, output) = device.Evaluate(SecurityKeyRpId, [credentialId], SecurityKeySalt(file));
            try
            {
                if (!usedId.AsSpan().SequenceEqual(credentialId)) throw new CryptographicException(T("La clé de sécurité a répondu avec un autre identifiant.", "The security key answered with another credential."));
                var key = SecurityKeyKek(output, credentialId);
                try
                {
                    var sealedKey = Primitives.Seal(key, plain, SecurityKeyAad(file, credentialId));
                    return file with { SecurityKeys = [.. existing, new RecoverySecurityKey(label, SecurityKeyRpId, credentialId, sealedKey)] };
                }
                finally { CryptographicOperations.ZeroMemory(key); }
            }
            finally { CryptographicOperations.ZeroMemory(output); }
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    /// <summary>Retire une clé de sécurité (perdue, rendue…). Rien à demander : sans elle, on ouvre toujours avec le code.</summary>
    public static RecoveryPrivateFile RemoveSecurityKey(RecoveryPrivateFile file, string label)
    {
        var existing = file.SecurityKeys ?? [];
        var kept = existing.Where(k => !string.Equals(k.Label, label.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();
        if (kept.Count == existing.Count) throw new ArgumentException(T($"Aucune clé de sécurité « {label} » pour cette clé de récupération.", $"No security key \"{label}\" for this recovery key."));
        return file with { SecurityKeys = kept.Count == 0 ? null : kept };
    }

    /// <summary>Ouvre la clé privée avec l'une de ses clés de sécurité FIDO2 (PIN + toucher), sans le code papier.</summary>
    public static RecoveryKey OpenWithSecurityKey(RecoveryPrivateFile file, IPrfSecurityKey device)
    {
        if (!HasSecurityKeys(file)) throw new InvalidOperationException(T("Aucune clé de sécurité n'est enregistrée pour cette clé de récupération : utilisez le code papier.", "No security key is registered for this recovery key: use the paper code."));
        var locks = file.SecurityKeys!;
        var rpId = locks[0].RpId;
        var (usedId, output) = device.Evaluate(rpId, locks.Where(l => l.RpId == rpId).Select(l => l.CredentialId).ToList(), SecurityKeySalt(file));
        byte[]? key = null, plain = null;
        try
        {
            var found = locks.FirstOrDefault(l => l.RpId == rpId && l.CredentialId.AsSpan().SequenceEqual(usedId))
                ?? throw new UnauthorizedAccessException(T("Cette clé de sécurité n'est pas enregistrée pour cette clé de récupération.", "This security key is not registered for this recovery key."));
            key = SecurityKeyKek(output, found.CredentialId);
            try { plain = Primitives.Open(key, found.EncryptedPrivateKey, SecurityKeyAad(file, found.CredentialId)); }
            catch (CryptographicException) { throw new UnauthorizedAccessException(T($"La clé de sécurité « {found.Label} » n'ouvre pas cette clé de récupération.", $"The security key \"{found.Label}\" does not open this recovery key.")); }
            return FromPlain(file, plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(output);
            if (key is not null) CryptographicOperations.ZeroMemory(key);
            if (plain is not null) CryptographicOperations.ZeroMemory(plain);
        }
    }

    // Sel PRF commun à toutes les clés de sécurité d'une clé de récupération : une seule demande suffit, quelle que soit la
    // clé branchée. Il n'a pas à être secret (le secret est dans la clé de sécurité) ; il lie la sortie à cette clé publique.
    private static byte[] SecurityKeySalt(RecoveryPrivateFile file) =>
        Primitives.Sha256(Primitives.Concat("ALGS-recuperation-fido2-sel-v1\0"u8.ToArray(), file.PublicKey));

    private static byte[] SecurityKeyKek(byte[] prfOutput, byte[] credentialId) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, prfOutput, Primitives.KeySize, info: Primitives.Concat("ALGS-recuperation-fido2-v1"u8.ToArray(), credentialId));

    private static byte[] SecurityKeyAad(RecoveryPrivateFile file, byte[] credentialId) =>
        Primitives.Concat("ALGS-recuperation-fido2-v1"u8.ToArray(), Encoding.UTF8.GetBytes(file.Label), file.PublicKey, credentialId);

    /// <summary>
    /// Passe une clé de récupération existante en post-quantique en gardant son code papier et sa clé RSA : elle ouvre
    /// toujours les anciennes enveloppes, et la nouvelle clé publique (« ALGR ») sert aux enveloppes suivantes. La
    /// liste des services doit ensuite noter la nouvelle clé publique (empreinte nouvelle, à vérifier de nouveau).
    /// Les clés de sécurité FIDO2 ne suivent pas (elles scellaient l'ancienne clé privée) : à enregistrer de nouveau.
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
