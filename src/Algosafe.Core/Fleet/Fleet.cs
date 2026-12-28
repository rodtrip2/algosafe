using System.Text.Json;
using Algosafe.Core.Crypto;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Fleet;

/// <summary>
/// Réglages imposés aux agents. Chaque champ à null laisse l'utilisateur libre ; une valeur l'impose
/// (la case correspondante est grisée dans l'agent).
/// </summary>
public sealed record FleetSettings(
    bool? OffDomain = null,
    bool? OfflineAllowed = null,
    int? MaxOfflineDays = null,
    bool? Paranoid = null,
    bool? AutoUpdate = null)
{
    public static readonly FleetSettings None = new();

    /// <summary>
    /// Lancement automatique de l'agent à l'ouverture de session (0.4.0). Absent du JSON quand il est libre, pour que les
    /// versions déjà signées gardent exactement les mêmes octets ; un agent plus ancien refuse une version qui l'impose.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? AutoStart { get; init; }

    /// <summary>Création de dossiers personnels autorisée ou interdite (0.5.0, absent du JSON quand libre).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? PersonalFolders { get; init; }

    /// <summary>
    /// Compte partagé (session commune d'un poste de soins, 0.5.0) : affiché « compte partagé » chez tous les agents du parc,
    /// et dossier personnel interdit. Utile dans une exception ; absent du JSON quand il n'est pas imposé.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? SharedAccount { get; init; }

    /// <summary>
    /// Icône des dossiers Algosafe imposée à tout le parc (0.6.0) : « a », « b », « c » ou « d » (variantes de
    /// l'agent). Absent du JSON quand chacun choisit la sienne.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? FolderIcon { get; init; }

    /// <summary>
    /// Dossier du partage « transparent » (0.9.0) : ouvert dans l'Explorateur, il affiche la copie en clair du poste
    /// (raccourci de dossier de Windows posé sur le partage). Absent du JSON quand chacun choisit.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? ShareRedirect { get; init; }

    /// <summary>
    /// Protection post-quantique (0.31.0) : chaque compte du domaine reçoit une clé d'échange hybride ECDH P-384 +
    /// ML-KEM-1024 (code papier à garder), et les nouvelles clés (signature, identités sans domaine, récupération) sont
    /// hybrides. Absent du JSON quand ce n'est pas imposé ; un agent plus ancien refuse une version qui l'impose.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? PostQuantum { get; init; }

    /// <summary>
    /// Qui peut renommer ou déplacer les dossiers (0.39.0) : <see cref="Keys.FolderKeys.MoveByOwner"/> ou
    /// <see cref="Keys.FolderKeys.MoveByAdmins"/>. L'agent du propriétaire de chaque dossier l'inscrit dans le journal
    /// du dossier, avec son emplacement actuel. Absent du JSON quand chaque propriétaire choisit ; un agent plus ancien
    /// refuse une version qui l'impose.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? FolderMoveControl { get; init; }

    /// <summary>Variantes d'icône de dossier connues.</summary>
    public static readonly IReadOnlyList<string> FolderIcons = ["a", "b", "c", "d"];

    /// <summary>Un dossier personnel peut-il être créé avec ces réglages ? (calculé : jamais écrit dans le JSON signé)</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool PersonalFolderAllowed => SharedAccount != true && PersonalFolders != false;

    /// <summary>Superpose <paramref name="over"/> : ses valeurs non nulles remplacent les miennes.</summary>
    public FleetSettings With(FleetSettings over) => new(
        over.OffDomain ?? OffDomain, over.OfflineAllowed ?? OfflineAllowed, over.MaxOfflineDays ?? MaxOfflineDays,
        over.Paranoid ?? Paranoid, over.AutoUpdate ?? AutoUpdate) { AutoStart = over.AutoStart ?? AutoStart, PersonalFolders = over.PersonalFolders ?? PersonalFolders, SharedAccount = over.SharedAccount ?? SharedAccount, FolderIcon = over.FolderIcon ?? FolderIcon, ShareRedirect = over.ShareRedirect ?? ShareRedirect, PostQuantum = over.PostQuantum ?? PostQuantum, FolderMoveControl = over.FolderMoveControl ?? FolderMoveControl };

    public bool IsEmpty => this == None;

    /// <summary>
    /// Le plus strict des deux, réglage par réglage (personne membre de deux services qui ne disent pas la même chose) :
    /// hors ligne interdit, durée la plus courte, mode parano imposé, dossier personnel interdit, démarrage automatique, protection post-quantique.
    /// Pour les autres réglages, le premier qui en impose un.
    /// </summary>
    public static FleetSettings Strictest(FleetSettings a, FleetSettings b) => new(
        a.OffDomain is null || b.OffDomain is null ? a.OffDomain ?? b.OffDomain : a.OffDomain.Value && b.OffDomain.Value,
        a.OfflineAllowed is null || b.OfflineAllowed is null ? a.OfflineAllowed ?? b.OfflineAllowed : a.OfflineAllowed.Value && b.OfflineAllowed.Value,
        a.MaxOfflineDays is null || b.MaxOfflineDays is null ? a.MaxOfflineDays ?? b.MaxOfflineDays : Math.Min(a.MaxOfflineDays.Value, b.MaxOfflineDays.Value),
        a.Paranoid is null || b.Paranoid is null ? a.Paranoid ?? b.Paranoid : a.Paranoid.Value || b.Paranoid.Value,
        a.AutoUpdate ?? b.AutoUpdate)
    {
        AutoStart = a.AutoStart is null || b.AutoStart is null ? a.AutoStart ?? b.AutoStart : a.AutoStart.Value || b.AutoStart.Value,
        PersonalFolders = a.PersonalFolders is null || b.PersonalFolders is null ? a.PersonalFolders ?? b.PersonalFolders : a.PersonalFolders.Value && b.PersonalFolders.Value,
        SharedAccount = a.SharedAccount ?? b.SharedAccount, FolderIcon = a.FolderIcon ?? b.FolderIcon, ShareRedirect = a.ShareRedirect ?? b.ShareRedirect,
        PostQuantum = a.PostQuantum is null || b.PostQuantum is null ? a.PostQuantum ?? b.PostQuantum : a.PostQuantum.Value || b.PostQuantum.Value,
        FolderMoveControl = a.FolderMoveControl is null || b.FolderMoveControl is null ? a.FolderMoveControl ?? b.FolderMoveControl
            : Keys.FolderKeys.AtLeastAsStrict(a.FolderMoveControl, b.FolderMoveControl) ? a.FolderMoveControl : b.FolderMoveControl,
    };

    /// <summary>Description lisible (journal, fenêtre, outil en ligne de commande).</summary>
    public string Describe() => DescribeIn(Text.Lang.English);

    /// <summary>Description dans une langue donnée (les changements signés sont décrits en français).</summary>
    public string DescribeIn(bool english)
    {
        string T(string fr, string en) => english ? en : fr;
        var parts = new List<string>();
        if (OffDomain is { } o) parts.Add(o ? T("sans domaine autorisé", "no-domain allowed") : T("sans domaine interdit", "no-domain forbidden"));
        if (OfflineAllowed is { } h) parts.Add(h ? T("hors ligne autorisé", "offline allowed") : T("hors ligne interdit", "offline forbidden"));
        if (MaxOfflineDays is { } d) parts.Add(T($"durée hors ligne {d} jours au plus", $"offline for {d} days at most"));
        if (Paranoid is { } p) parts.Add(p ? T("mode parano imposé", "paranoid mode enforced") : T("mode parano interdit", "paranoid mode forbidden"));
        if (AutoUpdate is { } u) parts.Add(u ? T("mises à jour automatiques oui", "automatic updates on") : T("mises à jour automatiques non", "automatic updates off"));
        if (AutoStart is { } a) parts.Add(a ? T("démarrage automatique oui", "automatic start on") : T("démarrage automatique non", "automatic start off"));
        if (PersonalFolders is { } pf) parts.Add(pf ? T("dossier personnel autorisé", "personal folder allowed") : T("dossier personnel interdit", "personal folder forbidden"));
        if (FolderIcon is { } fi) parts.Add(T($"icône des dossiers {fi.ToUpperInvariant()}", $"folder icon {fi.ToUpperInvariant()}"));
        if (ShareRedirect is { } sr) parts.Add(sr ? T("dossier du partage transparent oui", "transparent share folder on") : T("dossier du partage transparent non", "transparent share folder off"));
        if (PostQuantum is { } pq) parts.Add(pq ? T("protection post-quantique oui", "post-quantum protection on") : T("protection post-quantique non", "post-quantum protection off"));
        if (FolderMoveControl is { } mc) parts.Add(mc == Keys.FolderKeys.MoveByOwner ? T("renommer ou déplacer un dossier : propriétaire seul", "renaming or moving a folder: owner only")
            : T("renommer ou déplacer un dossier : administrateurs", "renaming or moving a folder: administrators"));
        if (SharedAccount is { } sh) parts.Add(sh ? T("compte partagé", "shared account") : T("compte individuel", "individual account"));
        return parts.Count == 0 ? T("aucun réglage imposé", "no enforced setting") : string.Join(", ", parts);
    }
}

/// <summary>Emplacement et empreinte complète (première version) d'un parc.</summary>
public sealed record FleetLink(string Path, string Fingerprint);

/// <summary>Un installateur : compte du domaine ou identité sans domaine, avec sa clé de signature.</summary>
public sealed record FleetInstaller(string Sid, string Name, byte[] SigningKey);

/// <summary>Exception pour certaines personnes (comptes du domaine ou identités K-) : remplace les réglages du parc.</summary>
public sealed record FleetException(string Label, IReadOnlyList<string> Sids, FleetSettings Settings);

/// <summary>Réglages imposés à une seule personne (0.17.0) : appliqués après le parc et les groupes (exceptions).</summary>
public sealed record FleetPerson(string Sid, FleetSettings Settings);

/// <summary>
/// Une version des réglages du parc, dans <c>.algosafe-parc/NNNNNN.json</c> à côté des dossiers. Signée par un
/// installateur de la version précédente (la première, par le premier installateur). L'installateur ne reçoit aucun accès
/// aux dossiers : il règle le comportement des agents et valide les mises à jour.
/// </summary>
public sealed record FleetRecord(
    int Format,
    long Sequence,
    IReadOnlyList<FleetInstaller> Installers,
    FleetSettings Settings,
    IReadOnlyList<FleetException> Exceptions,
    string Change,
    byte[]? PreviousHash,
    DateTimeOffset Timestamp,
    string SignerSid,
    byte[] Signature)
{
    /// <summary>
    /// Parc rattaché à un autre (dernière version, plus aucune après) : les postes qui suivaient ce parc passent d'eux-mêmes
    /// au parc indiqué, après avoir vérifié son empreinte complète. Absent des versions ordinaires (format inchangé).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FleetLink? MergedInto { get; init; }

    /// <summary>
    /// Réglages individuels (0.17.0), absents du JSON quand il n'y en a aucun : les versions déjà signées gardent exactement
    /// les mêmes octets ; un agent plus ancien refuse une version qui les utilise.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<FleetPerson>? People { get; init; }

    /// <summary>
    /// Licence exigée (0.30.0) : nom du titulaire. Un poste qui suit ce parc sans licence valide de ce titulaire passe en
    /// lecture seule (retirer le fichier de licence ne lève donc plus le blocage). Absente du JSON quand rien n'est exigé :
    /// les versions déjà signées gardent les mêmes octets ; un agent plus ancien refuse une version qui l'utilise.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RequiredLicence { get; init; }

    /// <summary>Vue de <see cref="People"/> jamais nulle (exclue du JSON signé).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<FleetPerson> PeopleList => People ?? [];

    public FleetPerson? Person(string? sid) => sid is null ? null : PeopleList.FirstOrDefault(p => p.Sid == sid);

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Json.Options);
    public static FleetRecord FromJson(byte[] json) =>
        JsonSerializer.Deserialize<FleetRecord>(json, Json.Options) ?? throw new InvalidDataException(T("Réglages du parc vides.", "Empty fleet settings."));
    public byte[] SignedBytes() => Primitives.Concat("ALGS-parc-v1"u8.ToArray(), (this with { Signature = [] }).ToJson());
    public byte[] Hash() => Primitives.Sha256(ToJson());

    /// <summary>Comptes marqués « compte partagé » par une exception.</summary>
    public IEnumerable<string> SharedAccounts() =>
        Exceptions.Where(e => e.Settings.SharedAccount == true).SelectMany(e => e.Sids)
            .Concat(PeopleList.Where(p => p.Settings.SharedAccount == true).Select(p => p.Sid))
            .Where(sid => For(sid).SharedAccount == true).Distinct();

    public FleetInstaller? Installer(string sid) => Installers.FirstOrDefault(i => i.Sid == sid);

    /// <summary>Réglages qui s'appliquent à cette personne : ceux du parc, puis ses exceptions dans l'ordre, puis les siens.</summary>
    public FleetSettings For(string? sid)
    {
        var s = Exceptions.Where(e => sid is not null && e.Sids.Contains(sid)).Aggregate(Settings, (s, e) => s.With(e.Settings));
        return Person(sid) is { } p ? s.With(p.Settings) : s;
    }
}

public static class FleetRules
{
    public const int CurrentFormat = 1;
    public static readonly int[] OfflineDayChoices = [7, 14, 30];

    /// <summary>
    /// Réglages d'un parc neuf (0.46.0) : protection post-quantique activée d'emblée (décision du 12/12). L'installateur peut
    /// toujours la couper (« Non ») ou la rendre libre dans « Gérer le parc… ». Les parcs créés avant gardent leurs réglages :
    /// leur installateur est invité à l'activer (<see cref="PostQuantumUndecided"/>).
    /// </summary>
    public static readonly FleetSettings NewFleetSettings = new() { PostQuantum = true };

    public static FleetRecord Create(SigningKey key, string sid, string name) =>
        Sign(new FleetRecord(CurrentFormat, 1, [new FleetInstaller(sid, name, key.PublicKey)], NewFleetSettings, [],
            "Création des réglages du parc : " + NewFleetSettings.DescribeIn(false), null, DateTimeOffset.UtcNow, sid, []), sid, key);

    /// <summary>
    /// Poste qui ne suit aucun parc (0.47.0, décision du 12/12) : la protection post-quantique y est activée par défaut,
    /// sauf si la personne l'a coupée dans ses réglages (<paramref name="postQuantumOff"/>) ou qu'un responsable de service
    /// en a décidé autrement.
    /// </summary>
    public static FleetSettings WithoutFleet(FleetSettings fromServices, bool postQuantumOff) =>
        fromServices.PostQuantum is null ? fromServices with { PostQuantum = !postQuantumOff } : fromServices;

    /// <summary>
    /// Parc dont l'installateur n'a encore rien décidé pour la protection post-quantique (ni « Oui » ni « Non » dans les
    /// réglages communs) : parc créé avant 0.46.0, à qui l'agent de l'installateur propose de l'activer.
    /// </summary>
    public static bool PostQuantumUndecided(FleetRecord r) => r.MergedInto is null && r.Settings.PostQuantum is null;

    /// <summary>Activation rapide de la protection post-quantique pour tout le parc (les autres réglages sont gardés).</summary>
    public static FleetRecord EnablePostQuantum(FleetRecord current, SigningKey key, string sid) =>
        SetSettings(current, current.Settings with { PostQuantum = true }, key, sid);

    /// <summary>Version suivante, signée par un installateur de la version courante.</summary>
    public static FleetRecord Next(FleetRecord current, string change, SigningKey key, string sid, Func<FleetRecord, FleetRecord> edit)
    {
        var me = current.Installer(sid) ?? throw new UnauthorizedAccessException(T("Vous n'êtes pas installateur de ce parc.", "You are not an installer of this fleet."));
        if (!me.SigningKey.AsSpan().SequenceEqual(key.PublicKey)) throw new UnauthorizedAccessException(T("Votre clé de signature n'est pas celle notée pour vous dans les réglages du parc.", "Your signing key is not the one recorded for you in the fleet settings."));
        var next = edit(current) with
        {
            Format = CurrentFormat, Sequence = current.Sequence + 1, PreviousHash = current.Hash(), Timestamp = DateTimeOffset.UtcNow, Change = change,
        };
        CheckShape(next);
        return Sign(next, sid, key);
    }

    public static FleetRecord SetSettings(FleetRecord current, FleetSettings settings, SigningKey key, string sid) =>
        Next(current, "Réglages du parc : " + settings.DescribeIn(false), key, sid, c => c with { Settings = settings });

    public static FleetRecord SetException(FleetRecord current, string label, IReadOnlyList<string> sids, FleetSettings settings, SigningKey key, string sid)
    {
        if (string.IsNullOrWhiteSpace(label)) throw new ArgumentException(T("Nom de l'exception vide.", "Empty exception name."));
        var others = current.Exceptions.Where(e => !string.Equals(e.Label, label.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (sids.Count > 0) others.Add(new FleetException(label.Trim(), sids.Distinct().ToList(), settings));
        return Next(current, sids.Count == 0 ? $"Exception « {label} » retirée" : $"Exception « {label} » : {settings.DescribeIn(false)}", key, sid,
            c => c with { Exceptions = others });
    }

    /// <summary>Réglages individuels d'une personne ; des réglages vides les retirent.</summary>
    public static FleetRecord SetPerson(FleetRecord current, string person, string name, FleetSettings settings, SigningKey key, string sid)
    {
        if (string.IsNullOrWhiteSpace(person)) throw new ArgumentException(T("Personne non indiquée.", "No person given."));
        var others = current.PeopleList.Where(p => p.Sid != person).ToList();
        if (!settings.IsEmpty) others.Add(new FleetPerson(person, settings));
        return Next(current, settings.IsEmpty ? $"Réglages individuels retirés : {name}" : $"Réglages individuels de {name} : {settings.DescribeIn(false)}", key, sid,
            c => c with { People = others.Count == 0 ? null : others });
    }

    /// <summary>Exige une licence de ce titulaire sur les postes du parc ; null ou vide : plus rien n'est exigé.</summary>
    public static FleetRecord SetRequiredLicence(FleetRecord current, string? licensee, SigningKey key, string sid)
    {
        var name = string.IsNullOrWhiteSpace(licensee) ? null : licensee.Trim();
        return Next(current, name is null ? "Licence plus exigée" : $"Licence exigée : {name}", key, sid, c => c with { RequiredLicence = name });
    }

    public static FleetRecord AddInstaller(FleetRecord current, FleetInstaller installer, SigningKey key, string sid)
    {
        if (current.Installer(installer.Sid) is not null) throw new InvalidOperationException(T($"{installer.Name} est déjà installateur.", $"{installer.Name} is already an installer."));
        return Next(current, $"Installateur ajouté : {installer.Name}", key, sid, c => c with { Installers = c.Installers.Append(installer).ToList() });
    }

    /// <summary>
    /// Installateur trouvé dans l'annuaire, après vérification de l'empreinte lue de vive voix par la personne
    /// (32 caractères au moins, revue du 12/12 F3 : un installateur engage tout le parc).
    /// </summary>
    public static FleetInstaller InstallerFromStore(IdentityStore store, string sid, string name, string spokenFingerprint)
    {
        var record = store.Find(sid) ?? throw new InvalidOperationException(T("Cette personne n'a pas encore de clé Algosafe : elle doit d'abord ouvrir « Mon empreinte » dans son agent.", "This person has no Algosafe key yet: they must first open \"My fingerprint\" in their agent."));
        if (!FolderAccess.FingerprintMatches(record.PublicKey, spokenFingerprint, FolderAccess.MinTrustedLength))
            throw new InvalidDataException(T($"L'empreinte lue ne correspond pas à la clé de cette personne dans l'annuaire ({FolderAccess.MinTrustedLength} caractères au moins).", $"The fingerprint read does not match this person's key in the directory ({FolderAccess.MinTrustedLength} characters at least)."));
        return new FleetInstaller(sid, record.Name ?? name, record.PublicKey);
    }

    /// <summary>
    /// Rattache ce parc à un autre : dernière version, qui garde les réglages actuels (appliqués tant que l'autre parc est
    /// injoignable). <paramref name="spokenFingerprint"/> est l'empreinte donnée par un installateur de l'autre parc
    /// (16 caractères au moins) : elle est vérifiée sur le parc trouvé à cet emplacement, et notée en entier.
    /// </summary>
    public static FleetRecord MergeInto(FleetDirectory current, FleetDirectory target, string spokenFingerprint, SigningKey key, string sid)
    {
        var expected = spokenFingerprint.Replace(" ", "").Replace("-", "").ToUpperInvariant();
        if (expected.Length < 16) throw new ArgumentException(T("Empreinte trop courte : recopiez au moins 16 caractères.", "Fingerprint too short: copy at least 16 characters."));
        if (!target.Fingerprint.StartsWith(expected, StringComparison.Ordinal))
            throw new InvalidDataException(T("Le parc trouvé à cet emplacement ne correspond pas à l'empreinte donnée.", "The fleet found at this location does not match the fingerprint given."));
        if (target.Fingerprint == current.Fingerprint || SamePath(target.Path, current.Path))
            throw new ArgumentException(T("Un parc ne peut pas être rattaché à lui-même.", "A fleet cannot be attached to itself."));
        if (target.Current.MergedInto is not null) throw new InvalidOperationException(T("Ce parc est lui-même rattaché à un autre : rattachez-vous directement au parc final.", "This fleet is itself attached to another one: attach directly to the final fleet."));
        return Next(current.Current, $"Parc rattaché à {target.Path}", key, sid, c => c with { MergedInto = new FleetLink(target.Path, target.Fingerprint) });
    }

    /// <summary>Exceptions d'un parc rattaché, reprises sous un nom distinct (« … (ancien parc) » si le nom existe déjà).</summary>
    public static FleetRecord ImportExceptions(FleetRecord current, FleetRecord merged, SigningKey key, string sid)
    {
        if (merged.Exceptions.Count == 0) throw new InvalidOperationException(T("Le parc rattaché n'a aucune exception à reprendre.", "The attached fleet has no exception to take over."));
        return Next(current, $"{merged.Exceptions.Count} exception(s) reprise(s) d'un parc rattaché", key, sid, c =>
        {
            var list = c.Exceptions.ToList();
            foreach (var e in merged.Exceptions)
            {
                var name = e.Label;
                while (list.Any(x => string.Equals(x.Label, name, StringComparison.OrdinalIgnoreCase))) name += " (ancien parc)";
                list.Add(e with { Label = name });
            }
            return c with { Exceptions = list };
        });
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(System.IO.Path.GetFullPath(a).TrimEnd('\\', '/'), System.IO.Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    public static FleetRecord RemoveInstaller(FleetRecord current, string removed, SigningKey key, string sid)
    {
        var who = current.Installer(removed) ?? throw new ArgumentException(T("Cette personne n'est pas installateur.", "This person is not an installer."));
        // Sans installateur, la chaîne des réglages ne pourrait plus jamais être signée (0.36.5).
        if (current.Installers.Count == 1)
            throw new InvalidOperationException(T("Impossible de retirer le dernier installateur : ajoutez-en d'abord un autre.", "Cannot remove the last installer: add another one first."));
        return Next(current, $"Installateur retiré : {who.Name}", key, sid, c => c with { Installers = c.Installers.Where(i => i.Sid != removed).ToList() });
    }

    private static FleetRecord Sign(FleetRecord r, string sid, SigningKey key)
    {
        var unsigned = r with { SignerSid = sid, Signature = [] };
        return unsigned with { Signature = key.Sign(unsigned.SignedBytes()) };
    }

    public static void VerifyGenesis(FleetRecord first)
    {
        Require(first.Format == CurrentFormat, T("Format des réglages du parc non pris en charge.", "Unsupported fleet settings format."));
        Require(first.Sequence == 1 && first.PreviousHash is null, T("Première version des réglages du parc invalide.", "Invalid first version of the fleet settings."));
        CheckShape(first);
        Require(SignedBy(first, first), T("La première version des réglages du parc doit être signée par un de ses installateurs.", "The first version of the fleet settings must be signed by one of its installers."));
    }

    public static void VerifySuccessor(FleetRecord previous, FleetRecord next)
    {
        Require(previous.MergedInto is null, T("Ce parc a été rattaché à un autre : il n'accepte plus de nouvelle version.", "This fleet was attached to another one: it no longer accepts new versions."));
        Require(next.Format == CurrentFormat, T("Format des réglages du parc non pris en charge.", "Unsupported fleet settings format."));
        Require(next.Sequence == previous.Sequence + 1, T("Numéro de version inattendu dans les réglages du parc.", "Unexpected version number in the fleet settings."));
        Require(next.PreviousHash is not null && next.PreviousHash.AsSpan().SequenceEqual(previous.Hash()),
            T("La version ne cite pas la précédente : réglages du parc falsifiés ou incomplets.", "The version does not cite the previous one: fleet settings forged or incomplete."));
        CheckShape(next);
        Require(SignedBy(next, previous), T("Réglages du parc signés par quelqu'un qui n'est pas installateur.", "Fleet settings signed by someone who is not an installer."));
    }

    /// <summary>Signature valide d'un installateur de <paramref name="authority"/>.</summary>
    private static bool SignedBy(FleetRecord r, FleetRecord authority) =>
        authority.Installer(r.SignerSid) is { } i && SigningPublicKey.Verify(i.SigningKey, r.SignedBytes(), r.Signature);

    private static void CheckShape(FleetRecord r)
    {
        Require(r.Installers.Count > 0, "Il faut au moins un installateur.");
        Require(r.MergedInto is null || (r.MergedInto.Fingerprint.Length == 64 && r.MergedInto.Fingerprint.All(char.IsAsciiHexDigitUpper)),
            T("Rattachement : empreinte complète attendue.", "Attachment: full fingerprint expected."));
        Require(r.Installers.Select(i => i.Sid).Distinct().Count() == r.Installers.Count, "Installateur en double.");
        Require(r.Exceptions.Select(e => e.Label.ToUpperInvariant()).Distinct().Count() == r.Exceptions.Count, "Exception en double.");
        Require(r.RequiredLicence is null || (r.RequiredLicence.Length is > 0 and <= 120 && r.RequiredLicence == r.RequiredLicence.Trim()),
            T("Licence exigée : nom du titulaire invalide.", "Required licence: invalid licensee name."));
        Require(r.People is null || r.People.Count > 0, T("Liste de réglages individuels vide.", "Empty list of individual settings."));
        Require(r.PeopleList.Select(p => p.Sid).Distinct().Count() == r.PeopleList.Count, T("Réglages individuels en double.", "Duplicate individual settings."));
        Require(r.PeopleList.All(p => !string.IsNullOrWhiteSpace(p.Sid) && !p.Settings.IsEmpty), T("Réglages individuels invalides.", "Invalid individual settings."));
        foreach (var s in r.Exceptions.Select(e => e.Settings).Concat(r.PeopleList.Select(p => p.Settings)).Prepend(r.Settings))
            Require(s.MaxOfflineDays is null || OfflineDayChoices.Contains(s.MaxOfflineDays.Value), T("Durée hors ligne maximale : 7, 14 ou 30 jours.", "Maximum offline duration: 7, 14 or 30 days."));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}

/// <summary>
/// Les réglages du parc sur le partage : toutes les versions, vérifiées depuis la première. Contrairement à la liste des
/// services, ils ne sont jamais épinglés à la première ouverture : un installateur peut faire installer un programme,
/// donc le poste ne les suit que si leur empreinte a été épinglée explicitement (installation, « Réglages… », ou création).
/// </summary>
public sealed class FleetDirectory
{
    public const string DefaultName = ".algosafe-parc";
    private readonly List<FleetRecord> _versions;

    private FleetDirectory(string path, List<FleetRecord> versions) { Path = path; _versions = versions; }

    public string Path { get; }
    public IReadOnlyList<FleetRecord> Versions => _versions;
    public FleetRecord Current => _versions[^1];
    public string Fingerprint => Convert.ToHexString(_versions[0].Hash());

    public static bool Exists(string path) => File.Exists(System.IO.Path.Combine(path, FileName(1)));

    public static FleetDirectory Create(string path, FleetRecord genesis, PinStore pins)
    {
        FleetRules.VerifyGenesis(genesis);
        if (Exists(path)) throw new InvalidOperationException(T("Des réglages du parc existent déjà à cet emplacement.", "Fleet settings already exist at this location."));
        Directory.CreateDirectory(path);
        Write(path, genesis);
        pins.SetNamed(PinName(path), genesis.Hash());
        return new FleetDirectory(path, [genesis]);
    }

    public static FleetDirectory Load(string path)
    {
        if (!Exists(path)) throw new DirectoryNotFoundException(T("Pas de réglages du parc à cet emplacement : ", "No fleet settings at this location: ") + path);
        var files = Directory.GetFiles(path, "??????.json").Order(StringComparer.Ordinal).ToList();
        var versions = new List<FleetRecord>();
        for (int i = 0; i < files.Count; i++)
        {
            if (System.IO.Path.GetFileName(files[i]) != FileName(i + 1)) throw new InvalidDataException(T($"Version {i + 1} manquante dans les réglages du parc.", $"Version {i + 1} missing from the fleet settings."));
            var r = FleetRecord.FromJson(Files.ShareLimits.ReadAllBytes(files[i], Files.ShareLimits.ChainEntry));
            if (i == 0) FleetRules.VerifyGenesis(r); else FleetRules.VerifySuccessor(versions[^1], r);
            versions.Add(r);
        }
        return new FleetDirectory(path, versions);
    }

    /// <summary>Réglages épinglés sur ce poste, ou null s'ils n'existent pas ou ne sont pas épinglés (erreur s'ils diffèrent de l'épingle).</summary>
    public static FleetDirectory? LoadPinned(string path, PinStore pins)
    {
        AdoptMoved(path, pins);
        var pinned = pins.GetNamed(PinName(path));
        if (pinned is null || !Exists(path)) return null;
        var d = Load(path);
        if (!d.Versions[0].Hash().AsSpan().SequenceEqual(pinned))
            throw new InvalidDataException(T("Les réglages du parc ne correspondent pas à ceux épinglés sur ce poste.", "The fleet settings do not match the ones pinned on this PC."));
        // Réglages raccourcis sur le partage (dernières versions supprimées) : un installateur retiré reviendrait.
        // Complétés d'abord avec les copies du poste si le partage a été restauré depuis une sauvegarde plus ancienne.
        return ChainCopies.LoadRepairing(pins, PinName(path), path, d, () =>
        {
            var again = Load(path);
            if (!again.Versions[0].Hash().AsSpan().SequenceEqual(pinned)) throw new InvalidDataException(T("Les réglages du parc ne correspondent pas à ceux épinglés sur ce poste.", "The fleet settings do not match the ones pinned on this PC."));
            return again;
        }, x => x.Versions.Select(v => v.Hash()).ToList());
    }

    /// <summary>Épingle les réglages avec l'empreinte donnée par l'installateur (16 caractères au moins).</summary>
    public static FleetDirectory PinExplicit(string path, PinStore pins, string fingerprint)
    {
        var expected = fingerprint.Replace(" ", "").Replace("-", "").ToUpperInvariant();
        if (expected.Length < 16) throw new ArgumentException(T("Empreinte trop courte : recopiez au moins 16 caractères.", "Fingerprint too short: copy at least 16 characters."));
        var d = Load(path);
        if (!d.Fingerprint.StartsWith(expected, StringComparison.Ordinal))
            throw new InvalidDataException(T("Ces réglages du parc ne correspondent pas à l'empreinte donnée : ils ne sont pas épinglés.", "These fleet settings do not match the fingerprint given: they are not pinned."));
        if (pins.GetNamed(PinName(path)) is { } already && !already.AsSpan().SequenceEqual(d.Versions[0].Hash()))
            throw new InvalidDataException(T("D'autres réglages du parc sont déjà épinglés sur ce poste pour cet emplacement.", "Other fleet settings are already pinned on this PC for this location."));
        pins.SetNamed(PinName(path), d.Versions[0].Hash());
        return d;
    }

    /// <summary>
    /// Épingle à l'installation d'un poste (0.41.0) : vérifie les réglages s'ils sont joignables (comme <see cref="PinExplicit"/>),
    /// sinon épingle l'empreinte complète donnée par le programme d'installation, sans rien lire. Renvoie null dans ce second
    /// cas : les réglages seront vérifiés contre cette empreinte à leur première lecture, et appliqués à ce moment-là.
    /// </summary>
    public static FleetDirectory? PinAtInstall(string path, PinStore pins, string fingerprint)
    {
        if (InstallPin.Reachable(() => Exists(path)))
        {
            try { return PinExplicit(path, pins, fingerprint); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // partage tombé pendant la lecture
        }
        InstallPin.PinUnread(pins, PinName(path), path, fingerprint, T("les réglages du parc", "the fleet settings"));
        return null;
    }

    /// <summary>
    /// Suit les rattachements : un parc épinglé rattaché à un autre fait épingler l'autre (empreinte complète signée par un
    /// installateur du premier), et ainsi de suite. Parc cible injoignable ou invalide : on reste sur le dernier parc
    /// lisible, dont les réglages continuent de s'appliquer.
    /// </summary>
    public FleetDirectory FollowMerges(PinStore pins, Action<string>? log = null)
    {
        var d = FollowMoves(pins, log);
        for (int hops = 0; hops < 5 && d.Current.MergedInto is { } m; hops++)
        {
            try
            {
                var target = Load(m.Path);
                if (target.Fingerprint != m.Fingerprint) { log?.Invoke($"Parc cible {m.Path} différent de l'empreinte du rattachement : ignoré."); return d; }
                if (pins.GetNamed(PinName(m.Path)) is { } already && !already.AsSpan().SequenceEqual(target.Versions[0].Hash()))
                { log?.Invoke($"Un autre parc est déjà épinglé à {m.Path} : rattachement ignoré."); return d; }
                pins.SetNamed(PinName(m.Path), target.Versions[0].Hash());
                d = target.FollowMoves(pins, log);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                log?.Invoke($"Parc cible {m.Path} injoignable ou invalide ({e.Message}) : réglages du parc rattaché gardés.");
                return d;
            }
        }
        return d;
    }

    /// <summary>
    /// Suit les renvois signés laissés par « Déplacer l'annuaire et le parc… » (0.54.0, <see cref="FleetMove"/>) : même parc,
    /// ailleurs. Renvoi refusé, ou nouvel emplacement injoignable, différent ou en retard : on reste au dernier endroit valable.
    /// </summary>
    public FleetDirectory FollowMoves(PinStore pins, Action<string>? log = null)
    {
        var d = this;
        for (int hops = 0; hops < 5; hops++)
        {
            try
            {
                if (FleetMove.Target(d) is not { } parent) return d;
                var path = System.IO.Path.Combine(parent, DefaultName);
                if (!Exists(path)) { log?.Invoke($"Nouvel emplacement du parc injoignable ({parent}) : ancien emplacement gardé."); return d; }
                // Même première version exigée avant toute épingle, et jamais moins de versions qu'à l'ancien endroit.
                var target = Load(path);
                if (target.Fingerprint != d.Fingerprint || target.Versions.Count < d.Versions.Count)
                { log?.Invoke($"Nouvel emplacement du parc ({parent}) : réglages différents ou incomplets, ancien emplacement gardé."); return d; }
                if (LoadPinned(path, pins) is not { } pinned) return d;
                d = pinned;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException)
            {
                log?.Invoke($"Nouvel emplacement du parc pas suivi : {e.Message}");
                return d;
            }
        }
        return d;
    }

    public static bool IsPinned(string path, PinStore pins) => pins.GetNamed(PinName(path)) is not null || AdoptMoved(path, pins);

    /// <summary>
    /// Réglages trouvés à un emplacement inconnu de ce poste, mais dont la première version est celle de réglages déjà épinglés
    /// ici : ce sont les mêmes, déplacés ou remis ailleurs (0.20.0). Épinglés à ce nouvel emplacement, avec la mémoire de l'ancien.
    /// Des réglages différents ne sont jamais adoptés (ils exigent toujours l'empreinte de l'installateur).
    /// </summary>
    public static bool AdoptMoved(string path, PinStore pins)
    {
        try
        {
            if (!Exists(path)) return false;
            var name = PinName(path);
            return pins.GetNamed(name) is not null || ChainCopies.Adopt(pins, "parc-", name, Load(path).Versions[0].Hash());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
                                       or System.Security.Cryptography.CryptographicException or FormatException or ArgumentException) { return false; }
    }

    /// <summary>Copie des réglages du parc gardée par ce poste (voir <see cref="SavedCopies"/>).</summary>
    public sealed record SavedFleet(ChainCopies.Saved Chain, FleetRecord Latest);

    /// <summary>Réglages du parc dont ce poste garde une copie complète (pour les remettre s'ils ont été supprimés du partage).</summary>
    public static IReadOnlyList<SavedFleet> SavedCopies(PinStore pins)
    {
        var list = new List<SavedFleet>();
        foreach (var c in ChainCopies.SavedChains(pins, "parc-"))
        {
            try { list.Add(new SavedFleet(c, FleetRecord.FromJson(c.Last))); }
            catch (Exception e) when (e is InvalidDataException or JsonException) { }
        }
        return list;
    }

    /// <summary>
    /// Remet sur le partage, à <paramref name="path"/>, des réglages du parc disparus, depuis la copie de ce poste : toutes leurs
    /// versions, revérifiées. Empreinte et installateurs inchangés ; les postes qui les suivaient les reconnaissent.
    /// </summary>
    public static FleetDirectory RestoreFromCopies(PinStore pins, SavedFleet saved, string path)
    {
        if (Exists(path)) throw new InvalidOperationException(T("Des réglages du parc existent déjà à cet emplacement.", "Fleet settings already exist at this location."));
        ChainCopies.RestoreChain(pins, saved.Chain, path, PinName(path), () =>
        {
            if (!Load(path).Versions[0].Hash().AsSpan().SequenceEqual(saved.Chain.Genesis))
                throw new InvalidDataException(T("Copie des réglages du parc incohérente.", "Inconsistent copy of the fleet settings."));
        });
        return LoadPinned(path, pins)!;
    }

    public static string PinName(string path) =>
        "parc-" + Convert.ToHexString(Primitives.Sha256(System.Text.Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(path).TrimEnd('\\', '/').ToUpperInvariant())))[..16];

    public void Append(FleetRecord next)
    {
        FleetMove.RequireNotMoved(Path);
        FleetRules.VerifySuccessor(Current, next);
        Write(Path, next);
        _versions.Add(next);
    }

    private static string FileName(long sequence) => $"{sequence:D6}.json";

    private static void Write(string path, FleetRecord r)
    {
        using var fs = new FileStream(System.IO.Path.Combine(path, FileName(r.Sequence)), FileMode.CreateNew, FileAccess.Write);
        fs.Write(r.ToJson());
    }
}

/// <summary>
/// Réglages du parc qui s'appliquent à cette personne sur ce poste, gardés dans %LOCALAPPDATA%\Algosafe\parc.json par
/// l'agent : ils restent appliqués sans partage, et l'outil en ligne de commande les respecte aussi.
/// </summary>
public static class FleetCache
{
    public static string DefaultFile => System.IO.Path.Combine(LocalData.Root, "parc.json");

    public static FleetSettings Read(string? path = null)
    {
        try
        {
            path ??= DefaultFile;
            return File.Exists(path) ? JsonSerializer.Deserialize<FleetSettings>(File.ReadAllText(path), Json.Options) ?? FleetSettings.None : FleetSettings.None;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return FleetSettings.None; }
    }

    public static void Write(FleetSettings settings, string? path = null)
    {
        path ??= DefaultFile;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Json.Options));
        File.Move(tmp, path, overwrite: true);
    }
}
