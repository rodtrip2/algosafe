using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Algosafe.Core.Crypto;
using Algosafe.Core.Recovery;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Keys;

/// <summary>
/// Protection des clés privées d'une identité sans domaine sur le poste : compte Windows (DPAPI « LOCAL=user »),
/// puce TPM ou clé de sécurité. <see cref="Kind"/> est noté dans le fichier local pour rouvrir avec la bonne méthode.
/// </summary>
public interface ILocalKeyProtection
{
    string Kind { get; }
    byte[] Protect(ReadOnlySpan<byte> secret);

    /// <summary>Déchiffre ; lève <see cref="UnauthorizedAccessException"/> si la protection ne s'ouvre pas.</summary>
    byte[] Unprotect(byte[] blob);
}

/// <summary>Protection par le compte Windows de l'utilisateur sur ce poste (DPAPI-NG « LOCAL=user »), sans saisie.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsAccountKeyProtection : ILocalKeyProtection
{
    public string Kind => "compte-windows";
    public byte[] Protect(ReadOnlySpan<byte> secret) => DpapiNgProtector.ProtectWith("LOCAL=user", secret);
    public byte[] Unprotect(byte[] blob) => DpapiNgProtector.UnprotectBlob(blob, out var status)
        ?? throw new UnauthorizedAccessException(T($"La clé de ce poste ne s'ouvre pas pour ce compte Windows (0x{status:X8}).", $"This PC's key does not open for this Windows account (0x{status:X8})."));
}

/// <summary>Copie de secours des clés privées, chiffrée par le code papier (Argon2id puis AES-256-GCM).</summary>
public sealed record PaperBackup(byte[] Salt, Argon2Parameters Argon2, byte[] Encrypted);

/// <summary>Clés privées d'une identité sans domaine, protégées sur ce poste (fichier local, jamais sur le partage).</summary>
public sealed record LocalIdentity(string Id, string Name, byte[] SigningPublicKey, byte[] AgreementPublicKey,
    string Protection, byte[] ProtectedSigningKey, byte[] ProtectedAgreementKey);

/// <summary>
/// Identité sans domaine ouverte : clé de signature et clé d'échange, soit ECDH P-256 (identités créées jusqu'ici),
/// soit hybride ECDH P-384 + ML-KEM-1024 (post-quantique, voir <see cref="PostQuantum"/>).
/// </summary>
public sealed class OpenedIdentity : IDisposable
{
    private readonly byte[]? _hybridAgreement;

    internal OpenedIdentity(string id, string name, SigningKey signing, ECDiffieHellman agreement)
    {
        Id = id; Name = name; Signing = signing; Agreement = agreement;
        AgreementPublicKey = agreement.ExportSubjectPublicKeyInfo();
    }

    internal OpenedIdentity(string id, string name, SigningKey signing, byte[] hybridAgreementPrivate)
    {
        Id = id; Name = name; Signing = signing;
        _hybridAgreement = (byte[])hybridAgreementPrivate.Clone();
        AgreementPublicKey = PostQuantum.KemPublicKeyOf(hybridAgreementPrivate);
    }

    public string Id { get; }
    public string Name { get; }
    public SigningKey Signing { get; }

    /// <summary>Clé d'échange ECDH P-256 ; null pour une identité hybride.</summary>
    public ECDiffieHellman? Agreement { get; }

    public byte[] AgreementPublicKey { get; }

    /// <summary>Vrai pour une identité post-quantique (signature et échange hybrides).</summary>
    public bool IsHybrid => _hybridAgreement is not null;

    internal byte[] ExportAgreementPrivate() => _hybridAgreement is { } h ? (byte[])h.Clone() : Agreement!.ExportPkcs8PrivateKey();

    internal byte[]? TryUnwrapHybrid(byte[] blob, string context) =>
        _hybridAgreement is null ? null : PostQuantum.TryOpen(_hybridAgreement, blob, context);

    public void Dispose()
    {
        Signing.Dispose();
        Agreement?.Dispose();
        if (_hybridAgreement is not null) CryptographicOperations.ZeroMemory(_hybridAgreement);
    }
}

/// <summary>
/// Identité Algosafe d'une personne hors domaine : sa clé de signature (ECDSA P-256) et une clé d'échange (ECDH P-256)
/// signée par la première. Son identifiant (« K- » + empreinte de la clé de signature) remplace le SID dans les listes
/// d'accès ; la clé de dossier lui est remise chiffrée pour sa clé publique (ECDH éphémère, HKDF-SHA256, AES-256-GCM).
/// <para>
/// Identité hybride (post-quantique) : signature ECDSA P-384 + ML-DSA-87 et échange ECDH P-384 + ML-KEM-1024 ; ses
/// enveloppes sont celles de <see cref="PostQuantum.Seal"/>. Les deux sortes cohabitent dans un même dossier.
/// </para>
/// </summary>
public static class OffDomainIdentity
{
    public const string Prefix = "K-";
    private const int IdHexLength = 32;
    private static readonly byte[] EnvelopeMagic = "ASK1"u8.ToArray();
    private static readonly byte[] AgreementContext = "Algosafe-cle-d-echange-v1"u8.ToArray();
    private static readonly byte[] BackupContext = "Algosafe-copie-de-secours-v1"u8.ToArray();
    private static readonly byte[] HkdfInfo = "Algosafe ecdh-p256 v1"u8.ToArray();

    public static bool IsKeyId(string id) => id.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>Identifiant d'une personne sans domaine : « K- » et les 128 premiers bits de l'empreinte de sa clé de signature.</summary>
    public static string IdFor(ReadOnlySpan<byte> signingPublicKey) =>
        Prefix + Convert.ToHexStringLower(SigningPublicKey.FingerprintOf(signingPublicKey))[..IdHexLength];

    /// <summary>
    /// Crée une identité : les clés privées sont protégées sur ce poste, et une copie de secours chiffrée par un code papier
    /// (affiché une seule fois) part dans la fiche publique, pour retrouver l'identité sur un autre poste.
    /// </summary>
    /// <param name="hybrid">Identité post-quantique (signature et échange hybrides) ; par défaut selon <see cref="PostQuantumPolicy"/>.</param>
    public static (IdentityRecord Public, LocalIdentity Local, string Code) Create(string name, ILocalKeyProtection protection,
        Argon2Parameters? argon2 = null, bool? hybrid = null)
    {
        name = CheckName(name);
        bool pq = hybrid ?? PostQuantumPolicy.NewKeysHybrid;
        using var signing = pq ? SigningKey.GenerateHybrid() : SigningKey.Generate();
        byte[] agreementPublic, agreementPrivate;
        if (pq) (agreementPublic, agreementPrivate) = PostQuantum.GenerateKemKeyPair();
        else
        {
            using var agreement = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            agreementPublic = agreement.ExportSubjectPublicKeyInfo();
            agreementPrivate = agreement.ExportPkcs8PrivateKey();
        }
        var id = IdFor(signing.PublicKey);
        var signingPrivate = signing.ExportPrivate();
        var digits = RecoveryKeys.NewCode();
        try
        {
            var backup = SealBackup(id, digits, signingPrivate, agreementPrivate, argon2 ?? Argon2Parameters.Default);
            var record = new IdentityRecord(id, signing.PublicKey, [])
            {
                Name = name,
                AgreementPublicKey = agreementPublic,
                AgreementSignature = signing.Sign(AgreementSignedBytes(id, name, agreementPublic)),
                Backup = backup,
            };
            var local = new LocalIdentity(id, name, signing.PublicKey, agreementPublic, protection.Kind,
                protection.Protect(signingPrivate), protection.Protect(agreementPrivate));
            return (record, local, RecoveryKeys.FormatCode(digits));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(signingPrivate);
            CryptographicOperations.ZeroMemory(agreementPrivate);
        }
    }

    /// <summary>Retrouve une identité sur un nouveau poste avec le code papier, et la protège sur ce poste.</summary>
    public static LocalIdentity Restore(IdentityRecord record, string code, ILocalKeyProtection protection)
    {
        var agreementPublic = Verify(record);
        var backup = record.Backup ?? throw new InvalidDataException(T("Cette fiche n'a pas de copie de secours.", "This record has no backup copy."));
        var digits = RecoveryKeys.NormalizeCode(code);
        var kek = RecoveryKeys.DeriveKey(digits, backup.Salt, backup.Argon2);
        byte[] plain;
        try { plain = Primitives.Open(kek, backup.Encrypted, Primitives.Concat(BackupContext, Encoding.UTF8.GetBytes(record.Sid))); }
        catch (CryptographicException) { throw new UnauthorizedAccessException(T("Code papier incorrect.", "Incorrect paper code.")); }
        finally { CryptographicOperations.ZeroMemory(kek); }
        try
        {
            var (signingPrivate, agreementPrivate) = SplitBackup(plain);
            using (var opened = Open(record.Sid, record.Name!, signingPrivate, agreementPrivate))
                if (!opened.Signing.PublicKey.AsSpan().SequenceEqual(record.PublicKey)
                    || !opened.AgreementPublicKey.AsSpan().SequenceEqual(agreementPublic))
                    throw new InvalidDataException(T("La copie de secours ne correspond pas à la fiche.", "The backup copy does not match the record."));
            return new LocalIdentity(record.Sid, record.Name!, record.PublicKey, agreementPublic, protection.Kind,
                protection.Protect(signingPrivate), protection.Protect(agreementPrivate));
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    /// <summary>
    /// Essaie le code papier de cette fiche sans rien changer sur ce poste (0.50.0, essai des codes). Lève
    /// <see cref="UnauthorizedAccessException"/> si le code est faux.
    /// </summary>
    public static void CheckPaperCode(IdentityRecord record, string code) => Restore(record, code, NoProtection.Instance);

    /// <summary>Protection qui ne garde rien : sert à vérifier un code papier sans enregistrer de clé.</summary>
    private sealed class NoProtection : ILocalKeyProtection
    {
        public static readonly NoProtection Instance = new();
        public string Kind => "essai";
        public byte[] Protect(ReadOnlySpan<byte> secret) => [];
        public byte[] Unprotect(byte[] blob) => throw new NotSupportedException();
    }

    /// <summary>Ouvre l'identité de ce poste.</summary>
    public static OpenedIdentity Open(LocalIdentity local, ILocalKeyProtection protection)
    {
        if (local.Protection != protection.Kind)
            throw new InvalidOperationException(T($"Cette identité est protégée par « {local.Protection} », pas par « {protection.Kind} ».", $"This identity is protected by \"{local.Protection}\", not by \"{protection.Kind}\"."));
        var signingPrivate = protection.Unprotect(local.ProtectedSigningKey);
        var agreementPrivate = protection.Unprotect(local.ProtectedAgreementKey);
        try
        {
            var opened = Open(local.Id, local.Name, signingPrivate, agreementPrivate);
            if (opened.Id != IdFor(opened.Signing.PublicKey) || !opened.Signing.PublicKey.AsSpan().SequenceEqual(local.SigningPublicKey)
                || !opened.AgreementPublicKey.AsSpan().SequenceEqual(local.AgreementPublicKey))
            {
                opened.Dispose();
                throw new InvalidDataException(T("Fichier d'identité de ce poste incohérent.", "Inconsistent identity file on this PC."));
            }
            return opened;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(signingPrivate);
            CryptographicOperations.ZeroMemory(agreementPrivate);
        }
    }

    /// <summary>Change la protection locale (par exemple du compte Windows vers le TPM) sans changer d'identité.</summary>
    public static LocalIdentity Reprotect(LocalIdentity local, ILocalKeyProtection from, ILocalKeyProtection to)
    {
        using var opened = Open(local, from);
        var signingPrivate = opened.Signing.ExportPrivate();
        var agreementPrivate = opened.ExportAgreementPrivate();
        try { return local with { Protection = to.Kind, ProtectedSigningKey = to.Protect(signingPrivate), ProtectedAgreementKey = to.Protect(agreementPrivate) }; }
        finally
        {
            CryptographicOperations.ZeroMemory(signingPrivate);
            CryptographicOperations.ZeroMemory(agreementPrivate);
        }
    }

    /// <summary>
    /// Vérifie une fiche sans domaine (identifiant tiré de la clé de signature, clé d'échange signée par elle) et renvoie
    /// sa clé d'échange publique. Une fiche glissée dans l'annuaire avec la clé de signature de quelqu'un d'autre échoue ici.
    /// </summary>
    public static byte[] Verify(IdentityRecord record)
    {
        if (!IsKeyId(record.Sid) || record.Sid != IdFor(record.PublicKey))
            throw new InvalidDataException(T("Identifiant sans domaine incohérent avec sa clé de signature.", "No-domain identifier inconsistent with its signing key."));
        if (record.Name is null || record.AgreementPublicKey is null || record.AgreementSignature is null)
            throw new InvalidDataException(T("Fiche sans domaine incomplète.", "Incomplete no-domain record."));
        if (!SigningPublicKey.Verify(record.PublicKey, AgreementSignedBytes(record.Sid, record.Name, record.AgreementPublicKey), record.AgreementSignature))
            throw new InvalidDataException(T("La clé d'échange de cette fiche n'est pas signée par sa clé de signature.", "This record's exchange key is not signed by its signing key."));
        // Une identité hybride a ses deux clés hybrides, une ancienne ses deux clés P-256 : pas de mélange.
        bool hybridSigning = SigningPublicKey.IsHybrid(record.PublicKey);
        if (PostQuantum.IsKemPublicKey(record.AgreementPublicKey))
        {
            if (!hybridSigning) throw new InvalidDataException(T("Clé d'échange inattendue.", "Unexpected exchange key."));
            try { PostQuantum.Encapsulate(record.AgreementPublicKey, "verification"); }
            catch (CryptographicException) { throw new InvalidDataException(T("Clé d'échange inattendue.", "Unexpected exchange key.")); }
            return record.AgreementPublicKey;
        }
        if (hybridSigning) throw new InvalidDataException(T("Clé d'échange inattendue.", "Unexpected exchange key."));
        using var check = ECDiffieHellman.Create();
        check.ImportSubjectPublicKeyInfo(record.AgreementPublicKey, out _);
        if (check.KeySize != 256) throw new InvalidDataException(T("Clé d'échange inattendue.", "Unexpected exchange key."));
        return record.AgreementPublicKey;
    }

    public static bool IsEnvelope(byte[] blob) => blob.AsSpan().StartsWith(EnvelopeMagic) || PostQuantum.IsEnvelope(blob);

    /// <summary>Usage noté dans une enveloppe hybride de membre : elle ne vaut que pour ce destinataire.</summary>
    internal static string MemberContext(string recipientId) => "membre/" + recipientId;

    /// <summary>Chiffre un secret (clé de dossier) pour la clé d'échange d'une personne sans domaine.</summary>
    public static byte[] Wrap(string recipientId, byte[] agreementPublicKey, ReadOnlySpan<byte> secret)
    {
        if (PostQuantum.IsKemPublicKey(agreementPublicKey)) return PostQuantum.Seal(agreementPublicKey, MemberContext(recipientId), secret);
        using var recipient = ECDiffieHellman.Create();
        recipient.ImportSubjectPublicKeyInfo(agreementPublicKey, out _);
        using var ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var ephemeralPublic = ephemeral.ExportSubjectPublicKeyInfo();
        var key = EnvelopeKey(ephemeral.DeriveRawSecretAgreement(recipient.PublicKey), ephemeralPublic, agreementPublicKey);
        try
        {
            var sealedSecret = Primitives.Seal(key, secret, EnvelopeAad(recipientId));
            var blob = new byte[EnvelopeMagic.Length + 2 + ephemeralPublic.Length + sealedSecret.Length];
            EnvelopeMagic.CopyTo(blob, 0);
            BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(EnvelopeMagic.Length), (ushort)ephemeralPublic.Length);
            ephemeralPublic.CopyTo(blob, EnvelopeMagic.Length + 2);
            sealedSecret.CopyTo(blob, EnvelopeMagic.Length + 2 + ephemeralPublic.Length);
            return blob;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>Ouvre une enveloppe destinée à cette identité ; null si elle est destinée à quelqu'un d'autre ou altérée.</summary>
    public static byte[]? TryUnwrap(OpenedIdentity me, byte[] blob)
    {
        if (PostQuantum.IsEnvelope(blob)) return me.TryUnwrapHybrid(blob, MemberContext(me.Id));
        if (me.Agreement is null || !blob.AsSpan().StartsWith(EnvelopeMagic) || blob.Length < EnvelopeMagic.Length + 2) return null;
        int len = BinaryPrimitives.ReadUInt16BigEndian(blob.AsSpan(EnvelopeMagic.Length));
        int start = EnvelopeMagic.Length + 2;
        if (blob.Length < start + len + Primitives.NonceSize + Primitives.TagSize) return null;
        var ephemeralPublic = blob.AsSpan(start, len).ToArray();
        byte[]? key = null;
        try
        {
            using var peer = ECDiffieHellman.Create();
            peer.ImportSubjectPublicKeyInfo(ephemeralPublic, out _);
            key = EnvelopeKey(me.Agreement.DeriveRawSecretAgreement(peer.PublicKey), ephemeralPublic, me.AgreementPublicKey);
            return Primitives.Open(key, blob.AsSpan(start + len), EnvelopeAad(me.Id));
        }
        catch (CryptographicException) { return null; }
        finally { if (key is not null) CryptographicOperations.ZeroMemory(key); }
    }

    private static byte[] EnvelopeKey(byte[] shared, byte[] ephemeralPublic, byte[] recipientPublic)
    {
        try { return HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, Primitives.KeySize, Primitives.Sha256(Primitives.Concat(ephemeralPublic, recipientPublic)), HkdfInfo); }
        finally { CryptographicOperations.ZeroMemory(shared); }
    }

    private static byte[] EnvelopeAad(string recipientId) => Primitives.Concat(EnvelopeMagic, Encoding.UTF8.GetBytes(recipientId));

    private static byte[] AgreementSignedBytes(string id, string name, byte[] agreementPublic)
    {
        var idBytes = Encoding.UTF8.GetBytes(id);
        var nameBytes = Encoding.UTF8.GetBytes(name);
        return Primitives.Concat(AgreementContext, Primitives.UInt32BE((uint)idBytes.Length), idBytes,
            Primitives.UInt32BE((uint)nameBytes.Length), nameBytes, agreementPublic);
    }

    private static PaperBackup SealBackup(string id, string digits, byte[] signingPrivate, byte[] agreementPrivate, Argon2Parameters argon2)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var kek = RecoveryKeys.DeriveKey(digits, salt, argon2);
        var plain = Primitives.Concat(Primitives.UInt32BE((uint)signingPrivate.Length), signingPrivate, agreementPrivate);
        try { return new PaperBackup(salt, argon2, Primitives.Seal(kek, plain, Primitives.Concat(BackupContext, Encoding.UTF8.GetBytes(id)))); }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static (byte[] Signing, byte[] Agreement) SplitBackup(byte[] plain)
    {
        if (plain.Length < 4) throw new InvalidDataException(T("Copie de secours illisible.", "Unreadable backup copy."));
        int len = (int)BinaryPrimitives.ReadUInt32BigEndian(plain);
        if (len <= 0 || 4 + len >= plain.Length) throw new InvalidDataException(T("Copie de secours illisible.", "Unreadable backup copy."));
        return (plain[4..(4 + len)], plain[(4 + len)..]);
    }

    private static OpenedIdentity Open(string id, string name, byte[] signingPrivate, byte[] agreementPrivate)
    {
        var signing = SigningKey.ImportPrivate(signingPrivate);
        if (agreementPrivate.AsSpan().StartsWith(PostQuantum.KemPrivateMagic))
        {
            try { return new OpenedIdentity(id, name, signing, agreementPrivate); }
            catch { signing.Dispose(); throw; }
        }
        var agreement = ECDiffieHellman.Create();
        try { agreement.ImportPkcs8PrivateKey(agreementPrivate, out _); }
        catch { signing.Dispose(); agreement.Dispose(); throw; }
        return new OpenedIdentity(id, name, signing, agreement);
    }

    private static string CheckName(string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 100 || name.Any(char.IsControl))
            throw new ArgumentException(T("Nom vide, trop long ou avec des caractères de contrôle.", "Name empty, too long or with control characters."), nameof(name));
        return name;
    }
}

/// <summary>
/// Protecteur des enveloppes de membres qui gère les deux sortes de membres : les comptes du domaine (DPAPI-NG,
/// <paramref name="domain"/>) et les personnes sans domaine (« K-… », clé publique lue et vérifiée dans l'annuaire).
/// Sur un poste sans domaine, <paramref name="domain"/> est null et l'identité courante est <paramref name="own"/>.
/// </summary>
public sealed class IdentityProtector(IMemberKeyProtector? domain, IdentityStore? directory, OpenedIdentity? own) : IMemberKeyProtector
{
    /// <summary>Identité sans domaine de ce poste (null pour un compte du domaine).</summary>
    public OpenedIdentity? Own => own;

    /// <summary>Protecteur du domaine (null sur un poste sans domaine).</summary>
    public IMemberKeyProtector? Domain => domain;

    /// <summary>
    /// Clé privée post-quantique du compte du domaine courant (voir <see cref="DomainPostQuantum"/>), si ce poste l'a :
    /// elle retire l'enveloppe extérieure des enveloppes imbriquées.
    /// </summary>
    public byte[]? DomainPostQuantumKey { get => _postQuantumSource?.Invoke() ?? _postQuantumKey; init => _postQuantumKey = value; }

    /// <summary>Source de <see cref="DomainPostQuantumKey"/> relue à chaque usage (clé créée ou retrouvée pendant que l'agent tourne).</summary>
    public Func<byte[]?>? DomainPostQuantumKeySource { init => _postQuantumSource = value; }

    private readonly byte[]? _postQuantumKey;
    private readonly Func<byte[]?>? _postQuantumSource;

    public string CurrentUserSid => own?.Id ?? domain?.CurrentUserSid
        ?? throw new InvalidOperationException(T("Aucune identité sur ce poste : créez-la d'abord.", "No identity on this PC: create it first."));

    public byte[] Protect(string sid, ReadOnlySpan<byte> secret) => Protect(sid, secret, null);

    public byte[] Protect(string sid, ReadOnlySpan<byte> secret, byte[]? memberSigningKey)
    {
        if (OffDomainIdentity.IsKeyId(sid))
        {
            // Pour soi-même, la clé publique est déjà connue : pas besoin de l'annuaire (sauvegarde d'un dossier personnel…).
            if (own is not null && own.Id == sid) return OffDomainIdentity.Wrap(sid, own.AgreementPublicKey, secret);
            var record = (directory ?? throw new InvalidOperationException(T("Annuaire inconnu : impossible de chiffrer pour un membre sans domaine.", "Unknown directory: cannot encrypt for a no-domain member.")))
                .Find(sid) ?? throw new InvalidOperationException(T($"Fiche introuvable dans l'annuaire pour {sid}.", $"Record not found in the directory for {sid}."));
            if (record.Sid != sid) throw new InvalidDataException(T("Fiche de l'annuaire rangée sous un autre identifiant.", "Directory record stored under another identifier."));
            return OffDomainIdentity.Wrap(sid, OffDomainIdentity.Verify(record), secret);
        }
        var inner = (domain ?? throw new InvalidOperationException(T("Ce poste n'est pas dans un domaine : impossible de chiffrer pour un compte du domaine.", "This PC is not in a domain: cannot encrypt for a domain account.")))
            .Protect(sid, secret);
        // Membre du domaine qui a une clé post-quantique signée dans sa fiche : enveloppe imbriquée.
        return DomainPostQuantumPublicKey(sid, memberSigningKey) is { } pq ? DomainPostQuantum.Wrap(sid, pq, inner) : inner;
    }

    public bool ProtectsPostQuantum(string sid, byte[]? memberSigningKey)
    {
        try
        {
            if (!OffDomainIdentity.IsKeyId(sid)) return domain is not null && DomainPostQuantumPublicKey(sid, memberSigningKey) is not null;
            if (own is not null && own.Id == sid) return own.IsHybrid;
            var record = directory?.Find(sid);
            return record is not null && record.Sid == sid && PostQuantum.IsKemPublicKey(OffDomainIdentity.Verify(record));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException
                                       or System.Security.Cryptography.CryptographicException) { return false; }
    }

    /// <summary>Clé post-quantique vérifiée d'un compte du domaine, lue dans sa fiche de l'annuaire ; null s'il n'en a pas.</summary>
    private byte[]? DomainPostQuantumPublicKey(string sid, byte[]? memberSigningKey)
    {
        IdentityRecord? fiche = null;
        try { fiche = directory?.Find(sid); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException) { }
        // Fiche d'une autre clé de signature que celle de la liste d'accès (fiche falsifiée) : enveloppe DPAPI-NG seule,
        // pour qu'une fausse clé post-quantique ne rende pas le dossier illisible pour le vrai membre.
        if (memberSigningKey is not null && fiche is not null && !fiche.PublicKey.AsSpan().SequenceEqual(memberSigningKey)) fiche = null;
        return fiche is not null && fiche.Sid == sid ? DomainPostQuantum.VerifiedPublicKey(fiche) : null;
    }

    public byte[]? TryUnprotect(byte[] blob)
    {
        if (!OffDomainIdentity.IsEnvelope(blob)) return domain?.TryUnprotect(blob);
        if (own is not null) return OffDomainIdentity.TryUnwrap(own, blob);
        if (domain is null || DomainPostQuantumKey is null) return null;
        var inner = DomainPostQuantum.Unwrap(domain.CurrentUserSid, DomainPostQuantumKey, blob);
        return inner is null ? null : domain.TryUnprotect(inner);
    }
}
