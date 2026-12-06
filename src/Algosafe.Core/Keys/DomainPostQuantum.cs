using System.Security.Cryptography;
using System.Text;
using Algosafe.Core.Crypto;
using Algosafe.Core.Recovery;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Keys;

/// <summary>
/// Clé post-quantique d'un compte du domaine, protégée sur ce poste (fichier local, jamais sur le partage). La copie de
/// secours (chiffrée par le code papier) y est gardée aussi, pour la publier dans l'annuaire d'un autre partage.
/// </summary>
public sealed record LocalPostQuantumKey(string Sid, byte[] PublicKey, string Protection, byte[] ProtectedPrivateKey, PaperBackup? Backup = null);

/// <summary>
/// Protection post-quantique des comptes du domaine, activée par le réglage du parc « postQuantum ».
/// <para>
/// DPAPI-NG (clé racine KDS du domaine) repose sur un échange Diffie-Hellman classique. Chaque compte reçoit donc en
/// plus une clé d'échange hybride ECDH P-384 + ML-KEM-1024 : sa clé publique est signée par la clé de signature du
/// compte dans sa fiche de l'annuaire, sa clé privée est protégée sur le poste (compte Windows, TPM…) et sauvegardée
/// dans la fiche, chiffrée par un code papier (Argon2id, AES-256-GCM), pour la retrouver sur un autre poste.
/// </para>
/// <para>
/// L'enveloppe d'un tel membre est imbriquée : l'enveloppe DPAPI-NG habituelle, chiffrée à son tour pour sa clé hybride
/// (<see cref="PostQuantum.Seal"/>). Il faut les deux pour l'ouvrir : le compte du domaine ET la clé hybride. Une fiche
/// falsifiée (clé hybride d'un autre) ne donne donc rien à son auteur : l'enveloppe intérieure reste au nom du compte.
/// </para>
/// </summary>
public static class DomainPostQuantum
{
    private static readonly byte[] AgreementContext = "Algosafe-cle-post-quantique-domaine-v1"u8.ToArray();
    private static readonly byte[] BackupContext = "Algosafe-copie-post-quantique-domaine-v1"u8.ToArray();

    /// <summary>Usage noté dans l'enveloppe extérieure d'un membre du domaine.</summary>
    internal static string Context(string sid) => "membre-domaine/" + sid;

    /// <summary>
    /// Crée la clé du compte <paramref name="sid"/> : renvoie la fiche complétée (clé publique signée par
    /// <paramref name="signing"/>, copie de secours), le fichier local et le code papier à montrer une seule fois.
    /// </summary>
    public static (IdentityRecord Record, LocalPostQuantumKey Local, string Code) Create(IdentityRecord record, SigningKey signing,
        ILocalKeyProtection protection, Argon2Parameters? argon2 = null)
    {
        if (OffDomainIdentity.IsKeyId(record.Sid)) throw new InvalidOperationException(T("Réservé aux comptes du domaine.", "For domain accounts only."));
        if (!signing.PublicKey.AsSpan().SequenceEqual(record.PublicKey))
            throw new InvalidOperationException(T("Clé de signature inattendue pour ce compte.", "Unexpected signing key for this account."));
        var (publicKey, privateKey) = PostQuantum.GenerateKemKeyPair();
        var digits = RecoveryKeys.NewCode();
        try
        {
            var salt = RandomNumberGenerator.GetBytes(16);
            argon2 ??= Argon2Parameters.Default;
            var kek = RecoveryKeys.DeriveKey(digits, salt, argon2);
            PaperBackup backup;
            try { backup = new PaperBackup(salt, argon2, Primitives.Seal(kek, privateKey, BackupAad(record.Sid, publicKey))); }
            finally { CryptographicOperations.ZeroMemory(kek); }
            var updated = record with
            {
                AgreementPublicKey = publicKey,
                AgreementSignature = signing.Sign(SignedBytes(record.Sid, publicKey)),
                Backup = backup,
            };
            return (updated, new LocalPostQuantumKey(record.Sid, publicKey, protection.Kind, protection.Protect(privateKey), backup), RecoveryKeys.FormatCode(digits));
        }
        finally { CryptographicOperations.ZeroMemory(privateKey); }
    }

    /// <summary>Clé publique hybride d'une fiche du domaine, si elle en a une signée par la clé de signature de la fiche.</summary>
    public static byte[]? VerifiedPublicKey(IdentityRecord record)
    {
        if (OffDomainIdentity.IsKeyId(record.Sid) || record.AgreementPublicKey is not { } key || record.AgreementSignature is not { } sig) return null;
        if (!PostQuantum.IsKemPublicKey(key) || !SigningPublicKey.Verify(record.PublicKey, SignedBytes(record.Sid, key), sig)) return null;
        return key;
    }

    /// <summary>Retrouve la clé sur un nouveau poste avec le code papier.</summary>
    public static LocalPostQuantumKey Restore(IdentityRecord record, string code, ILocalKeyProtection protection)
    {
        var publicKey = VerifiedPublicKey(record) ?? throw new InvalidDataException(T("Cette fiche n'a pas de clé post-quantique valide.", "This record has no valid post-quantum key."));
        var backup = record.Backup ?? throw new InvalidDataException(T("Cette fiche n'a pas de copie de secours.", "This record has no backup copy."));
        var kek = RecoveryKeys.DeriveKey(RecoveryKeys.NormalizeCode(code), backup.Salt, backup.Argon2);
        byte[] privateKey;
        try { privateKey = Primitives.Open(kek, backup.Encrypted, BackupAad(record.Sid, publicKey)); }
        catch (CryptographicException) { throw new UnauthorizedAccessException(T("Code papier incorrect.", "Incorrect paper code.")); }
        finally { CryptographicOperations.ZeroMemory(kek); }
        try
        {
            if (!PostQuantum.KemPublicKeyOf(privateKey).AsSpan().SequenceEqual(publicKey))
                throw new InvalidDataException(T("La copie de secours ne correspond pas à la fiche.", "The backup copy does not match the record."));
            return new LocalPostQuantumKey(record.Sid, publicKey, protection.Kind, protection.Protect(privateKey), backup);
        }
        finally { CryptographicOperations.ZeroMemory(privateKey); }
    }

    /// <summary>
    /// Ajoute la clé de ce poste à la fiche du même compte dans un autre annuaire (autre partage) : même clé et même code
    /// papier, signature par la clé de signature de cette fiche.
    /// </summary>
    public static IdentityRecord Attach(IdentityRecord record, SigningKey signing, LocalPostQuantumKey local)
    {
        if (record.Sid != local.Sid) throw new InvalidOperationException(T("Clé post-quantique d'un autre compte.", "Post-quantum key of another account."));
        if (!signing.PublicKey.AsSpan().SequenceEqual(record.PublicKey))
            throw new InvalidOperationException(T("Clé de signature inattendue pour ce compte.", "Unexpected signing key for this account."));
        var backup = local.Backup ?? throw new InvalidDataException(T("Copie de secours absente du fichier de ce poste.", "Backup copy missing from this PC's file."));
        return record with { AgreementPublicKey = local.PublicKey, AgreementSignature = signing.Sign(SignedBytes(record.Sid, local.PublicKey)), Backup = backup };
    }

    /// <summary>Ouvre la clé privée de ce poste (à effacer après usage).</summary>
    public static byte[] Open(LocalPostQuantumKey local, ILocalKeyProtection protection)
    {
        if (local.Protection != protection.Kind)
            throw new InvalidOperationException(T($"Cette clé est protégée par « {local.Protection} », pas par « {protection.Kind} ».", $"This key is protected by \"{local.Protection}\", not by \"{protection.Kind}\"."));
        var privateKey = protection.Unprotect(local.ProtectedPrivateKey);
        if (!PostQuantum.KemPublicKeyOf(privateKey).AsSpan().SequenceEqual(local.PublicKey))
        {
            CryptographicOperations.ZeroMemory(privateKey);
            throw new InvalidDataException(T("Fichier de clé post-quantique de ce poste incohérent.", "Inconsistent post-quantum key file on this PC."));
        }
        return privateKey;
    }

    /// <summary>Change la protection locale sans changer de clé.</summary>
    public static LocalPostQuantumKey Reprotect(LocalPostQuantumKey local, ILocalKeyProtection from, ILocalKeyProtection to)
    {
        var privateKey = Open(local, from);
        try { return local with { Protection = to.Kind, ProtectedPrivateKey = to.Protect(privateKey) }; }
        finally { CryptographicOperations.ZeroMemory(privateKey); }
    }

    /// <summary>Enveloppe extérieure : l'enveloppe DPAPI-NG chiffrée pour la clé hybride du membre.</summary>
    public static byte[] Wrap(string sid, byte[] publicKey, byte[] innerEnvelope) => PostQuantum.Seal(publicKey, Context(sid), innerEnvelope);

    /// <summary>Retire l'enveloppe extérieure ; null si elle n'est pas pour ce compte et cette clé.</summary>
    public static byte[]? Unwrap(string sid, ReadOnlySpan<byte> privateKey, byte[] envelope) => PostQuantum.TryOpen(privateKey, envelope, Context(sid));

    private static byte[] SignedBytes(string sid, byte[] publicKey)
    {
        var sidBytes = Encoding.UTF8.GetBytes(sid);
        return Primitives.Concat(AgreementContext, Primitives.UInt32BE((uint)sidBytes.Length), sidBytes, publicKey);
    }

    private static byte[] BackupAad(string sid, byte[] publicKey) => Primitives.Concat(BackupContext, Encoding.UTF8.GetBytes(sid), Primitives.Sha384(publicKey));
}
