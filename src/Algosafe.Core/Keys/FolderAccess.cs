using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Keys;

/// <summary>
/// Modifications de la liste d'accès d'un dossier, telles que les fait l'outil ou la fenêtre « Partager » de l'agent.
/// Chaque opération relit le journal sur le partage, l'ouvre avec l'enveloppe du compte courant et y ajoute une entrée signée.
/// </summary>
public sealed class FolderAccess(Func<FolderJournal> loadJournal, IMemberKeyProtector protector, IdentityStore identities)
{
    public FolderKeyRecord Current => loadJournal().Current;

    /// <summary>Journal relu du partage (première entrée : empreinte épinglée par les invités).</summary>
    public FolderJournal Journal => loadJournal();

    /// <summary>
    /// Appelé juste avant d'écrire une entrée qui crée une nouvelle version de clé (retrait, passage en lecteur…) : l'agent
    /// retient alors les versions de fichiers présentes, pour pouvoir les rechiffrer ensuite (Sync.KnownVersions).
    /// </summary>
    public Action? BeforeNewKeyVersion { get; init; }

    /// <summary>
    /// Règle « comptes du domaine seulement » de la liste des services, pour un dossier rattaché à un service (0.24.0) :
    /// l'ajout d'un compte hors du domaine est refusé. Null pour un dossier personnel ou sans règle.
    /// </summary>
    public Services.DomainRule? DomainRule { get; init; }

    /// <summary>Annuaire des clés de signature utilisé pour les ajouts (personnes proposées dans la fenêtre « Partager »).</summary>
    public IdentityStore Identities => identities;

    /// <summary>Empreinte lisible (8 groupes de 4 caractères hexadécimaux) d'une clé publique de signature.</summary>
    public static string Fingerprint(byte[] publicKey)
    {
        var hex = Convert.ToHexString(SigningPublicKey.FingerprintOf(publicKey));
        return string.Join(" ", Enumerable.Range(0, 8).Select(i => hex.Substring(i * 4, 4)));
    }

    /// <summary>
    /// Caractères hexadécimaux à lire au moins : 16, soit 64 bits. Avec 8 (32 bits), une clé dont l'empreinte commence
    /// pareil se fabriquait en quelques heures de calcul.
    /// </summary>
    public const int MinSpokenLength = 16;

    /// <summary>
    /// Caractères à lire au moins pour une ancre de confiance (revue du 12/12, F3) : 32, soit 128 bits, pour certifier une
    /// personne, ajouter un installateur ou désigner un responsable. Leur clé engage tout le parc et pour longtemps.
    /// </summary>
    public const int MinTrustedLength = 32;

    /// <summary>
    /// L'empreinte lue à voix haute par la personne (<see cref="MinSpokenLength"/> caractères au moins) correspond-elle à la clé trouvée dans l'annuaire ?
    /// Sans cette vérification, quelqu'un qui peut écrire dans l'annuaire pourrait y substituer sa propre clé.
    /// </summary>
    public static bool FingerprintMatches(byte[] publicKey, string spoken, int minLength = MinSpokenLength)
    {
        var given = new string(spoken.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
        return given.Length >= minLength && Convert.ToHexString(SigningPublicKey.FingerprintOf(publicKey)).StartsWith(given, StringComparison.Ordinal);
    }

    /// <summary>
    /// Clé publique de signature d'un compte, lue dans l'annuaire (null s'il n'a pas encore d'identité Algosafe).
    /// La fiche d'une personne sans domaine est vérifiée (identifiant lié à la clé, clé d'échange signée).
    /// </summary>
    public byte[]? PublicKeyOf(string sid)
    {
        var record = identities.Find(sid);
        if (record is not null && OffDomainIdentity.IsKeyId(sid)) OffDomainIdentity.Verify(record);
        return record?.PublicKey;
    }

    /// <summary>Personnes sans domaine de l'annuaire qui ne sont pas encore membres du dossier.</summary>
    public IReadOnlyList<IdentityRecord> OffDomainCandidates()
    {
        var current = Current;
        if (DomainRule is not null) return [];
        return identities.ListOffDomain().Where(r => current.Member(r.Sid) is null).ToList();
    }

    public FolderKeyRecord Add(string sid, Role role, string spokenFingerprint, DateTimeOffset? expires = null)
    {
        if (DomainRule is { } rule && !rule.Allows(sid))
            throw new UnauthorizedAccessException(T("Votre organisation n'autorise que les comptes de son domaine dans les dossiers de ses services : ce compte n'en fait pas partie (compte local, autre domaine ou personne sans domaine).",
                "Your organisation only allows accounts of its domain in its departments' folders: this account is not one of them (local account, other domain or person without a domain)."));
        var publicKey = PublicKeyOf(sid) ?? throw new InvalidOperationException(T("Cette personne n'a pas encore de clé de signature Algosafe : elle doit d'abord lancer l'agent ou l'outil une fois.", "This person has no Algosafe signing key yet: they must first run the agent or the tool once."));
        if (!FingerprintMatches(publicKey, spokenFingerprint))
            throw new UnauthorizedAccessException(T("L'empreinte ne correspond pas à la clé de cette personne dans l'annuaire. Ne l'ajoutez pas et prévenez le responsable de service.", "The fingerprint does not match this person's key in the directory. Do not add them, and tell the department manager."));
        if (Current.Member(sid) is not null) return SetRole(sid, role); // déjà membre : changement de rôle
        return Change((journal, ring, key) => FolderKeys.AddMember(journal.Current, ring, sid, role, publicKey, protector, key, expires));
    }

    /// <summary>
    /// Ajout sans redemander le code : la clé de la personne dans l'annuaire est celle que ce compte a déjà vérifiée
    /// (<see cref="VerifiedPeople"/>). Refusé si la clé a changé depuis.
    /// </summary>
    public FolderKeyRecord AddKnown(string sid, Role role, VerifiedPeople verified, DateTimeOffset? expires = null)
    {
        var publicKey = PublicKeyOf(sid);
        if (!verified.IsVerified(sid, publicKey))
            throw new UnauthorizedAccessException(T("La clé de cette personne a changé depuis votre dernière vérification : demandez-lui de nouveau son empreinte.",
                "This person's key has changed since you last checked it: ask them for their fingerprint again."));
        return Add(sid, role, Fingerprint(publicKey!), expires);
    }

    /// <summary>Certificats d'identité rangés avec l'annuaire de ce dossier.</summary>
    public CertificateStore Certificates => CertificateStore.For(identities);

    /// <summary>Certificat valide (et rôle de son auteur) de la clé actuelle de <paramref name="sid"/> dans l'annuaire, ou null.</summary>
    public (IdentityCertificate Certificate, string Role)? CertificateOf(string sid, CertificationTrust trust) =>
        Certificates.Valid(sid, PublicKeyOf(sid), trust);

    /// <summary>
    /// Ajout sans code d'une personne dont la clé actuelle est certifiée par un installateur ou un responsable reconnu
    /// par <paramref name="trust"/> (réglages du parc et liste des services épinglés). Refusé sinon.
    /// </summary>
    public FolderKeyRecord AddCertified(string sid, Role role, CertificationTrust trust, DateTimeOffset? expires = null)
    {
        var publicKey = PublicKeyOf(sid);
        if (Certificates.Valid(sid, publicKey, trust) is null)
            throw new UnauthorizedAccessException(T("L'identité de cette personne n'est pas (ou plus) certifiée dans le parc : demandez-lui son empreinte.",
                "This person's identity is not (or no longer) certified in the fleet: ask them for their fingerprint."));
        return Add(sid, role, Fingerprint(publicKey!), expires);
    }

    /// <summary>
    /// Certifie pour tout le parc la clé actuelle de <paramref name="sid"/>, après vérification de l'empreinte lue de vive
    /// voix. Seulement pour un installateur ou un responsable de cette personne (voir <see cref="CertificationTrust"/>).
    /// </summary>
    public IdentityCertificate Certify(string sid, string spokenFingerprint, CertificationTrust trust, DateTimeOffset now)
    {
        var publicKey = PublicKeyOf(sid) ?? throw new InvalidOperationException(T("Cette personne n'a pas encore de clé de signature Algosafe.", "This person has no Algosafe signing key yet."));
        if (!FingerprintMatches(publicKey, spokenFingerprint))
            throw new UnauthorizedAccessException(T("L'empreinte ne correspond pas à la clé de cette personne dans l'annuaire : ne la certifiez pas.", "The fingerprint does not match this person's key in the directory: do not certify it."));
        using var key = identities.OpenOwn(protector);
        if (!trust.CanCertify(protector.CurrentUserSid, key.PublicKey, sid))
            throw new UnauthorizedAccessException(T("Seuls un installateur du parc ou un responsable de cette personne peuvent certifier son identité.", "Only a fleet installer or one of this person's managers can certify their identity."));
        return Certificates.Certify(sid, publicKey, key, protector.CurrentUserSid, now);
    }

    /// <summary>Le compte courant peut-il certifier <paramref name="sid"/> ? (Faux si sa clé ne s'ouvre pas.)</summary>
    public bool CanCertify(string sid, CertificationTrust trust)
    {
        var me = identities.Find(protector.CurrentUserSid);
        return me is not null && trust.CanCertify(protector.CurrentUserSid, me.PublicKey, sid);
    }

    /// <summary>
    /// Garde-fou : vrai si la clé notée pour le compte courant dans ce dossier n'est pas la sienne (un administrateur, ou un
    /// certificat, a fait entrer une autre clé à son nom). Le compte doit alors prévenir les administrateurs.
    /// </summary>
    public bool OwnKeyMismatch(byte[] myPublicKey) =>
        Current.Member(protector.CurrentUserSid) is { } me && !me.SigningPublicKey.AsSpan().SequenceEqual(myPublicKey);

    /// <summary>
    /// Invitation à distance (0.25.0) d'une personne sans domaine : administrateur seulement, refusée quand la liste des
    /// services n'autorise que les comptes du domaine. Le code est à envoyer par un autre canal que le fichier.
    /// </summary>
    public (Invitations.Invitation Invitation, string Code) Invite(string inviterName, Role role, string folderName, string? location, DateTimeOffset now)
    {
        if (DomainRule is not null)
            throw new UnauthorizedAccessException(T("Votre organisation n'autorise que les comptes de son domaine dans les dossiers de ses services : pas d'invitation de personnes sans domaine.",
                "Your organisation only allows accounts of its domain in its departments' folders: people without a domain cannot be invited."));
        var journal = loadJournal();
        var me = journal.Current.Member(protector.CurrentUserSid);
        if (me is null || !me.Role.IsAdmin()) throw new UnauthorizedAccessException(T("Seuls les administrateurs du dossier peuvent inviter.", "Only the folder's administrators can invite."));
        return Invitations.InvitationRules.Create(journal.Current.FolderId, journal.Entries[0].Hash(), protector.CurrentUserSid, me.SigningPublicKey,
            inviterName, role, folderName, location, now);
    }

    /// <summary>
    /// Accepte la réponse à une invitation de ce dossier : vérifiée avec le code, la fiche de l'invité est publiée dans
    /// l'annuaire puis ajoutée avec le rôle prévu (son empreinte complète vient de la réponse authentifiée).
    /// </summary>
    public FolderKeyRecord AcceptInvitation(Invitations.Invitation invitation, string code, Invitations.InvitationResponse response, DateTimeOffset now)
    {
        if (invitation.FolderId != Current.FolderId) throw new InvalidDataException(T("Cette invitation concerne un autre dossier.", "This invitation belongs to another folder."));
        var identity = Invitations.InvitationRules.Accept(invitation, code, response, now);
        identities.PublishOffDomain(identity);
        return Add(identity.Sid, invitation.Role, Fingerprint(identity.PublicKey));
    }

    /// <summary>Fixe, change ou retire (null) la date de fin d'accès d'un membre.</summary>
    public FolderKeyRecord SetExpiry(string sid, DateTimeOffset? expires) =>
        Change((journal, _, key) => FolderKeys.SetExpiry(journal.Current, sid, expires, protector, key));

    /// <summary>Retire les accès temporaires terminés (agent d'un administrateur) ; null s'il n'y en a pas.</summary>
    public FolderKeyRecord? RemoveExpired(DateTimeOffset now)
    {
        if (FolderKeys.Expired(Current, now).Count == 0) return null;
        return Change((journal, ring, key) =>
        {
            var (record, newRing) = FolderKeys.RemoveExpired(journal.Current, ring, now, protector, key)
                ?? throw new IOException(T("Accès déjà retirés par un autre administrateur.", "Access already removed by another administrator."));
            newRing.Dispose();
            return record;
        });
    }

    /// <summary>
    /// Migration post-quantique (agent d'un administrateur) : nouvelle version de clé dès qu'un membre peut recevoir une
    /// enveloppe post-quantique. Null s'il n'y a rien à faire.
    /// </summary>
    public FolderKeyRecord? UpgradeToPostQuantum()
    {
        if (FolderKeys.PostQuantumUpgradable(Current, protector).Count == 0) return null;
        return Change((journal, ring, key) =>
        {
            var (record, newRing) = FolderKeys.UpgradeToPostQuantum(journal.Current, ring, protector, key)
                ?? throw new IOException(T("Clé déjà renouvelée par un autre administrateur.", "Key already renewed by another administrator."));
            newRing.Dispose();
            return record;
        });
    }

    /// <summary>
    /// Retire les membres hors du domaine imposé (agent d'un administrateur du domaine) : ceux ajoutés après la pose de la
    /// règle, et tous les autres une fois le préavis passé. Null s'il n'y a rien à retirer.
    /// </summary>
    public FolderKeyRecord? RemoveOutOfDomain(DateTimeOffset now)
    {
        if (DomainRule is not { } rule) return null;
        var journal = loadJournal();
        var due = FolderKeys.OutOfDomainDue(journal.Entries, rule, now).Select(m => m.Sid).ToHashSet();
        if (due.Count == 0) return null;
        return Change((j, ring, key) =>
        {
            var (record, newRing) = FolderKeys.RemoveMembers(j.Current, ring, due, protector, key)
                ?? throw new IOException(T("Accès déjà retirés par un autre administrateur.", "Access already removed by another administrator."));
            newRing.Dispose();
            return record;
        });
    }

    public FolderKeyRecord SetRole(string sid, Role role) =>
        Change((journal, ring, key) =>
        {
            var (record, newRing) = FolderKeys.ChangeRole(journal.Current, ring, sid, role, protector, key);
            newRing?.Dispose();
            return record;
        });

    /// <summary>Retrait : nouvelle version de clé (la personne garde l'accès aux versions qu'elle a pu lire).</summary>
    public FolderKeyRecord Remove(string sid) =>
        Change((journal, ring, key) =>
        {
            var (record, newRing) = FolderKeys.RemoveMember(journal.Current, ring, sid, protector, key);
            newRing.Dispose();
            return record;
        });

    /// <summary>Renomme le dossier (personnes autorisées, 0.39.0) : le nouveau nom est signé dans le journal.</summary>
    public FolderKeyRecord Rename(string name) =>
        ChangePlace((current, key) => FolderKeys.Rename(current, name, protector, key));

    /// <summary>Déplace le dossier (personnes autorisées) : le nouvel emplacement est signé dans le journal.</summary>
    public FolderKeyRecord Move(string location) =>
        ChangePlace((current, key) => FolderKeys.Move(current, location, protector, key));

    /// <summary>Qui peut renommer ou déplacer le dossier (propriétaire), et son emplacement actuel fixé.</summary>
    public FolderKeyRecord SetMoveControl(string control, IReadOnlyList<string>? movers, string? location) =>
        Change((journal, _, key) => FolderKeys.SetMoveControl(journal.Current, control, movers, location, protector, key));

    /// <summary>Nom ou emplacement : ouvert aux membres désignés, sans déverrouiller la clé du dossier.</summary>
    private FolderKeyRecord ChangePlace(Func<FolderKeyRecord, SigningKey, FolderKeyRecord> edit)
    {
        var journal = loadJournal();
        using var key = identities.OpenOwn(protector);
        var next = edit(journal.Current, key);
        try { journal.Append(next); }
        catch (IOException) { throw new IOException(T("Quelqu'un vient de modifier le dossier : recommencez.", "Someone has just changed the folder: try again.")); }
        return next;
    }

    public FolderKeyRecord TransferOwnership(string sid) =>
        Change((journal, _, key) => FolderKeys.TransferOwnership(journal.Current, sid, protector, key));

    private FolderKeyRecord Change(Func<FolderJournal, FolderKeyRing, SigningKey, FolderKeyRecord> edit)
    {
        var journal = loadJournal();
        var me = journal.Current.Member(protector.CurrentUserSid);
        if (me is null || !me.Role.IsAdmin()) throw new UnauthorizedAccessException(T("Seuls les administrateurs du dossier peuvent modifier la liste d'accès.", "Only the folder's administrators can change the access list."));
        using var key = identities.OpenOwn(protector);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        var next = edit(journal, ring, key);
        if (next.KeyVersion > journal.Current.KeyVersion) BeforeNewKeyVersion?.Invoke();
        try { journal.Append(next); }
        catch (IOException) { throw new IOException(T("Un autre administrateur vient de modifier la liste d'accès : recommencez.", "Another administrator has just changed the access list: try again.")); }
        return next;
    }
}
