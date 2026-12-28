using System.Text.Json;
using Algosafe.Core.Crypto;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Services;

/// <summary>
/// Un service : son responsable de service (identité de signature + clé de récupération) et ses membres.
/// Être membre d'un service ne donne aucun accès : cela sert seulement de service par défaut à la création d'un dossier.
/// </summary>
public sealed record ServiceEntry(string Name, string CadreSid, byte[] CadreSigningKey, RecoveryPublicKey CadreRecovery,
    IReadOnlyList<string> Members)
{
    /// <summary>
    /// Membres qui sont un identifiant partagé du service (session commune d'un poste de soins…), et non une personne
    /// (0.14.0). Sous-ensemble de <see cref="Members"/>, absent du JSON quand il est vide : les versions déjà signées gardent
    /// exactement les mêmes octets ; un agent plus ancien refuse une version qui l'utilise.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? SharedMembers { get; init; }

    public bool IsShared(string sid) => SharedMembers?.Contains(sid) == true;

    /// <summary>
    /// Pôle de rattachement (0.15.0) : son responsable de pôle récupère les dossiers du service à la place du responsable
    /// des services, et peut gérer le service. Absent du JSON pour un service sans pôle (mêmes octets qu'avant).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Pole { get; init; }

    /// <summary>
    /// Réglages imposés par les responsables à certains membres du service (0.17.0) : hors ligne, durée hors ligne, mode
    /// parano, dossier personnel, démarrage automatique. L'installateur garde le dernier mot (ses réglages passent devant).
    /// Absent du JSON quand il est vide (mêmes octets qu'avant) ; un agent plus ancien refuse une version qui l'utilise.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Fleet.FleetPerson>? MemberSettings { get; init; }

    public Fleet.FleetSettings SettingsOf(string sid) =>
        MemberSettings?.FirstOrDefault(m => m.Sid == sid)?.Settings ?? Fleet.FleetSettings.None;
}

/// <summary>
/// Un pôle (0.15.0) : regroupe des services sous un responsable de pôle (cadre de pôle), désigné par le responsable des
/// services. Le responsable de pôle ajoute des services à son pôle, change leurs responsables et leurs membres, et récupère
/// leurs dossiers ; il ne touche ni aux autres pôles, ni aux services sans pôle, ni au haut de la liste.
/// </summary>
public sealed record PoleEntry(string Name, string CadreSid, byte[] CadreSigningKey, RecoveryPublicKey CadreRecovery);

/// <summary>Signature d'une entrée de la liste des services.</summary>
public sealed record ServiceSignature(string Sid, byte[] Signature);

/// <summary>
/// Une version de la liste des services, stockée dans <c>.algosafe-services/NNNNNN.json</c> à côté des dossiers.
/// Le responsable des services la signe ; un responsable de service peut seulement changer les membres de son service ;
/// deux responsables de service ensemble peuvent remplacer un responsable des services qui a perdu sa clé (décision du 25/11).
/// </summary>
public sealed record ServiceListRecord(
    int Format,
    long Sequence,
    string PoleSid,
    byte[] PoleSigningKey,
    RecoveryPublicKey PoleRecovery,
    RecoveryPublicKey? LastResort,
    IReadOnlyList<ServiceEntry> Services,
    string Change,
    byte[]? PreviousHash,
    DateTimeOffset Timestamp,
    IReadOnlyList<ServiceSignature> Signatures)
{
    public ServiceEntry? Service(string? name) =>
        name is null ? null : Services.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Pôles (0.15.0), absents du JSON quand il n'y en a aucun : les versions déjà signées gardent exactement les mêmes octets ;
    /// un agent plus ancien refuse une version qui les utilise (sa signature ne se vérifie plus sans ce champ).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PoleEntry>? Poles { get; init; }

    /// <summary>
    /// Nom de l'organisation (0.23.0), donné par le responsable des services : « Hôpital A », « GHT X »… Absent du JSON tant
    /// qu'il n'est pas donné (mêmes octets qu'avant) ; un agent plus ancien refuse une version qui le porte.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Organisation { get; init; }

    /// <summary>
    /// Règle « comptes du domaine seulement » (0.24.0), posée par le responsable des services : voir <see cref="DomainRule"/>.
    /// Absente du JSON tant qu'elle n'est pas posée (mêmes octets qu'avant) ; un agent plus ancien refuse une version qui la porte.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DomainRule? DomainOnly { get; init; }

    /// <summary>Le compte peut-il être membre d'un dossier de service ou d'un service ? (toujours vrai sans règle)</summary>
    public bool AllowsAccount(string sid) => DomainOnly?.Allows(sid) ?? true;

    /// <summary>
    /// Vue de <see cref="Poles"/> jamais nulle. Exclue du JSON : sinon elle ajoute « poleList » aux octets signés et à
    /// l'empreinte, et les listes créées avant 0.15.0 ne se vérifient plus (corrigé en 0.15.5).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<PoleEntry> PoleList => Poles ?? [];

    public PoleEntry? PoleNamed(string? name) =>
        name is null ? null : PoleList.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Pôle d'un service, ou null s'il dépend directement du responsable des services.</summary>
    public PoleEntry? PoleOf(ServiceEntry s) => PoleNamed(s.Pole);

    /// <summary>Pôles dont le compte est responsable.</summary>
    public IEnumerable<PoleEntry> PolesManagedBy(string sid) => PoleList.Where(p => p.CadreSid == sid);

    /// <summary>Le compte peut-il gérer ce service (responsable des services, ou responsable de son pôle) ?</summary>
    public bool CanManage(string sid, ServiceEntry s) => sid == PoleSid || PoleOf(s)?.CadreSid == sid;

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Json.Options);
    public static ServiceListRecord FromJson(byte[] json) =>
        JsonSerializer.Deserialize<ServiceListRecord>(json, Json.Options) ?? throw new InvalidDataException(T("Liste des services vide.", "Empty department list."));
    public byte[] SignedBytes() => Primitives.Concat("ALGS-services-v1"u8.ToArray(), (this with { Signatures = [] }).ToJson());
    public byte[] Hash() => Primitives.Sha256(ToJson());

    /// <summary>
    /// Clés de récupération attendues pour un dossier de ce service : responsable de service, responsable de son pôle (ou
    /// responsable des services si le service n'a pas de pôle), et clé de dernier recours si elle existe. Null si le service est inconnu.
    /// </summary>
    public IReadOnlyList<RecoveryPublicKey>? RecoveryFor(string service)
    {
        var s = Service(service);
        if (s is null) return null;
        var keys = new List<RecoveryPublicKey> { s.CadreRecovery, PoleOf(s)?.CadreRecovery ?? PoleRecovery };
        if (LastResort is not null) keys.Add(LastResort);
        return keys;
    }

    /// <summary>Services dont le compte est cadre ou membre (pour choisir le service par défaut d'un nouveau dossier).</summary>
    public IEnumerable<ServiceEntry> ServicesOf(string sid) => Services.Where(s => s.CadreSid == sid || s.Members.Contains(sid));

    /// <summary>Comptes déclarés « identifiant partagé » par un service.</summary>
    public IEnumerable<string> SharedAccounts() => Services.SelectMany(s => s.SharedMembers ?? Enumerable.Empty<string>()).Distinct();

    public bool IsSharedAccount(string sid) => Services.Any(s => s.IsShared(sid));

    /// <summary>
    /// Réglages imposés à cette personne par les responsables de ses services : le plus strict l'emporte quand deux services
    /// ne disent pas la même chose.
    /// </summary>
    public Fleet.FleetSettings SettingsFor(string? sid) =>
        sid is null ? Fleet.FleetSettings.None
            : Services.Where(s => s.Members.Contains(sid)).Select(s => s.SettingsOf(sid)).Aggregate(Fleet.FleetSettings.None, Fleet.FleetSettings.Strictest);
}

/// <summary>Règles de modification de la liste des services.</summary>
public static class ServiceRules
{
    public const int CurrentFormat = 1;

    /// <summary>Première version, créée et signée par le premier responsable des services, désigné par le déployeur.</summary>
    public static ServiceListRecord Create(SigningKey poleKey, string poleSid, RecoveryPublicKey poleRecovery, RecoveryPublicKey? lastResort, string? organisation = null)
    {
        var record = new ServiceListRecord(CurrentFormat, 1, poleSid, poleKey.PublicKey, poleRecovery, lastResort, [],
            "Création de la liste des services", null, DateTimeOffset.UtcNow, [])
            { Organisation = string.IsNullOrWhiteSpace(organisation) ? null : organisation.Trim() };
        CheckShape(record);
        return Sign(record, poleSid, poleKey);
    }

    /// <summary>Prépare la version suivante (non signée) à partir de la version courante.</summary>
    public static ServiceListRecord Next(ServiceListRecord current, string change, Func<ServiceListRecord, ServiceListRecord> edit)
    {
        var next = edit(current) with
        {
            Sequence = current.Sequence + 1, PreviousHash = current.Hash(), Timestamp = DateTimeOffset.UtcNow,
            Change = change, Signatures = [],
        };
        CheckShape(next);
        return next;
    }

    public static ServiceListRecord Sign(ServiceListRecord record, string sid, SigningKey key)
    {
        if (record.Signatures.Any(s => s.Sid == sid)) throw new InvalidOperationException(T("Vous avez déjà signé cette modification.", "You have already signed this change."));
        return record with { Signatures = record.Signatures.Append(new ServiceSignature(sid, key.Sign(record.SignedBytes()))).ToList() };
    }

    /// <summary>
    /// Clé de signature d'une personne, lue dans l'annuaire : l'empreinte vérifiée de vive voix (32 caractères au moins, un responsable étant une ancre de confiance)
    /// doit correspondre, sinon une clé substituée dans l'annuaire passerait inaperçue.
    /// </summary>
    public static byte[] VerifiedKey(IdentityStore store, string sid, string spokenFingerprint)
    {
        var record = store.Find(sid) ?? throw new InvalidOperationException(T("Cette personne n'a pas encore de clé Algosafe : elle doit d'abord ouvrir « Mon empreinte » dans son agent.", "This person has no Algosafe key yet: they must first open \"My fingerprint\" in their agent."));
        if (OffDomainIdentity.IsKeyId(sid)) OffDomainIdentity.Verify(record);
        if (string.IsNullOrWhiteSpace(spokenFingerprint))
            throw new ArgumentException(T("Saisissez l'empreinte que la personne vous lit (« Mon empreinte » dans son agent).", "Enter the fingerprint the person reads to you (\"My fingerprint\" in their agent)."));
        if (!FolderAccess.FingerprintMatches(record.PublicKey, spokenFingerprint, FolderAccess.MinTrustedLength))
            throw new UnauthorizedAccessException(T($"L'empreinte lue ne correspond pas à la clé de cette personne dans l'annuaire ({FolderAccess.MinTrustedLength} caractères au moins). Ne continuez pas : une clé a pu être substituée.", $"The fingerprint read does not match this person's key in the directory ({FolderAccess.MinTrustedLength} characters at least). Do not continue: a key may have been substituted."));
        return record.PublicKey;
    }

    // ---------- Modifications courantes ----------

    public static ServiceListRecord AddService(ServiceListRecord current, string name, string cadreSid, byte[] cadreSigningKey, RecoveryPublicKey cadreRecovery, string? pole = null)
    {
        var p = pole is null ? null : current.PoleNamed(pole) ?? throw new ArgumentException(T($"Pôle inconnu : {pole}.", $"Unknown pole: {pole}."));
        if (current.Service(name) is not null) throw new InvalidOperationException(T($"Le service « {name} » existe déjà.", $"The department \"{name}\" already exists."));
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException(T("Nom de service vide.", "Empty department name."));
        return Next(current, p is null ? $"Service « {name} » ajouté" : $"Service « {name} » ajouté au pôle « {p.Name} »", c => c with
        {
            Services = c.Services.Append(new ServiceEntry(name.Trim(), cadreSid, cadreSigningKey, cadreRecovery, []) { Pole = p?.Name }).ToList(),
        });
    }

    public static ServiceListRecord ChangeCadre(ServiceListRecord current, string service, string cadreSid, byte[] cadreSigningKey, RecoveryPublicKey cadreRecovery)
    {
        var s = current.Service(service) ?? throw new ArgumentException(T($"Service inconnu : {service}.", $"Unknown department: {service}."));
        return Next(current, $"Nouveau responsable de service pour « {s.Name} »", c => c with
        {
            Services = c.Services.Select(x => x.Name == s.Name
                ? x with { CadreSid = cadreSid, CadreSigningKey = cadreSigningKey, CadreRecovery = cadreRecovery } : x).ToList(),
        });
    }

    /// <summary>Ajoute ou retire un membre ; <paramref name="shared"/> : c'est un identifiant partagé du service, pas une personne.</summary>
    public static ServiceListRecord SetMember(ServiceListRecord current, string service, string sid, bool member, bool shared = false)
    {
        var s = current.Service(service) ?? throw new ArgumentException(T($"Service inconnu : {service}.", $"Unknown department: {service}."));
        if (member && shared) RequireCanBeShared(current, sid);
        var members = s.Members.Where(m => m != sid).ToList();
        if (member) members.Add(sid);
        var change = member ? $"{sid} ajouté au service « {s.Name} »{(shared ? " (identifiant partagé)" : "")}" : $"{sid} retiré du service « {s.Name} »";
        return Next(current, change, c => c with
        {
            Services = c.Services.Select(x => x.Name == s.Name
                ? x with { Members = members, SharedMembers = WithShared(x.SharedMembers, sid, member && shared), MemberSettings = member ? x.MemberSettings : WithSettings(x.MemberSettings, sid, Fleet.FleetSettings.None) }
                : x).ToList(),
        });
    }

    /// <summary>Change le type d'un membre existant : personne ou identifiant partagé du service.</summary>
    public static ServiceListRecord SetShared(ServiceListRecord current, string service, string sid, bool shared)
    {
        var s = current.Service(service) ?? throw new ArgumentException(T($"Service inconnu : {service}.", $"Unknown department: {service}."));
        if (!s.Members.Contains(sid)) throw new ArgumentException(T("Ce compte n'est pas membre du service.", "This account is not a member of the department."));
        if (s.IsShared(sid) == shared) throw new InvalidOperationException(T("Ce membre a déjà ce type.", "This member already has this type."));
        if (shared) RequireCanBeShared(current, sid);
        return Next(current, $"{sid} : {(shared ? "identifiant partagé" : "personne")} dans le service « {s.Name} »", c => c with
        {
            Services = c.Services.Select(x => x.Name == s.Name ? x with { SharedMembers = WithShared(x.SharedMembers, sid, shared) } : x).ToList(),
        });
    }

    /// <summary>Réglages qu'un responsable peut imposer à un membre de son service (les autres restent à l'installateur).</summary>
    public static Fleet.FleetSettings ManagerPart(Fleet.FleetSettings s) =>
        new(OfflineAllowed: s.OfflineAllowed, MaxOfflineDays: s.MaxOfflineDays, Paranoid: s.Paranoid) { PersonalFolders = s.PersonalFolders, AutoStart = s.AutoStart };

    /// <summary>Réglages imposés à un membre par les responsables de son service ; des réglages vides les retirent.</summary>
    public static ServiceListRecord SetMemberSettings(ServiceListRecord current, string service, string sid, Fleet.FleetSettings settings)
    {
        var s = current.Service(service) ?? throw new ArgumentException(T($"Service inconnu : {service}.", $"Unknown department: {service}."));
        if (!s.Members.Contains(sid)) throw new ArgumentException(T("Ce compte n'est pas membre du service.", "This account is not a member of the department."));
        if (ManagerPart(settings) != settings)
            throw new ArgumentException(T("Un responsable peut seulement régler le hors ligne, sa durée, le mode parano, le dossier personnel et le démarrage automatique.",
                "A manager can only set offline use, its duration, paranoid mode, the personal folder and automatic start."));
        if (s.SettingsOf(sid) == settings) throw new InvalidOperationException(T("Ce membre a déjà ces réglages.", "This member already has these settings."));
        return Next(current, settings.IsEmpty ? $"{sid} : réglages retirés dans le service « {s.Name} »" : $"{sid} dans le service « {s.Name} » : {settings.DescribeIn(false)}", c => c with
        {
            Services = c.Services.Select(x => x.Name == s.Name ? x with { MemberSettings = WithSettings(x.MemberSettings, sid, settings) } : x).ToList(),
        });
    }

    private static IReadOnlyList<Fleet.FleetPerson>? WithSettings(IReadOnlyList<Fleet.FleetPerson>? current, string sid, Fleet.FleetSettings settings)
    {
        var list = (current ?? []).Where(m => m.Sid != sid).ToList();
        if (!settings.IsEmpty) list.Add(new Fleet.FleetPerson(sid, settings));
        return list.Count == 0 ? null : list; // vide = absent du JSON (mêmes octets qu'avant 0.17.0)
    }

    private static IReadOnlyList<string>? WithShared(IReadOnlyList<string>? current, string sid, bool shared)
    {
        var list = (current ?? []).Where(m => m != sid).ToList();
        if (shared) list.Add(sid);
        return list.Count == 0 ? null : list; // vide = absent du JSON (mêmes octets qu'avant 0.14.0)
    }

    private static void RequireCanBeShared(ServiceListRecord r, string sid)
    {
        if (sid == r.PoleSid || r.Services.Any(s => s.CadreSid == sid) || r.PoleList.Any(p => p.CadreSid == sid))
            throw new InvalidOperationException(T("Un responsable ne peut pas être un identifiant partagé : ce rôle doit désigner une personne.", "A manager cannot be a shared account: this role must designate a person."));
    }

    // ---------- Pôles (0.15.0) ----------

    /// <summary>Nouveau pôle et son responsable (responsable des services seulement).</summary>
    public static ServiceListRecord AddPole(ServiceListRecord current, string name, string cadreSid, byte[] cadreSigningKey, RecoveryPublicKey cadreRecovery)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException(T("Nom de pôle vide.", "Empty pole name."));
        if (current.PoleNamed(name.Trim()) is not null) throw new InvalidOperationException(T($"Le pôle « {name} » existe déjà.", $"The pole \"{name}\" already exists."));
        return Next(current, $"Pôle « {name.Trim()} » ajouté", c => c with
        {
            Poles = c.PoleList.Append(new PoleEntry(name.Trim(), cadreSid, cadreSigningKey, cadreRecovery)).ToList(),
        });
    }

    /// <summary>Nouveau responsable d'un pôle (responsable des services seulement) ; les dossiers de ses services seront ré-emballés.</summary>
    public static ServiceListRecord ChangePoleManager(ServiceListRecord current, string pole, string cadreSid, byte[] cadreSigningKey, RecoveryPublicKey cadreRecovery)
    {
        var p = current.PoleNamed(pole) ?? throw new ArgumentException(T($"Pôle inconnu : {pole}.", $"Unknown pole: {pole}."));
        return Next(current, $"Nouveau responsable de pôle pour « {p.Name} »", c => c with
        {
            Poles = c.PoleList.Select(x => x.Name == p.Name ? x with { CadreSid = cadreSid, CadreSigningKey = cadreSigningKey, CadreRecovery = cadreRecovery } : x).ToList(),
        });
    }

    /// <summary>Retire un pôle sans service (responsable des services seulement).</summary>
    public static ServiceListRecord RemovePole(ServiceListRecord current, string pole)
    {
        var p = current.PoleNamed(pole) ?? throw new ArgumentException(T($"Pôle inconnu : {pole}.", $"Unknown pole: {pole}."));
        if (current.Services.Any(s => s.Pole == p.Name))
            throw new InvalidOperationException(T("Ce pôle a encore des services : rattachez-les d'abord à un autre pôle.", "This pole still has departments: attach them to another pole first."));
        var rest = current.PoleList.Where(x => x.Name != p.Name).ToList();
        return Next(current, $"Pôle « {p.Name} » retiré", c => c with { Poles = rest.Count == 0 ? null : rest });
    }

    /// <summary>Rattache un service à un pôle, ou le rend directement dépendant du responsable des services (null).</summary>
    public static ServiceListRecord SetServicePole(ServiceListRecord current, string service, string? pole)
    {
        var s = current.Service(service) ?? throw new ArgumentException(T($"Service inconnu : {service}.", $"Unknown department: {service}."));
        var p = pole is null ? null : current.PoleNamed(pole) ?? throw new ArgumentException(T($"Pôle inconnu : {pole}.", $"Unknown pole: {pole}."));
        if (s.Pole == p?.Name) throw new InvalidOperationException(T("Le service est déjà rattaché à ce pôle.", "The department is already attached to this pole."));
        return Next(current, p is null ? $"Service « {s.Name} » sans pôle" : $"Service « {s.Name} » rattaché au pôle « {p.Name} »", c => c with
        {
            Services = c.Services.Select(x => x.Name == s.Name ? x with { Pole = p?.Name } : x).ToList(),
        });
    }

    /// <summary>Passation du rôle de responsable des services (signée par le responsable des services sortant, ou par deux responsables de service si sa clé est perdue).</summary>
    public static ServiceListRecord ChangePole(ServiceListRecord current, string sid, byte[] signingKey, RecoveryPublicKey recovery) =>
        Next(current, $"Nouveau responsable des services : {sid}", c => c with { PoleSid = sid, PoleSigningKey = signingKey, PoleRecovery = recovery });

    /// <summary>Nom de l'organisation (responsable des services seulement) ; vide ou null le retire.</summary>
    public static ServiceListRecord SetOrganisation(ServiceListRecord current, string? name)
    {
        var clean = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        return Next(current, clean is null ? "Nom de l'organisation retiré" : $"Organisation nommée « {clean} »", c => c with { Organisation = clean });
    }

    /// <summary>
    /// Pose (identifiant du domaine) ou retire (null) la règle « comptes du domaine seulement » : responsable des services
    /// seulement. Refusée si un responsable ou un membre de service n'est pas un compte de ce domaine.
    /// </summary>
    public static ServiceListRecord SetDomainOnly(ServiceListRecord current, string? domainSid, DateTimeOffset? since = null)
    {
        if (domainSid is null)
            return Next(current, "Règle « comptes du domaine seulement » retirée", c => c with { DomainOnly = null });
        var clean = domainSid.Trim().ToUpperInvariant();
        if (!DomainAccounts.IsDomainSid(clean)) throw new ArgumentException(T("Identifiant de domaine invalide (attendu : S-1-5-21-x-y-z).", "Invalid domain identifier (expected: S-1-5-21-x-y-z)."));
        if (current.DomainOnly is { } same && same.DomainSid == clean) throw new InvalidOperationException(T("Cette règle est déjà posée.", "This rule is already set."));
        return Next(current, $"Comptes du domaine {clean} seulement", c => c with { DomainOnly = new DomainRule(clean, since ?? DateTimeOffset.UtcNow) });
    }

    /// <summary>Comptes de la liste (responsables, membres) qui ne sont pas des comptes du domaine donné.</summary>
    public static IReadOnlyList<string> OutsideDomain(ServiceListRecord r, string domainSid) =>
        new[] { r.PoleSid }.Concat(r.PoleList.Select(p => p.CadreSid)).Concat(r.Services.SelectMany(s => s.Members.Prepend(s.CadreSid)))
            .Distinct().Where(sid => !DomainAccounts.InDomain(domainSid, sid)).ToList();

    public static ServiceListRecord SetLastResort(ServiceListRecord current, RecoveryPublicKey? lastResort) =>
        Next(current, lastResort is null ? "Clé de dernier recours retirée" : $"Clé de dernier recours « {lastResort.Label} »",
            c => c with { LastResort = lastResort });

    // ---------- Vérification ----------

    public static void VerifyGenesis(ServiceListRecord first)
    {
        Require(first.Format == CurrentFormat, "Format de liste des services non pris en charge.");
        Require(first.Sequence == 1 && first.PreviousHash is null, T("Première version de la liste des services invalide.", "Invalid first version of the department list."));
        CheckShape(first);
        Require(ValidSigners(first, s => s == first.PoleSid ? first.PoleSigningKey : null).Contains(first.PoleSid),
            T("La première version doit être signée par le responsable des services.", "The first version must be signed by the departments manager."));
    }

    /// <summary>Qui peut faire quoi : voir la description de <see cref="ServiceListRecord"/>.</summary>
    public static void VerifySuccessor(ServiceListRecord previous, ServiceListRecord next)
    {
        Require(next.Format == CurrentFormat, "Format de liste des services non pris en charge.");
        Require(next.Sequence == previous.Sequence + 1, T("Numéro de version inattendu.", "Unexpected version number."));
        Require(next.PreviousHash is not null && next.PreviousHash.AsSpan().SequenceEqual(previous.Hash()),
            T("La version ne cite pas la précédente : liste falsifiée ou incomplète.", "The version does not cite the previous one: list forged or incomplete."));
        CheckShape(next);
        var signers = ValidSigners(next, sid => KeyIn(previous, sid));
        Require(signers.Count > 0, "Aucune signature valide.");
        if (signers.Contains(previous.PoleSid)) return; // le responsable des services peut tout modifier
        Require(next.Organisation == previous.Organisation, T("Seul le responsable des services nomme l'organisation.", "Only the departments manager names the organisation."));
        Require(Same(next.DomainOnly, previous.DomainOnly), T("Seul le responsable des services pose ou retire la règle « comptes du domaine seulement ».", "Only the departments manager sets or removes the \"domain accounts only\" rule."));

        bool samePoles = Same(next.Poles, previous.Poles);
        var managers = signers.Where(sid => previous.Services.Any(s => s.CadreSid == sid) || previous.PoleList.Any(p => p.CadreSid == sid)).ToHashSet();
        bool poleOnly = Same(next.Services, previous.Services) && Same(next.LastResort, previous.LastResort) && samePoles;
        if (managers.Count >= 2 && poleOnly && next.PoleSid != previous.PoleSid) return; // clé du responsable des services perdue

        // Un responsable de pôle : les services de son pôle seulement (ajout, responsable, membres), sans les en sortir.
        if (samePoles && SamePole(next, previous) && Same(next.LastResort, previous.LastResort))
            foreach (var pole in previous.PoleList.Where(p => signers.Contains(p.CadreSid)))
                if (OnlyPoleServicesChanged(previous, next, pole.Name)) return;

        var cadres = signers.Where(sid => previous.Services.Any(s => s.CadreSid == sid)).ToHashSet();

        // Un responsable de service : seulement les membres de son service.
        foreach (var sid in cadres)
        {
            var expected = next.Services.Select(s =>
            {
                var before = previous.Service(s.Name);
                return before is not null && before.CadreSid == sid ? s with { Members = before.Members, SharedMembers = before.SharedMembers, MemberSettings = before.MemberSettings } : s;
            }).ToList();
            if (Same(expected, previous.Services) && SamePole(next, previous) && Same(next.LastResort, previous.LastResort) && samePoles) return;
        }
        throw new InvalidDataException(T("Modification de la liste des services non autorisée pour ses signataires.", "Change to the department list not allowed for its signers."));
    }

    private static byte[]? KeyIn(ServiceListRecord r, string sid) =>
        sid == r.PoleSid ? r.PoleSigningKey
            : r.PoleList.FirstOrDefault(p => p.CadreSid == sid)?.CadreSigningKey ?? r.Services.FirstOrDefault(s => s.CadreSid == sid)?.CadreSigningKey;

    /// <summary>Aucun service retiré ; seuls changent (ou s'ajoutent) des services du pôle, qui y restent.</summary>
    private static bool OnlyPoleServicesChanged(ServiceListRecord previous, ServiceListRecord next, string pole)
    {
        if (previous.Services.Any(p => next.Service(p.Name) is null)) return false;
        foreach (var s in next.Services)
        {
            var before = previous.Service(s.Name);
            if (before is null || before.Pole == pole) { if (s.Pole != pole) return false; }
            else if (!Same(s, before)) return false;
        }
        return true;
    }

    private static HashSet<string> ValidSigners(ServiceListRecord r, Func<string, byte[]?> keyOf)
    {
        var bytes = r.SignedBytes();
        return r.Signatures.Where(s => keyOf(s.Sid) is { } k && SigningPublicKey.Verify(k, bytes, s.Signature))
            .Select(s => s.Sid).ToHashSet();
    }

    private static void CheckShape(ServiceListRecord r)
    {
        Require(r.Services.Select(s => s.Name.ToUpperInvariant()).Distinct().Count() == r.Services.Count, "Service en double.");
        Require(r.Services.All(s => s.Members.Distinct().Count() == s.Members.Count), "Membre en double dans un service.");
        Require(r.Services.All(s => s.SharedMembers is null || (s.SharedMembers.Count > 0 && s.SharedMembers.Distinct().Count() == s.SharedMembers.Count
            && s.SharedMembers.All(m => s.Members.Contains(m)))), T("Identifiant partagé invalide dans un service.", "Invalid shared account in a department."));
        Require(r.Services.All(s => s.MemberSettings is null || (s.MemberSettings.Count > 0
            && s.MemberSettings.Select(m => m.Sid).Distinct().Count() == s.MemberSettings.Count
            && s.MemberSettings.All(m => s.Members.Contains(m.Sid) && !m.Settings.IsEmpty && ServiceRules.ManagerPart(m.Settings) == m.Settings
                && (m.Settings.MaxOfflineDays is null || Fleet.FleetRules.OfflineDayChoices.Contains(m.Settings.MaxOfflineDays.Value))))),
            T("Réglages de membre invalides dans un service.", "Invalid member settings in a department."));
        Require(r.Organisation is null || (r.Organisation.Length is > 0 and <= 120 && r.Organisation == r.Organisation.Trim() && !r.Organisation.Any(char.IsControl)),
            T("Nom d'organisation invalide.", "Invalid organisation name."));
        Require(r.DomainOnly is null || DomainAccounts.IsDomainSid(r.DomainOnly.DomainSid), T("Identifiant de domaine invalide.", "Invalid domain identifier."));
        if (r.DomainOnly is { } rule && OutsideDomain(r, rule.DomainSid) is { Count: > 0 } outside)
            throw new InvalidDataException(T($"Comptes du domaine seulement : ces comptes de la liste des services n'en font pas partie : {string.Join(", ", outside)}. Retirez-les ou remplacez-les d'abord.",
                $"Domain accounts only: these accounts of the department list are not part of it: {string.Join(", ", outside)}. Remove or replace them first."));
        Require(r.Poles is null || r.Poles.Count > 0, "Liste de pôles vide.");
        Require(r.PoleList.Select(p => p.Name.ToUpperInvariant()).Distinct().Count() == r.PoleList.Count, "Pôle en double.");
        Require(r.PoleList.All(p => !string.IsNullOrWhiteSpace(p.Name)), "Nom de pôle vide.");
        Require(r.Services.All(s => s.Pole is null || r.PoleList.Any(p => p.Name == s.Pole)),
            T("Service rattaché à un pôle inconnu.", "Department attached to an unknown pole."));
        var shared = r.SharedAccounts().ToHashSet();
        Require(!shared.Contains(r.PoleSid) && !r.Services.Any(s => shared.Contains(s.CadreSid)) && !r.PoleList.Any(p => shared.Contains(p.CadreSid)),
            T("Un responsable ne peut pas être un identifiant partagé.", "A manager cannot be a shared account."));
    }

    private static bool SamePole(ServiceListRecord a, ServiceListRecord b) =>
        a.PoleSid == b.PoleSid && a.PoleSigningKey.AsSpan().SequenceEqual(b.PoleSigningKey) && Same(a.PoleRecovery, b.PoleRecovery);

    private static bool Same<T>(T a, T b) =>
        JsonSerializer.SerializeToUtf8Bytes(a, Json.Options).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(b, Json.Options));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}

/// <summary>
/// La liste des services sur le partage : toutes les versions, vérifiées depuis la première, dont l'empreinte
/// est épinglée sur chaque poste (à l'installation, ou à la première ouverture).
/// </summary>
public sealed class ServiceDirectory
{
    public const string DefaultName = ".algosafe-services";
    public const string ProposalFile = "proposition.json";
    private readonly List<ServiceListRecord> _versions;

    private ServiceDirectory(string path, List<ServiceListRecord> versions) { Path = path; _versions = versions; }

    public string Path { get; }
    public IReadOnlyList<ServiceListRecord> Versions => _versions;
    public ServiceListRecord Current => _versions[^1];
    public ServiceListRecord? At(long sequence) => sequence >= 1 && sequence <= _versions.Count ? _versions[(int)sequence - 1] : null;

    public static bool Exists(string path) => File.Exists(System.IO.Path.Combine(path, FileName(1)));

    public static ServiceDirectory Create(string path, ServiceListRecord genesis)
    {
        ServiceRules.VerifyGenesis(genesis);
        if (Exists(path)) throw new InvalidOperationException(T("La liste des services existe déjà.", "The department list already exists."));
        Directory.CreateDirectory(path);
        Write(path, genesis);
        return new ServiceDirectory(path, [genesis]);
    }

    public static ServiceDirectory Load(string path, byte[]? pinnedGenesisHash = null)
    {
        if (!Exists(path)) throw new DirectoryNotFoundException(T("Pas de liste des services à cet emplacement : ", "No department list at this location: ") + path);
        var files = Directory.GetFiles(path, "??????.json").Order(StringComparer.Ordinal).ToList();
        var versions = new List<ServiceListRecord>();
        for (int i = 0; i < files.Count; i++)
        {
            if (System.IO.Path.GetFileName(files[i]) != FileName(i + 1)) throw new InvalidDataException(T($"Version {i + 1} manquante dans la liste des services.", $"Version {i + 1} missing from the department list."));
            var r = ServiceListRecord.FromJson(Files.ShareLimits.ReadAllBytes(files[i], Files.ShareLimits.ChainEntry));
            if (i == 0) ServiceRules.VerifyGenesis(r); else ServiceRules.VerifySuccessor(versions[^1], r);
            versions.Add(r);
        }
        if (pinnedGenesisHash is not null && !versions[0].Hash().AsSpan().SequenceEqual(pinnedGenesisHash))
            throw new InvalidDataException(T("La liste des services ne correspond pas à celle épinglée sur ce poste.", "The department list does not match the one pinned on this PC."));
        return new ServiceDirectory(path, versions);
    }

    /// <summary>
    /// Une liste est-elle déjà épinglée sur ce poste pour cet emplacement ? Une liste déplacée ou remise ailleurs sur le partage
    /// l'est aussi, si sa première version est celle d'une liste déjà épinglée ici (<see cref="AdoptMoved"/>).
    /// </summary>
    public static bool IsPinned(string path, PinStore pins) => pins.GetNamed(PinName(path)) is not null || AdoptMoved(path, pins);

    /// <summary>
    /// Liste trouvée à un emplacement que ce poste ne connaît pas encore, mais dont la première version (donc l'empreinte)
    /// est celle d'une liste déjà épinglée ici : c'est la même liste, déplacée ou remise ailleurs (0.20.0). Elle est épinglée
    /// à ce nouvel emplacement, avec la mémoire de l'ancien (dernière version vue, copies) : une copie plus ancienne déposée
    /// là reste refusée. Personne ne peut fabriquer une autre liste avec la même première version (elle est signée et hachée).
    /// </summary>
    public static bool AdoptMoved(string path, PinStore pins)
    {
        try
        {
            if (!Exists(path)) return false;
            var name = PinName(path);
            return pins.GetNamed(name) is not null || ChainCopies.Adopt(pins, "services-", name, Load(path).Versions[0].Hash());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException
                                       or System.Security.Cryptography.CryptographicException or FormatException or ArgumentException) { return false; }
    }

    /// <summary>Copie, gardée par ce poste, d'une liste des services qu'il a déjà vérifiée (voir <see cref="SavedCopies"/>).</summary>
    /// <param name="Latest">Dernière version copiée.</param>
    public sealed record SavedList(ChainCopies.Saved Chain, ServiceListRecord Latest)
    {
        public byte[] Genesis => Chain.Genesis;
    }

    /// <summary>
    /// Listes des services dont ce poste garde une copie complète (chaque version vérifiée y est copiée, voir
    /// <see cref="ChainCopies"/>), de la plus récente à la plus ancienne ; une même liste vue à plusieurs emplacements
    /// n'apparaît qu'une fois.
    /// </summary>
    public static IReadOnlyList<SavedList> SavedCopies(PinStore pins)
    {
        var list = new List<SavedList>();
        foreach (var c in ChainCopies.SavedChains(pins, "services-"))
        {
            try { list.Add(new SavedList(c, ServiceListRecord.FromJson(c.Last))); }
            catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException) { }
        }
        return list;
    }

    /// <summary>
    /// Remet sur le partage, à <paramref name="path"/>, une liste des services disparue, depuis la copie de ce poste : toutes
    /// ses versions, revérifiées depuis la première. Les signatures et l'empreinte ne changent pas : les autres postes
    /// la reconnaissent (même première version) sans nouvelle saisie d'empreinte. Rien n'est écrit par-dessus une liste existante.
    /// </summary>
    public static ServiceDirectory RestoreFromCopies(PinStore pins, SavedList saved, string path)
    {
        if (Exists(path)) throw new InvalidOperationException(T("Une liste des services existe déjà à cet emplacement.", "A department list already exists at this location."));
        ChainCopies.RestoreChain(pins, saved.Chain, path, PinName(path), () => Load(path, saved.Genesis));
        return LoadPinned(path, pins);
    }

    /// <summary>Ouvre la liste en l'épinglant à la première ouverture (comme les dossiers).</summary>
    public static ServiceDirectory LoadPinned(string path, PinStore pins)
    {
        AdoptMoved(path, pins);
        var first = Load(path);
        var pinned = pins.GetNamed(PinName(path));
        if (pinned is null) pins.SetNamed(PinName(path), first.Versions[0].Hash());
        else first = Load(path, pinned);
        // Liste raccourcie sur le partage (dernières versions supprimées) : une clé de cadre retirée reviendrait.
        // Complétée d'abord avec les copies du poste si le partage a été restauré depuis une sauvegarde plus ancienne.
        var pin = pins.GetNamed(PinName(path));
        return ChainCopies.LoadRepairing(pins, PinName(path), path, first, () => Load(path, pin), d => d.Versions.Select(v => v.Hash()).ToList());
    }

    /// <summary>
    /// Épingle la liste au déploiement, avec l'empreinte affichée par <c>services creer</c> (au moins 16 caractères,
    /// comparée en entier si elle est complète) : la première ouverture ne fait plus confiance à ce qu'elle trouve.
    /// Refuse une liste différente de l'empreinte, ou d'une liste déjà épinglée sur ce poste.
    /// </summary>
    public static ServiceDirectory PinExplicit(string path, PinStore pins, string fingerprint)
    {
        var expected = fingerprint.Replace(" ", "").Replace("-", "").ToUpperInvariant();
        if (expected.Length < 16) throw new ArgumentException(T("Empreinte trop courte : recopiez au moins 16 caractères.", "Fingerprint too short: copy at least 16 characters."));
        var directory = Load(path);
        var actual = Convert.ToHexString(directory.Versions[0].Hash());
        if (!actual.StartsWith(expected, StringComparison.Ordinal))
            throw new InvalidDataException(T("Cette liste des services ne correspond pas à l'empreinte donnée : elle n'est pas épinglée.", "This department list does not match the fingerprint given: it is not pinned."));
        if (pins.GetNamed(PinName(path)) is { } already && !already.AsSpan().SequenceEqual(directory.Versions[0].Hash()))
            throw new InvalidDataException(T("Une autre liste des services est déjà épinglée sur ce poste pour cet emplacement.", "Another department list is already pinned on this PC for this location."));
        pins.SetNamed(PinName(path), directory.Versions[0].Hash());
        return directory;
    }

    /// <summary>
    /// Épingle à l'installation d'un poste (0.41.0) : vérifie la liste si elle est joignable (comme <see cref="PinExplicit"/>),
    /// sinon épingle l'empreinte complète donnée par le programme d'installation, sans rien lire. Renvoie null dans ce second
    /// cas : la liste sera vérifiée contre cette empreinte à sa première lecture.
    /// </summary>
    public static ServiceDirectory? PinAtInstall(string path, PinStore pins, string fingerprint)
    {
        if (InstallPin.Reachable(() => Exists(path)))
        {
            try { return PinExplicit(path, pins, fingerprint); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // partage tombé pendant la lecture
        }
        InstallPin.PinUnread(pins, PinName(path), path, fingerprint, T("la liste des services", "the department list"));
        return null;
    }

    /// <summary>Nom de l'épingle d'une liste, propre à son emplacement (une liste remplacée au même endroit est refusée).</summary>
    public static string PinName(string path) =>
        "services-" + Convert.ToHexString(Primitives.Sha256(System.Text.Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(path).TrimEnd('\\', '/').ToUpperInvariant())))[..16];

    public void Append(ServiceListRecord next)
    {
        Fleet.FleetMove.RequireNotMoved(Path);
        ServiceRules.VerifySuccessor(Current, next);
        Write(Path, next);
        _versions.Add(next);
        var proposal = System.IO.Path.Combine(Path, ProposalFile);
        if (File.Exists(proposal)) File.Delete(proposal);
    }

    // ---------- Proposition en attente d'une seconde signature (remplacement du responsable des services) ----------

    public ServiceListRecord? Proposal
    {
        get
        {
            var p = System.IO.Path.Combine(Path, ProposalFile);
            if (!File.Exists(p)) return null;
            var r = ServiceListRecord.FromJson(Files.ShareLimits.ReadAllBytes(p, Files.ShareLimits.ChainEntry));
            return r.Sequence == Current.Sequence + 1 ? r : null;
        }
    }

    public void Propose(ServiceListRecord partiallySigned) =>
        File.WriteAllBytes(System.IO.Path.Combine(Path, ProposalFile), partiallySigned.ToJson());

    private static string FileName(long sequence) => $"{sequence:D6}.json";

    private static void Write(string path, ServiceListRecord r)
    {
        using var fs = new FileStream(System.IO.Path.Combine(path, FileName(r.Sequence)), FileMode.CreateNew, FileAccess.Write);
        fs.Write(r.ToJson());
    }
}
