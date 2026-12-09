using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Algosafe.Core.Crypto;
using Algosafe.Core.Recovery;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Keys;

/// <summary>Rôles dans la liste d'accès d'un dossier.</summary>
public enum Role { Owner, CoAdmin, Writer, Reader }

public static class RoleExtensions
{
    public static bool IsAdmin(this Role r) => r is Role.Owner or Role.CoAdmin;
    public static bool CanWrite(this Role r) => r is not Role.Reader;

    public static string ToFrench(this Role r) => r switch
    {
        Role.Owner => "propriétaire", Role.CoAdmin => "co-administrateur",
        Role.Writer => "rédacteur", _ => "lecteur",
    };

    /// <summary>Nom du rôle dans la langue de l'interface (les journaux signés gardent <see cref="ToFrench"/>).</summary>
    public static string ToDisplay(this Role r) => !Text.Lang.English ? r.ToFrench() : r switch
    {
        Role.Owner => "owner", Role.CoAdmin => "co-administrator",
        Role.Writer => "editor", _ => "reader",
    };
}

/// <summary>Un membre : son rôle, sa clé publique de signature et la clé de dossier emballée pour son seul compte.</summary>
public sealed record MemberEntry(string Sid, Role Role, byte[] SigningPublicKey, byte[] Envelope)
{
    [JsonIgnore] public byte[] Fingerprint => Signing.SigningPublicKey.FingerprintOf(SigningPublicKey);

    /// <summary>
    /// Accès temporaire (intérimaire, stagiaire) : fin de l'accès, signée avec la liste. L'agent d'un administrateur
    /// retire le membre une fois la date passée. Absent pour un accès permanent (anciennes entrées inchangées).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? Expires { get; init; }
}

/// <summary>Une enveloppe de récupération (RSA-OAEP) de la clé de dossier courante.</summary>
public sealed record RecoveryEntry(string Label, byte[] PublicKey, byte[] Envelope);

/// <summary>Clé de dossier de la version <see cref="Version"/>, chiffrée par la clé de la version suivante.</summary>
public sealed record HistoryEntry(uint Version, byte[] SealedKey);

/// <summary>
/// Une entrée du journal de clé de dossier. Seule la dernière version de clé porte les enveloppes ;
/// les versions précédentes sont accessibles par la chaîne <see cref="History"/>.
/// Chaque entrée est signée par un administrateur et cite l'empreinte de l'entrée précédente.
/// </summary>
public sealed record FolderKeyRecord(
    int Format,
    Guid FolderId,
    string? Service,
    long Sequence,
    uint KeyVersion,
    IReadOnlyList<MemberEntry> Members,
    IReadOnlyList<RecoveryEntry> Recovery,
    IReadOnlyList<HistoryEntry> History,
    byte[]? PreviousHash,
    string AuthorSid,
    DateTimeOffset Timestamp,
    byte[]? Signature = null)
{
    /// <summary>
    /// Version de la liste des services qui justifie les clés de récupération actuelles (absent tant qu'elles
    /// n'ont jamais changé : les anciennes entrées restent identiques octet pour octet).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ServiceListSequence { get; init; }

    /// <summary>
    /// Nom du dossier choisi par un administrateur (« Renommer le dossier… », 0.37.0), signé avec la liste d'accès. Absent
    /// tant que personne ne l'a renommé : le nom est alors celui du dossier sur le partage. Les agents des administrateurs
    /// donnent ce nom au dossier du partage ; chaque poste y renomme sa copie locale (sauf nom local choisi à part).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    public MemberEntry? Member(string sid) => Members.FirstOrDefault(m => m.Sid == sid);
    [JsonIgnore] public MemberEntry Owner => Members.Single(m => m.Role == Role.Owner);

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Json.Options);
    public static FolderKeyRecord FromJson(byte[] json) =>
        JsonSerializer.Deserialize<FolderKeyRecord>(json, Json.Options) ?? throw new InvalidDataException(T("Fichier de clé vide.", "Empty key file."));

    /// <summary>Octets signés : l'entrée sérialisée sans sa signature.</summary>
    public byte[] SignedBytes() => Primitives.Concat("ALGS-cle-dossier-v1"u8.ToArray(), (this with { Signature = null }).ToJson());

    /// <summary>Empreinte de l'entrée complète, citée par l'entrée suivante.</summary>
    public byte[] Hash() => Primitives.Sha256(ToJson());
}

/// <summary>Clés de dossier déverrouillées, par numéro de version.</summary>
public sealed class FolderKeyRing : IDisposable
{
    private readonly Dictionary<uint, byte[]> _keys;

    internal FolderKeyRing(Dictionary<uint, byte[]> keys, uint current) { _keys = keys; CurrentVersion = current; }

    public uint CurrentVersion { get; }
    public byte[] Current => _keys[CurrentVersion];
    public byte[]? ForVersion(uint version) => _keys.GetValueOrDefault(version);

    public void Dispose()
    {
        foreach (var k in _keys.Values) CryptographicOperations.ZeroMemory(k);
        _keys.Clear();
    }
}

/// <summary>Création, modification, déverrouillage et vérification des entrées du journal de clé.</summary>
public static class FolderKeys
{
    public const int CurrentFormat = 1;

    /// <summary>
    /// Format 2 : au moins un membre sans domaine (identifiant « K-… », enveloppe chiffrée pour sa clé publique).
    /// Un agent antérieur refuse ce dossier proprement au lieu de mal le lire. Sans membre sans domaine : format 1, inchangé.
    /// </summary>
    public const int KeyIdFormat = 2;

    /// <summary>
    /// Format 3 (0.37.0) : nom du dossier signé dans le journal (<see cref="FolderKeyRecord.Name"/>), avec ou sans membre
    /// sans domaine. Un agent antérieur ignorerait ce champ et prendrait l'entrée pour falsifiée : le numéro de format le
    /// fait refuser proprement (« format non pris en charge ») jusqu'à sa mise à jour. Dossier jamais renommé : inchangé.
    /// </summary>
    public const int NamedFormat = 3;

    /// <summary>Format attendu d'une entrée d'après ses membres (et son nom signé).</summary>
    public static int FormatFor(IEnumerable<MemberEntry> members, string? name = null) =>
        name is not null ? NamedFormat : members.Any(m => OffDomainIdentity.IsKeyId(m.Sid)) ? KeyIdFormat : CurrentFormat;

    /// <summary>Format attendu d'une entrée.</summary>
    public static int FormatFor(FolderKeyRecord record) => FormatFor(record.Members, record.Name);

    /// <summary>Longueur maximale d'un nom de dossier (le chemin complet doit rester utilisable sous Windows).</summary>
    public const int MaxNameLength = 120;

    /// <summary>
    /// Nom de dossier acceptable : un nom que Windows sait créer, sans point au début (réservé aux dossiers techniques
    /// d'Algosafe, cachés), de <see cref="MaxNameLength"/> caractères au plus. Renvoie le nom sans espaces autour.
    /// </summary>
    public static string CheckName(string name)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0) throw new ArgumentException(T("Le nom du dossier est vide.", "The folder name is empty."));
        if (n.Length > MaxNameLength) throw new ArgumentException(T($"Nom trop long ({MaxNameLength} caractères au plus).", $"Name too long ({MaxNameLength} characters at most)."));
        if (n.StartsWith('.')) throw new ArgumentException(T("Le nom ne peut pas commencer par un point.", "The name cannot start with a dot."));
        Sync.FolderPaths.CheckLeaf(n);
        return n;
    }

    /// <summary>
    /// Renomme le dossier : nouvelle entrée du journal, même version de clé, signée par un administrateur (propriétaire
    /// ou co-administrateur). Le dossier du partage est renommé ensuite par l'agent.
    /// </summary>
    public static FolderKeyRecord Rename(FolderKeyRecord current, string name, IMemberKeyProtector protector, SigningKey author)
    {
        var n = CheckName(name);
        if (current.Name == n) throw new InvalidOperationException(T("Le dossier porte déjà ce nom.", "The folder already has this name."));
        var me = current.Member(protector.CurrentUserSid);
        if (me is null || !me.Role.IsAdmin()) throw new UnauthorizedAccessException(T("Seuls les administrateurs du dossier peuvent le renommer.", "Only the folder's administrators can rename it."));
        return Next(current, author, protector, current.Members, current.Recovery, current.History, current.KeyVersion, name: n);
    }

    /// <summary>Crée un dossier : le compte courant en est le propriétaire.</summary>
    public static (FolderKeyRecord Record, FolderKeyRing Ring) Create(IMemberKeyProtector protector, SigningKey ownerKey,
        IReadOnlyList<RecoveryPublicKey> recovery, string? service = null)
    {
        if (recovery.Count == 0) throw new ArgumentException(T("Au moins une clé de récupération est obligatoire.", "At least one recovery key is required."));
        var key = Primitives.RandomKey();
        var sid = protector.CurrentUserSid;
        var owner = new MemberEntry(sid, Role.Owner, ownerKey.PublicKey, protector.Protect(sid, key, ownerKey.PublicKey));
        var record = new FolderKeyRecord(FormatFor([owner]), Guid.NewGuid(), service, 1, 1, [owner],
            WrapRecovery(recovery.Select(r => (r.Label, r.PublicKey)), key), [], null, sid, DateTimeOffset.UtcNow);
        return (Sign(record, ownerKey), new FolderKeyRing(new() { [1] = key }, 1));
    }

    /// <summary>Première entrée créée d'après la liste des services : on retient la version de la liste utilisée.</summary>
    public static FolderKeyRecord WithServiceList(FolderKeyRecord genesis, long serviceListSequence, SigningKey ownerKey)
    {
        if (genesis.Sequence != 1) throw new InvalidOperationException(T("Réservé à la première entrée.", "Reserved for the first entry."));
        return Sign(genesis with { ServiceListSequence = serviceListSequence, Signature = null }, ownerKey);
    }

    /// <summary>Ajoute un membre (ou change son rôle s'il est déjà présent). Réservé aux administrateurs.</summary>
    public static FolderKeyRecord AddMember(FolderKeyRecord current, FolderKeyRing ring, string sid, Role role,
        byte[] memberSigningPublicKey, IMemberKeyProtector protector, SigningKey author, DateTimeOffset? expires = null)
    {
        if (role == Role.Owner) throw new ArgumentException(T("Utilisez TransferOwnership pour changer de propriétaire.", "Use TransferOwnership to change the owner."));
        if (expires is not null && role.IsAdmin()) throw new ArgumentException(T("Un administrateur ne peut pas avoir d'accès temporaire.", "An administrator cannot have temporary access."));
        if (current.Member(sid) is not null) return SetRole(current, sid, role, protector, author);
        var entry = new MemberEntry(sid, role, memberSigningPublicKey, protector.Protect(sid, ring.Current, memberSigningPublicKey)) { Expires = expires };
        return Next(current, author, protector, current.Members.Append(entry).ToList(), current.Recovery, current.History, current.KeyVersion);
    }

    /// <summary>Change le rôle d'un membre existant (hors propriétaire).</summary>
    public static FolderKeyRecord SetRole(FolderKeyRecord current, string sid, Role role, IMemberKeyProtector protector, SigningKey author)
    {
        var target = current.Member(sid) ?? throw new ArgumentException(T($"{sid} n'est pas membre du dossier.", $"{sid} is not a member of the folder."));
        if (target.Role == Role.Owner || role == Role.Owner)
            throw new InvalidOperationException(T("Le rôle de propriétaire se change uniquement par une transmission de propriété.", "The owner role can only change through an ownership transfer."));
        if (target.Expires is not null && role.IsAdmin()) throw new InvalidOperationException(T("Retirez d'abord la date de fin d'accès.", "Remove the access end date first."));
        var members = current.Members.Select(m => m.Sid == sid ? m with { Role = role } : m).ToList();
        return Next(current, author, protector, members, current.Recovery, current.History, current.KeyVersion);
    }

    /// <summary>
    /// Change le rôle d'un membre ; s'il perd le droit d'écrire (rédacteur ou administrateur devenu lecteur), une nouvelle
    /// version de clé est créée : avec la clé de son époque, il ne peut plus déposer de fichier accepté
    /// (voir <see cref="Sync.SecureFolder.CheckAuthorStillAllowed"/>), et ses anciens fichiers sont rechiffrés.
    /// </summary>
    public static (FolderKeyRecord Record, FolderKeyRing? Ring) ChangeRole(FolderKeyRecord current, FolderKeyRing ring, string sid, Role role,
        IMemberKeyProtector protector, SigningKey author)
    {
        var target = current.Member(sid) ?? throw new ArgumentException(T($"{sid} n'est pas membre du dossier.", $"{sid} is not a member of the folder."));
        if (!target.Role.CanWrite() || role.CanWrite()) return (SetRole(current, sid, role, protector, author), null);
        SetRole(current, sid, role, protector, author); // mêmes contrôles (propriétaire, accès temporaire)
        var members = current.Members.Select(m => m.Sid == sid ? m with { Role = role } : m).ToList();
        var (record, newRing) = Rotate(current, ring, members, protector, author);
        return (record, newRing);
    }

    /// <summary>Fixe, change ou retire (null) la date de fin d'accès d'un membre (hors administrateurs).</summary>
    public static FolderKeyRecord SetExpiry(FolderKeyRecord current, string sid, DateTimeOffset? expires, IMemberKeyProtector protector, SigningKey author)
    {
        var target = current.Member(sid) ?? throw new ArgumentException(T($"{sid} n'est pas membre du dossier.", $"{sid} is not a member of the folder."));
        if (expires is not null && target.Role.IsAdmin()) throw new InvalidOperationException(T("Un administrateur ne peut pas avoir d'accès temporaire.", "An administrator cannot have temporary access."));
        var members = current.Members.Select(m => m.Sid == sid ? m with { Expires = expires } : m).ToList();
        return Next(current, author, protector, members, current.Recovery, current.History, current.KeyVersion);
    }

    /// <summary>Membres dont l'accès temporaire est terminé à <paramref name="now"/>.</summary>
    public static IReadOnlyList<MemberEntry> Expired(FolderKeyRecord current, DateTimeOffset now) =>
        current.Members.Where(m => m.Expires is { } end && end <= now && !m.Role.IsAdmin()).ToList();

    /// <summary>Retire d'un coup les accès temporaires terminés (nouvelle version de clé) ; null s'il n'y en a pas.</summary>
    public static (FolderKeyRecord Record, FolderKeyRing Ring)? RemoveExpired(FolderKeyRecord current, FolderKeyRing ring, DateTimeOffset now,
        IMemberKeyProtector protector, SigningKey author)
    {
        var expired = Expired(current, now).Select(m => m.Sid).ToHashSet();
        if (expired.Count == 0) return null;
        return Rotate(current, ring, current.Members.Where(m => !expired.Contains(m.Sid)).ToList(), protector, author);
    }

    /// <summary>
    /// Membres hors du domaine imposé par la liste des services (0.24.0) que l'agent d'un administrateur doit retirer à
    /// <paramref name="now"/> : ceux ajoutés après la pose de la règle tout de suite, les autres une fois le préavis passé.
    /// Le propriétaire n'est jamais retiré ainsi (il doit d'abord transmettre la propriété).
    /// </summary>
    public static IReadOnlyList<MemberEntry> OutOfDomainDue(IReadOnlyList<FolderKeyRecord> entries, Services.DomainRule rule, DateTimeOffset now)
    {
        var current = entries[^1];
        return OutOfDomain(current, rule).Where(m => m.Role != Role.Owner && (now >= rule.RemovalDate || AddedAt(entries, m.Sid) >= rule.Since)).ToList();
    }

    /// <summary>Membres du dossier qui ne sont pas des comptes du domaine de la règle.</summary>
    public static IReadOnlyList<MemberEntry> OutOfDomain(FolderKeyRecord current, Services.DomainRule rule) =>
        current.Members.Where(m => !rule.Allows(m.Sid)).ToList();

    /// <summary>Date de la version du journal où le membre est apparu pour la dernière fois sans interruption jusqu'à aujourd'hui.</summary>
    public static DateTimeOffset AddedAt(IReadOnlyList<FolderKeyRecord> entries, string sid)
    {
        var at = entries[^1].Timestamp;
        for (int i = entries.Count - 1; i >= 0 && entries[i].Member(sid) is not null; i--) at = entries[i].Timestamp;
        return at;
    }

    /// <summary>Retire d'un coup les comptes donnés (nouvelle version de clé) ; null si aucun n'est membre. Le propriétaire reste.</summary>
    public static (FolderKeyRecord Record, FolderKeyRing Ring)? RemoveMembers(FolderKeyRecord current, FolderKeyRing ring, IReadOnlyCollection<string> sids,
        IMemberKeyProtector protector, SigningKey author)
    {
        var gone = current.Members.Where(m => sids.Contains(m.Sid) && m.Role != Role.Owner).Select(m => m.Sid).ToHashSet();
        if (gone.Count == 0) return null;
        return Rotate(current, ring, current.Members.Where(m => !gone.Contains(m.Sid)).ToList(), protector, author);
    }

    /// <summary>
    /// Nouvelle liste de membres sans nouvelle version de clé (réunion d'une modification simultanée, 0.26.0) : les
    /// enveloppes vides sont créées avec la clé actuelle. Personne ne peut être retiré ainsi (vérifié par <see cref="VerifySuccessor"/>).
    /// </summary>
    public static FolderKeyRecord Replace(FolderKeyRecord current, FolderKeyRing ring, IReadOnlyList<MemberEntry> members,
        IMemberKeyProtector protector, SigningKey author)
    {
        if (current.Members.Any(p => !members.Any(m => m.Sid == p.Sid)))
            throw new InvalidOperationException(T("Retrait d'un membre sans nouvelle version de clé.", "Member removed without a new key version."));
        var wrapped = members.Select(m => m.Envelope.Length == 0 ? m with { Envelope = protector.Protect(m.Sid, ring.Current, m.SigningPublicKey) } : m).ToList();
        return Next(current, author, protector, wrapped, current.Recovery, current.History, current.KeyVersion);
    }

    /// <summary>Le propriétaire transmet la propriété ; il devient co-administrateur.</summary>
    public static FolderKeyRecord TransferOwnership(FolderKeyRecord current, string newOwnerSid, IMemberKeyProtector protector, SigningKey author)
    {
        if (current.Member(newOwnerSid) is null) throw new ArgumentException(T("Le nouveau propriétaire doit déjà être membre.", "The new owner must already be a member."));
        var oldOwner = current.Owner.Sid;
        var members = current.Members.Select(m =>
            m.Sid == newOwnerSid ? m with { Role = Role.Owner } :
            m.Sid == oldOwner ? m with { Role = Role.CoAdmin } : m).ToList();
        return Next(current, author, protector, members, current.Recovery, current.History, current.KeyVersion);
    }

    /// <summary>
    /// Retire un membre et crée une nouvelle version de clé : les nouveaux fichiers et les prochaines
    /// modifications lui seront illisibles. Les fichiers existants sont rechiffrés ensuite, peu à peu, par l'agent d'un
    /// administrateur (<see cref="Sync.SecureFolder.ReencryptOldFiles"/>).
    /// </summary>
    public static (FolderKeyRecord Record, FolderKeyRing Ring) RemoveMember(FolderKeyRecord current, FolderKeyRing ring,
        string sid, IMemberKeyProtector protector, SigningKey author)
    {
        var target = current.Member(sid) ?? throw new ArgumentException(T($"{sid} n'est pas membre du dossier.", $"{sid} is not a member of the folder."));
        if (target.Role == Role.Owner) throw new InvalidOperationException(T("Le propriétaire ne peut pas être retiré.", "The owner cannot be removed."));
        var remaining = current.Members.Where(m => m.Sid != sid).ToList();
        return Rotate(current, ring, remaining, protector, author);
    }

    /// <summary>Nouvelle version de clé pour les membres donnés ; la clé précédente est chiffrée par la nouvelle.</summary>
    public static (FolderKeyRecord Record, FolderKeyRing Ring) Rotate(FolderKeyRecord current, FolderKeyRing ring,
        IReadOnlyList<MemberEntry> members, IMemberKeyProtector protector, SigningKey author)
    {
        var newVersion = current.KeyVersion + 1;
        var newKey = Primitives.RandomKey();
        var history = current.History.Append(new HistoryEntry(current.KeyVersion,
            Primitives.Seal(newKey, ring.Current, HistoryAad(current.FolderId, current.KeyVersion)))).ToList();
        var rewrapped = members.Select(m => m with { Envelope = protector.Protect(m.Sid, newKey, m.SigningPublicKey) }).ToList();
        var recovery = WrapRecovery(current.Recovery.Select(r => (r.Label, r.PublicKey)), newKey);
        var record = Next(current, author, protector, rewrapped, recovery, history, newVersion);
        return (record, Unlock(record, newKey));
    }

    /// <summary>
    /// Membres dont l'enveloppe actuelle n'est pas post-quantique alors qu'elle pourrait l'être (clé hybride publiée
    /// depuis : réglage « post-quantique » du parc, identité sans domaine hybride).
    /// </summary>
    public static IReadOnlyList<MemberEntry> PostQuantumUpgradable(FolderKeyRecord current, IMemberKeyProtector protector) =>
        current.Members.Where(m => !Crypto.PostQuantum.IsEnvelope(m.Envelope) && protector.ProtectsPostQuantum(m.Sid, m.SigningPublicKey)).ToList();

    /// <summary>Nombre de membres et de clés de récupération déjà protégés en post-quantique, sur le total.</summary>
    public static (int Done, int Total) PostQuantumCoverage(FolderKeyRecord current) =>
        (current.Members.Count(m => Crypto.PostQuantum.IsEnvelope(m.Envelope)) + current.Recovery.Count(r => Recovery.RecoveryKeys.IsHybrid(r.PublicKey)),
         current.Members.Count + current.Recovery.Count);

    /// <summary>
    /// Migration post-quantique (agent d'un administrateur) : si au moins un membre peut désormais recevoir une enveloppe
    /// post-quantique, nouvelle version de clé pour les mêmes membres. Les anciennes entrées du journal gardent leurs
    /// enveloppes classiques : <see cref="FolderJournal.RevokedBelow"/> compte cette version pour que les fichiers
    /// existants soient rechiffrés avec la nouvelle clé. Null s'il n'y a rien à améliorer.
    /// </summary>
    public static (FolderKeyRecord Record, FolderKeyRing Ring)? UpgradeToPostQuantum(FolderKeyRecord current, FolderKeyRing ring,
        IMemberKeyProtector protector, SigningKey author) =>
        PostQuantumUpgradable(current, protector).Count == 0 ? null : Rotate(current, ring, current.Members, protector, author);

    /// <summary>
    /// Change les clés de récupération (nouveau cadre, nouveau service, nouveau code personnel) : nouvelle version
    /// de clé, pour qu'une clé de récupération retirée n'ouvre pas les fichiers écrits ensuite.
    /// </summary>
    public static (FolderKeyRecord Record, FolderKeyRing Ring) Rewrap(FolderKeyRecord current, FolderKeyRing ring,
        IReadOnlyList<RecoveryPublicKey> recovery, string? service, long? serviceListSequence, IMemberKeyProtector protector, SigningKey author)
    {
        if (recovery.Count == 0) throw new ArgumentException(T("Au moins une clé de récupération est obligatoire.", "At least one recovery key is required."));
        var me = current.Member(protector.CurrentUserSid);
        if (me is null || !me.Role.IsAdmin()) throw new UnauthorizedAccessException(T("Seuls les administrateurs du dossier peuvent changer ses clés de récupération.", "Only the folder's administrators can change its recovery keys."));
        if (!me.SigningPublicKey.AsSpan().SequenceEqual(author.PublicKey)) throw new UnauthorizedAccessException(T("Clé de signature inattendue pour ce compte.", "Unexpected signing key for this account."));
        var newVersion = current.KeyVersion + 1;
        var newKey = Primitives.RandomKey();
        var history = current.History.Append(new HistoryEntry(current.KeyVersion,
            Primitives.Seal(newKey, ring.Current, HistoryAad(current.FolderId, current.KeyVersion)))).ToList();
        var record = current with
        {
            Service = service, ServiceListSequence = serviceListSequence ?? current.ServiceListSequence,
            Sequence = current.Sequence + 1, KeyVersion = newVersion,
            Members = current.Members.Select(m => m with { Envelope = protector.Protect(m.Sid, newKey, m.SigningPublicKey) }).ToList(),
            Recovery = WrapRecovery(recovery.Select(r => (r.Label, r.PublicKey)), newKey),
            History = history, PreviousHash = current.Hash(), AuthorSid = me.Sid, Timestamp = DateTimeOffset.UtcNow, Signature = null,
        };
        record = Sign(record, author);
        return (record, Unlock(record, newKey));
    }

    /// <summary>Les clés de récupération d'un dossier sont-elles exactement celles attendues ?</summary>
    public static bool SameRecovery(IEnumerable<byte[]> a, IEnumerable<byte[]> b) =>
        a.Select(Convert.ToBase64String).Order().SequenceEqual(b.Select(Convert.ToBase64String).Order());

    /// <summary>Déverrouille avec l'enveloppe DPAPI-NG du compte courant.</summary>
    public static FolderKeyRing Unlock(FolderKeyRecord record, IMemberKeyProtector protector)
    {
        var me = record.Member(protector.CurrentUserSid)
            ?? throw new NotAMemberException();
        // Accès temporaire terminé : ce poste refuse de lui-même, sans attendre que l'agent d'un administrateur retire l'accès.
        if (me.Expires is { } end && end <= DateTimeOffset.UtcNow) throw new AccessEndedException(end);
        var key = protector.TryUnprotect(me.Envelope)
            ?? throw new UnauthorizedAccessException(T("Votre enveloppe n'a pas pu être ouverte (DPAPI-NG).", "Your envelope could not be opened (DPAPI-NG)."));
        return Unlock(record, key);
    }

    /// <summary>Déverrouille avec une clé de récupération déjà ouverte par son code papier.</summary>
    public static FolderKeyRing UnlockWithRecovery(FolderKeyRecord record, RecoveryKey recoveryPrivateKey)
    {
        var pub = recoveryPrivateKey.PublicKey;
        var entry = record.Recovery.FirstOrDefault(r => r.PublicKey.AsSpan().SequenceEqual(pub))
            ?? throw new UnauthorizedAccessException(T("Cette clé de récupération ne concerne pas ce dossier.", "This recovery key is not for this folder."));
        return Unlock(record, RecoveryKeys.Unwrap(recoveryPrivateKey, entry.Envelope));
    }

    private static FolderKeyRing Unlock(FolderKeyRecord record, byte[] currentKey)
    {
        var keys = new Dictionary<uint, byte[]> { [record.KeyVersion] = currentKey };
        var k = currentKey;
        foreach (var h in record.History.OrderByDescending(h => h.Version))
        {
            k = Primitives.Open(k, h.SealedKey, HistoryAad(record.FolderId, h.Version));
            keys[h.Version] = k;
        }
        return new FolderKeyRing(keys, record.KeyVersion);
    }

    /// <summary>Vérifie la première entrée : signée par son propriétaire, sans précédent.</summary>
    public static void VerifyGenesis(FolderKeyRecord first)
    {
        Require(first.Format == FormatFor(first), T("Format de fichier de clé non pris en charge.", "Unsupported key file format."));
        RequireKeyIdsBound(first);
        Require(first.Sequence == 1 && first.PreviousHash is null && first.KeyVersion == 1 && first.History.Count == 0,
            T("Première entrée du journal invalide.", "Invalid first journal entry."));
        Require(first.Members.Count(m => m.Role == Role.Owner) == 1 && first.AuthorSid == first.Owner.Sid,
            T("La première entrée doit être signée par le propriétaire.", "The first entry must be signed by the owner."));
        Require(first.Recovery.Count > 0, T("Aucune clé de récupération.", "No recovery key."));
        VerifySignature(first, first.Owner.SigningPublicKey);
    }

    /// <summary>
    /// Vérifie qu'une entrée suit légitimement la précédente : signée par un administrateur de la précédente,
    /// chaînée, un seul propriétaire, propriété changée par le seul propriétaire, clés de récupération changées
    /// seulement selon la liste des services (ou par le propriétaire d'un dossier personnel).
    /// </summary>
    /// <param name="services">Versions de la liste des services, pour vérifier un changement de clés de récupération
    /// (null : la liste n'est pas disponible, la cohérence sera vérifiée par l'agent d'un administrateur).</param>
    public static void VerifySuccessor(FolderKeyRecord previous, FolderKeyRecord next, Func<long, Services.ServiceListRecord?>? services = null)
    {
        Require(next.Format == FormatFor(next), T("Format de fichier de clé non pris en charge.", "Unsupported key file format."));
        RequireKeyIdsBound(next);
        Require(next.FolderId == previous.FolderId, T("L'entrée concerne un autre dossier.", "The entry belongs to another folder."));
        Require(next.Sequence == previous.Sequence + 1, T("Numéro d'entrée inattendu.", "Unexpected entry number."));
        // Nom signé : un nom que Windows sait créer ; une fois donné, il ne disparaît pas (on peut seulement le changer).
        if (next.Name != previous.Name)
        {
            Require(next.Name is not null, T("Nom du dossier retiré du journal.", "Folder name removed from the journal."));
            Require(IsValidName(next.Name!), T("Nom du dossier invalide dans le journal.", "Invalid folder name in the journal."));
        }
        Require(next.PreviousHash is not null && next.PreviousHash.AsSpan().SequenceEqual(previous.Hash()),
            T("L'entrée ne cite pas la précédente : journal falsifié ou incomplet.", "The entry does not cite the previous one: journal forged or incomplete."));
        var author = previous.Member(next.AuthorSid);
        Require(author is not null && author.Role.IsAdmin(), T("L'auteur n'était pas administrateur du dossier.", "The author was not an administrator of the folder."));
        VerifySignature(next, author!.SigningPublicKey);

        Require(next.Members.Count(m => m.Role == Role.Owner) == 1, T("Le dossier doit avoir exactement un propriétaire.", "The folder must have exactly one owner."));
        Require(next.Members.Select(m => m.Sid).Distinct().Count() == next.Members.Count, "Membre en double.");
        Require(next.Members.All(m => m.Expires is null || !m.Role.IsAdmin()), T("Un administrateur ne peut pas avoir d'accès temporaire.", "An administrator cannot have temporary access."));
        // La clé de signature d'un membre ne change jamais tant qu'il reste membre : sinon un co-administrateur pourrait
        // remplacer celle du propriétaire par la sienne, puis signer en son nom (transmission de propriété, etc.).
        Require(next.Members.All(m => previous.Member(m.Sid) is not { } before || before.SigningPublicKey.AsSpan().SequenceEqual(m.SigningPublicKey)),
            T("Clé de signature d'un membre remplacée.", "A member's signing key was replaced."));
        if (next.Owner.Sid != previous.Owner.Sid)
            Require(author.Role == Role.Owner && previous.Member(next.Owner.Sid) is not null,
                T("Seul le propriétaire peut transmettre la propriété.", "Only the owner can transfer ownership."));
        Require((next.ServiceListSequence ?? 0) >= (previous.ServiceListSequence ?? 0), T("Référence à la liste des services en recul.", "Reference to the department list went backwards."));
        bool recoveryChanged = !SameRecovery(next.Recovery.Select(r => r.PublicKey), previous.Recovery.Select(r => r.PublicKey));
        if (recoveryChanged || next.Service != previous.Service)
        {
            Require(next.KeyVersion == previous.KeyVersion + 1, T("Changement de clés de récupération sans nouvelle version de clé.", "Recovery keys changed without a new key version."));
            if (previous.Service is null)
                // Dossier personnel : seul son propriétaire change son code personnel ; il reste personnel.
                Require(next.Service is null && author.Role == Role.Owner, T("Seul le propriétaire d'un dossier personnel change sa clé de récupération.", "Only the owner of a personal folder changes its recovery key."));
            else
            {
                Require(next.Service is not null, "Un dossier de service ne devient pas personnel.");
                Require(next.ServiceListSequence is { } seq && seq > (previous.ServiceListSequence ?? 0),
                    T("Changement de clés de récupération sans référence à une nouvelle version de la liste des services.", "Recovery keys changed without reference to a new version of the department list."));
                if (next.Service != previous.Service) Require(author.Role == Role.Owner, T("Seul le propriétaire change le service du dossier.", "Only the owner changes the folder's department."));
                if (services is not null)
                {
                    var list = services(next.ServiceListSequence!.Value)
                        ?? throw new InvalidDataException(T("Version de la liste des services inconnue.", "Unknown department list version."));
                    var expected = list.RecoveryFor(next.Service!) ?? throw new InvalidDataException(T($"Service « {next.Service} » absent de la liste des services.", $"Department \"{next.Service}\" missing from the department list."));
                    Require(SameRecovery(expected.Select(r => r.PublicKey), next.Recovery.Select(r => r.PublicKey)),
                        T("Les clés de récupération ne correspondent pas à la liste des services.", "The recovery keys do not match the department list."));
                }
            }
        }

        if (next.KeyVersion == previous.KeyVersion)
        {
            Require(next.History.Count == previous.History.Count, T("Historique de clés modifié.", "Key history modified."));
            // Sans nouvelle version de clé, on ne peut pas retirer quelqu'un (il garderait la clé).
            Require(previous.Members.All(p => next.Member(p.Sid) is not null), T("Retrait d'un membre sans nouvelle version de clé.", "Member removed without a new key version."));
        }
        else
        {
            Require(next.KeyVersion == previous.KeyVersion + 1 && next.History.Count == previous.History.Count + 1
                && next.History[^1].Version == previous.KeyVersion, T("Changement de version de clé invalide.", "Invalid key version change."));
        }
    }

    /// <summary>
    /// Vérifie que les enveloppes sont cohérentes avec la clé connue (utile après déverrouillage) :
    /// l'enveloppe de récupération ouvre bien la même clé que celle des membres.
    /// </summary>
    public static bool RecoveryMatches(FolderKeyRecord record, RecoveryKey recoveryPrivateKey, FolderKeyRing ring)
    {
        using var other = UnlockWithRecovery(record, recoveryPrivateKey);
        return CryptographicOperations.FixedTimeEquals(other.Current, ring.Current);
    }

    private static FolderKeyRecord Next(FolderKeyRecord current, SigningKey author, IMemberKeyProtector protector,
        IReadOnlyList<MemberEntry> members, IReadOnlyList<RecoveryEntry> recovery, IReadOnlyList<HistoryEntry> history, uint keyVersion,
        string? name = null)
    {
        var me = current.Member(protector.CurrentUserSid);
        if (me is null || !me.Role.IsAdmin()) throw new UnauthorizedAccessException(T("Seuls les administrateurs du dossier peuvent modifier la liste d'accès.", "Only the folder's administrators can change the access list."));
        if (!me.SigningPublicKey.AsSpan().SequenceEqual(author.PublicKey)) throw new UnauthorizedAccessException(T("Clé de signature inattendue pour ce compte.", "Unexpected signing key for this account."));
        var record = current with
        {
            Name = name ?? current.Name, Format = FormatFor(members, name ?? current.Name), Sequence = current.Sequence + 1, KeyVersion = keyVersion, Members = members, Recovery = recovery,
            History = history, PreviousHash = current.Hash(), AuthorSid = me.Sid, Timestamp = DateTimeOffset.UtcNow, Signature = null,
        };
        return Sign(record, author);
    }

    private static bool IsValidName(string name)
    {
        try { return CheckName(name) == name; }
        catch (ArgumentException) { return false; }
    }

    /// <summary>Un membre sans domaine est désigné par l'empreinte de sa clé de signature : l'une ne va pas sans l'autre.</summary>
    private static void RequireKeyIdsBound(FolderKeyRecord record) =>
        Require(record.Members.All(m => !OffDomainIdentity.IsKeyId(m.Sid) || m.Sid == OffDomainIdentity.IdFor(m.SigningPublicKey)),
            T("Identifiant de membre sans domaine incohérent avec sa clé de signature.", "No-domain member identifier inconsistent with its signing key."));

    private static FolderKeyRecord Sign(FolderKeyRecord record, SigningKey author) =>
        record with { Signature = author.Sign(record.SignedBytes()) };

    private static void VerifySignature(FolderKeyRecord record, byte[] publicKey) =>
        Require(record.Signature is not null && SigningPublicKey.Verify(publicKey, record.SignedBytes(), record.Signature),
            T("Signature du fichier de clé invalide.", "Invalid key file signature."));

    private static List<RecoveryEntry> WrapRecovery(IEnumerable<(string Label, byte[] PublicKey)> recovery, byte[] key) =>
        recovery.Select(r => new RecoveryEntry(r.Label, r.PublicKey, RecoveryKeys.Wrap(r.PublicKey, key))).ToList();

    private static byte[] HistoryAad(Guid folderId, uint version) =>
        Primitives.Concat("ALGS-historique-v1"u8.ToArray(), folderId.ToByteArray(), Primitives.UInt32BE(version));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}

/// <summary>Le compte courant n'est pas (ou plus) dans la liste d'accès du dossier.</summary>
/// <summary>L'accès temporaire du compte courant est terminé (date de fin signée dans le journal).</summary>
public sealed class AccessEndedException(DateTimeOffset end) : UnauthorizedAccessException(Text.Lang.T(
    $"Votre accès à ce dossier s'est terminé le {end.LocalDateTime:dd/MM/yyyy à HH:mm}.", $"Your access to this folder ended on {end.LocalDateTime:yyyy-MM-dd HH:mm}."))
{
    public DateTimeOffset End { get; } = end;
}

public sealed class NotAMemberException() : UnauthorizedAccessException(Text.Lang.T("Vous n'êtes pas dans la liste d'accès de ce dossier.", "You are not in the access list of this folder."));
