using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Text;
using System.Security.Cryptography;
using System.Text.Json;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Sync;

/// <summary>Un fichier tel que le voit l'utilisateur dans la vue en clair (Explorateur).</summary>
/// <param name="Name">Chemin relatif au dossier, séparé par « / ».</param>
/// <param name="FileId">Identifiant porté par l'espace réservé, null pour un fichier créé par l'utilisateur.</param>
/// <param name="IsHydrated">Contenu présent sur le disque (sinon simple espace réservé).</param>
/// <param name="InUse">Fichier ouvert par une application.</param>
/// <param name="Pinned">« Toujours conserver sur cet appareil » demandé dans l'Explorateur.</param>
/// <param name="Marks">Attributs « lecture seule », « caché », « système ».</param>
public sealed record LocalFile(string Name, Guid? FileId, bool IsHydrated, DateTimeOffset LastWrite, long Length, bool InUse, bool Pinned = false,
    FileMarks Marks = FileMarks.None)
{
    public string Leaf => FolderPaths.Leaf(Name);
}

/// <summary>Un sous-dossier de la vue en clair.</summary>
/// <param name="DirId">Identifiant porté par le dossier, null pour un dossier créé par l'utilisateur.</param>
public sealed record LocalDirectory(string Path, Guid? DirId);

/// <summary>
/// Vue en clair d'un dossier : sous Windows, une racine Cloud Files (fichiers à la demande) ;
/// dans les tests, une vue en mémoire. Tous les chemins sont relatifs à la racine, séparés par « / ».
/// </summary>
public interface ILocalView
{
    /// <summary>Tous les fichiers, sous-dossiers compris.</summary>
    IReadOnlyList<LocalFile> Enumerate();
    /// <summary>Tous les sous-dossiers, parents avant enfants.</summary>
    IReadOnlyList<LocalDirectory> EnumerateDirectories();
    /// <summary>Crée un espace réservé (nom, taille, date) sans contenu, à l'emplacement <c>entry.Name</c>.</summary>
    void CreatePlaceholder(RemoteEntry entry);
    /// <summary>Remplace le fichier <paramref name="localName"/> par l'espace réservé d'une nouvelle version.</summary>
    void ReplacePlaceholder(string localName, RemoteEntry entry);
    void Remove(string name);
    /// <summary>Renomme ou déplace un fichier de la vue (son nouveau dossier existe).</summary>
    void Move(string from, string to);
    /// <summary>Libère le contenu local (le fichier redevient un simple espace réservé).</summary>
    void Dehydrate(string name);
    /// <summary>Fait venir le contenu (dossier disponible hors ligne).</summary>
    void Hydrate(string name);
    Stream OpenRead(string name);
    /// <summary>Transforme un fichier créé par l'utilisateur en espace réservé synchronisé.</summary>
    void MarkInSync(string name, RemoteEntry entry);
    /// <summary>Pose ces attributs sur un fichier déjà synchronisé, qui le reste.</summary>
    void SetMarks(string name, RemoteEntry entry, FileMarks marks);
    /// <summary>Crée le sous-dossier <c>dir.Path</c> (son parent existe), ou adopte un dossier ordinaire déjà là.</summary>
    void CreateDirectory(RemoteDirectory dir);
    /// <summary>Associe un dossier créé par l'utilisateur à son sous-dossier du partage.</summary>
    void MarkDirectoryInSync(string path, RemoteDirectory dir);
    void MoveDirectory(string from, string to);
    /// <summary>Supprime un sous-dossier et tout son contenu.</summary>
    void RemoveDirectory(string path);
    /// <summary>
    /// Copie le contenu (présent sur le poste) de <paramref name="name"/> dans un nouveau fichier ordinaire
    /// <paramref name="copyName"/>, qui n'existe pas encore : ce n'est pas un espace réservé.
    /// </summary>
    void CopyToPlain(string name, string copyName);
    /// <summary>État actuel d'un fichier (null s'il n'existe plus) : relu juste avant de l'effacer ou de le remplacer.</summary>
    LocalFile? Refresh(string name);
    /// <summary>
    /// Sous-dossiers dont l'état ou le contenu n'a pas pu être lu aux derniers <see cref="Enumerate"/> et
    /// <see cref="EnumerateDirectories"/> (accès refusé, antivirus…), « » pour la racine : ce qui semble y manquer n'est pas supprimé.
    /// </summary>
    IReadOnlyCollection<string> Unreadable { get; }
}

/// <summary>Ce que le moteur sait d'un fichier synchronisé.</summary>
public sealed class SyncItem
{
    public Guid FileId { get; set; }
    /// <summary>Chemin de la version sur laquelle se base la vue locale.</summary>
    public string Name { get; set; } = "";
    /// <summary>Version du partage sur laquelle se base la vue locale.</summary>
    public string BaseTag { get; set; } = "";
    /// <summary>Empreinte du contenu en clair au moment du téléchargement ou de l'envoi (null si non présent).</summary>
    public string? LocalHash { get; set; }
    public DateTimeOffset? HydratedAt { get; set; }
    public DateTimeOffset? LastSeenInUse { get; set; }
    /// <summary>Version adoptée par rechiffrement : étiquette du dernier enregistrement réel de ce contenu.</summary>
    public string? ContentTag { get; set; }
    /// <summary>Plus grand numéro de version accepté (null : fichier sans numéro) ; une version plus ancienne est refusée.</summary>
    public long? Revision { get; set; }
    /// <summary>Attributs du fichier sur ce poste au dernier passage (null : pas encore regardés) : s'ils changent, c'est la personne.</summary>
    public FileMarks? Marks { get; set; }

    /// <summary>Retient le numéro d'une version acceptée (jamais en baisse).</summary>
    public void Saw(RemoteEntry e)
    {
        if (e.Revision is { } r && r > (Revision ?? 0)) Revision = r;
    }
}

/// <summary>Ce que le moteur sait d'un sous-dossier synchronisé.</summary>
public sealed class SyncDirectory
{
    public Guid DirId { get; set; }
    public string Path { get; set; } = "";
    /// <summary>Version du nom chiffré sur le partage.</summary>
    public string BaseTag { get; set; } = "";
}

/// <summary>État de synchronisation d'un dossier, conservé sur le poste.</summary>
public sealed class SyncState
{
    public Dictionary<Guid, SyncItem> Items { get; set; } = [];
    public Dictionary<Guid, SyncDirectory> Directories { get; set; } = [];
    /// <summary>Dernier passage réussi avec le partage (sert au délai hors ligne).</summary>
    public DateTimeOffset? LastOnline { get; set; }

    /// <summary>
    /// Comment l'état a été lu : null s'il était intact (ou absent), sinon ce qui s'est passé (copie de secours reprise, ou
    /// état reconstruit à partir du poste et du partage). Pas enregistré.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Recovered { get; private set; }

    /// <summary>
    /// Lit l'état. S'il est abîmé (coupure de courant pendant l'enregistrement), la copie de secours du précédent
    /// enregistrement est reprise ; sans elle, un état vide est rendu : le moteur reconnaît alors les fichiers du poste
    /// sans rien perdre (voir <see cref="SyncEngine"/>, fichiers à adopter).
    /// </summary>
    public static SyncState Load(string path)
    {
        // Fichier absent : on repart de zéro, même si une copie de secours traîne. Les fichiers du poste sont alors repris un
        // à un ; un ancien état ferait au contraire passer pour supprimés ceux qui ne sont pas (encore) sur ce poste.
        if (!File.Exists(path)) return new();
        if (TryRead(path, out var state)) return state;
        if (File.Exists(path + ".bak") && TryRead(path + ".bak", out var backup))
        {
            backup.Recovered = "état de synchronisation abîmé : copie de secours reprise";
            return backup;
        }
        return new() { Recovered = "état de synchronisation abîmé et sans copie de secours : reconstruit à partir du poste et du partage" };
    }

    private static bool TryRead(string path, out SyncState state)
    {
        state = new();
        try
        {
            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text) || text.Contains('\0')) return false;
            state = JsonSerializer.Deserialize<SyncState>(text, Json.Options) ?? new();
            return true;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Oublie les éléments absents de la copie locale <paramref name="localRoot"/> (0.37.0). Après un renommage de la
    /// copie locale, Windows a retiré les espaces réservés non déchiffrés avec la déclaration de l'ancienne racine : sans
    /// cela, le moteur les prendrait pour supprimés par l'utilisateur et les mettrait dans la corbeille du partage. Oubliés,
    /// ils sont simplement recréés depuis le partage. Renvoie le nombre d'éléments oubliés.
    /// </summary>
    public int ForgetMissing(string localRoot)
    {
        string Full(string rel) => Path.Combine(localRoot, rel.Replace('/', Path.DirectorySeparatorChar));
        int n = 0;
        foreach (var (id, item) in Items.ToList())
            if (!File.Exists(Full(item.Name))) { Items.Remove(id); n++; }
        foreach (var (id, dir) in Directories.ToList())
            if (!Directory.Exists(Full(dir.Path))) { Directories.Remove(id); n++; }
        return n;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        // Écrit jusqu'au disque avant de remplacer : une coupure de courant ne laisse jamais un état vide ou tronqué.
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(f, this, Json.Options);
            f.Flush(flushToDisk: true);
        }
        // L'enregistrement précédent devient la copie de secours (lue si le fichier principal est illisible).
        if (File.Exists(path))
        {
            try { File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }
        }
        File.Move(tmp, path, overwrite: true);
    }
}

public enum SyncActionKind { Downloaded, PlaceholderCreated, PlaceholderUpdated, Uploaded, Moved, DeletedRemote, DeletedLocal, Conflict, Purged, Skipped, Error }

public sealed record SyncAction(SyncActionKind Kind, string Name, string? Detail = null);

/// <summary>
/// Moteur de synchronisation à trois voies entre un dossier chiffré du partage et sa vue en clair.
/// Règles (conception du 24-26/11) :
/// <list type="bullet">
/// <item>en ligne par défaut : le contenu n'est déchiffré qu'à l'ouverture, puis effacé après <see cref="PurgeDelay"/> ;
///   un dossier « disponible hors ligne », ou un fichier « toujours conservé », reste déchiffré sur le poste ;</item>
/// <item>modification des deux côtés : la version du partage reste sous son nom, la version locale est
///   envoyée en copie « (conflit &lt;utilisateur&gt; &lt;date&gt;) » ; rien n'est perdu ;</item>
/// <item>un fichier ouvert n'est ni envoyé ni remplacé : il est traité au passage suivant ;</item>
/// <item>sous-dossiers : renommés, déplacés ou supprimés d'un côté, de même de l'autre ; si les deux côtés ont
///   déplacé le même sous-dossier, la version du partage l'emporte.</item>
/// </list>
/// </summary>
public sealed class SyncEngine(SecureFolder folder, ILocalView local, SyncState state, string userLabel,
    TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    /// <summary>Ouvertures survenues pendant un passage, appliquées à l'état au passage suivant.</summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<(Guid Id, RemoteEntry Entry, string Hash, DateTimeOffset At)> _hydrated = new();

    public TimeSpan PurgeDelay { get; init; } = TimeSpan.FromHours(1);
    /// <summary>Dossier disponible hors ligne : tous les fichiers restent déchiffrés sur le poste (sauf en mode parano).</summary>
    public bool KeepOffline { get; set; }

    /// <summary>
    /// Avancement du téléchargement « disponible hors ligne » d'un passage (demande de Roddy, 18/12 : cocher la case
    /// lançait un long téléchargement sans rien montrer). Compté en octets : fichiers du partage dont ce poste n'a pas
    /// encore le contenu. Null : rien n'est compté.
    /// </summary>
    public IProgress<WorkProgress>? OfflineProgress { get; set; }

    /// <summary>Arrêt demandé : les fichiers pas encore téléchargés pour le hors ligne restent des espaces réservés.</summary>
    public CancellationToken OfflineCancel { get; set; }

    private readonly SyncActivityTracker _activity = new();

    /// <summary>Où en est la synchronisation (lisible à tout moment, sans attendre la fin d'un passage).</summary>
    public SyncActivity Activity => _activity.Current;

    private ProgressCounter? _offlineCounter;
    private int _offlineItem, _offlineItems;
    /// <summary>
    /// Mode parano (facultatif, par dossier) : aucune copie en clair n'est gardée sur le poste. Un fichier n'est déchiffré
    /// qu'à l'ouverture et effacé <see cref="ParanoidPurgeDelay"/> après sa fermeture, même « disponible hors ligne » ou
    /// « toujours conservé » ; la disponibilité hors ligne passe par une copie chiffrée (<see cref="EncryptedMirror"/>).
    /// </summary>
    public bool Paranoid { get; set; }
    public static readonly TimeSpan ParanoidPurgeDelay = TimeSpan.FromMinutes(2);
    private bool KeepPlain(LocalFile lf) => !Paranoid && (KeepOffline || lf.Pinned);
    private TimeSpan EffectivePurgeDelay => Paranoid && PurgeDelay > ParanoidPurgeDelay ? ParanoidPurgeDelay : PurgeDelay;
    /// <summary>Durée maximale sans joindre le partage avant d'effacer les copies hors ligne.</summary>
    public static readonly TimeSpan OfflineLimit = TimeSpan.FromDays(7);
    public SyncState State => state;

    // Ouverture d'un fichier : une version que ce poste connaît reste lisible même si son auteur a perdu l'accès depuis
    // (voir SecureFolder.CheckAuthorStillAllowed). L'agent peut avoir fixé la sienne avant.
    private readonly bool _knownVersionsWired = WireKnownVersions(folder, state);

    private static bool WireKnownVersions(SecureFolder folder, SyncState state)
    {
        folder.IsKnownVersion ??= (id, tag) =>
            (state.Items.TryGetValue(id, out var item) && (item.BaseTag == tag || item.ContentTag == tag))
            || (state.Directories.TryGetValue(id, out var dir) && dir.BaseTag == tag);
        return true;
    }

    /// <summary>
    /// Garde-fou : des éléments qui disparaissent du partage sans passer par la corbeille d'Algosafe (suppression directe
    /// dans l'Explorateur du serveur, droits NTFS modifiés, rançongiciel) ne sont pas effacés du poste s'ils sont nombreux.
    /// Ils restent en attente jusqu'à <see cref="ConfirmMassDeletion"/>.
    /// </summary>
    public int HeldDeletions { get; private set; }
    /// <summary>L'utilisateur a confirmé : le prochain passage applique les suppressions retenues, puis l'option retombe.</summary>
    public bool ConfirmMassDeletion { get; set; }
    public const int MassDeletionMin = 3, MassDeletionAlways = 10;
    public const string HeldText = "absent du partage sans passer par la corbeille : conservé sur ce poste en attente de confirmation";
    private HashSet<Guid> _held = [];
    /// <summary>Disparus du partage sans passer par la corbeille d'Algosafe (dernier passage), suppression non confirmée.</summary>
    private HashSet<Guid> _outsideTrash = [];
    private HashSet<string> _remoteNames = new(FolderPaths.Comparer);

    /// <summary>
    /// Garde-fou symétrique : beaucoup d'éléments disparus de CE poste d'un coup (suppression par erreur, réinstallation,
    /// dossier local retiré puis remis) ne sont pas supprimés du partage, donc chez tout le monde, sans confirmation.
    /// Ils restent sur le partage en attente de <see cref="ConfirmLocalMassDeletion"/> ou <see cref="RestoreLocalMassDeletion"/>.
    /// </summary>
    public int HeldLocalDeletions { get; private set; }
    /// <summary>L'utilisateur confirme : le prochain passage met les éléments retenus dans la corbeille du partage.</summary>
    public bool ConfirmLocalMassDeletion { get; set; }
    /// <summary>L'utilisateur refuse : le prochain passage remet les éléments retenus sur ce poste, depuis le partage.</summary>
    public bool RestoreLocalMassDeletion { get; set; }
    public const string HeldLocalText = "supprimé sur ce poste : gardé sur le partage en attente de confirmation";
    private HashSet<Guid> _heldLocal = [];

    /// <summary>
    /// Garde-fou rançongiciel : beaucoup de fichiers modifiés sur ce poste en un passage (au moins
    /// <see cref="MassModificationMin"/> et 20 % du dossier, ou <see cref="MassModificationAlways"/>) ne sont pas envoyés
    /// sans confirmation : un rançongiciel qui chiffre les fichiers du poste remplacerait sinon les versions de tout le monde.
    /// </summary>
    public int HeldModifications { get; private set; }
    /// <summary>L'utilisateur confirme : les modifications retenues sont envoyées au prochain passage.</summary>
    public bool ConfirmModifications { get; set; }
    /// <summary>L'utilisateur refuse : les fichiers retenus reprennent la version du partage ; ceux du poste sont mis de côté.</summary>
    public bool RevertModifications { get; set; }
    /// <summary>Où mettre de côté les fichiers du poste remplacés par la version du partage (hors du dossier synchronisé).</summary>
    public string? AsideDirectory { get; set; }
    public const int MassModificationMin = 10, MassModificationAlways = 50;
    public const string HeldModificationText = "modifié sur ce poste en même temps que beaucoup d'autres : pas envoyé avant confirmation";
    private HashSet<Guid> _heldModified = [];
    /// <summary>
    /// Résultat de <see cref="LocallyModified"/> pendant ce passage (le contenu n'est lu qu'une fois), valable tant que le
    /// fichier garde la même date et la même taille : il peut être enregistré pendant un long passage.
    /// </summary>
    private readonly Dictionary<Guid, (bool Modified, Guid? Id, DateTimeOffset LastWrite, long Length)> _modifiedThisPass = [];

    /// <summary>
    /// Attente avant de relire le partage quand un élément y manque sans être dans la corbeille : un autre poste est
    /// peut-être en train de le remplacer (l'ancienne version est rangée, puis la nouvelle prend sa place).
    /// </summary>
    public Action RecheckWait { get; init; } = () => Thread.Sleep(250);

    public const string ChangedDuringPass = "modifié pendant le passage : repris au passage suivant";
    public const string LocalUnreadableText = "dossier illisible pour l'instant sur ce poste : repris au passage suivant";
    private const string SameContentText = "même contenu des deux côtés";
    private const string AdoptedText = "fichier du poste repris (état de synchronisation reconstruit)";
    public const string BusyText = "occupé sur le partage par un autre programme : repris au passage suivant";

    /// <summary>Enregistre l'état sans risquer une modification simultanée par une ouverture de fichier.</summary>
    public void SaveState(string path)
    {
        lock (_gate) state.Save(path);
    }

    private static readonly string[] IgnoredPrefixes = ["~$", ".~", "~WRL"];
    private static readonly string[] IgnoredSuffixes = [".tmp", ".TMP", "~"];
    private static readonly string[] IgnoredNames = ["desktop.ini", "Thumbs.db", ".DS_Store"];

    /// <summary>Fichiers temporaires des applications (Office…) : jamais envoyés. Accepte un chemin.</summary>
    public static bool IsIgnored(string name)
    {
        var leaf = FolderPaths.Leaf(name);
        return IgnoredNames.Contains(leaf, StringComparer.OrdinalIgnoreCase)
            || IgnoredPrefixes.Any(p => leaf.StartsWith(p, StringComparison.Ordinal))
            || IgnoredSuffixes.Any(s => leaf.EndsWith(s, StringComparison.Ordinal));
    }

    /// <summary>
    /// Fournit le contenu en clair d'un fichier à l'ouverture (rappel FETCH_DATA de Cloud Files).
    /// La signature est vérifiée avant de livrer le moindre octet.
    /// </summary>
    /// <remarks>
    /// N'attend jamais la fin d'un passage de synchronisation : un passage peut lui-même lire un fichier local, ce qui
    /// déclenche ce rappel ; l'attendre bloquerait les deux jusqu'à l'abandon de la lecture par Windows (60 s).
    /// </remarks>
    /// <param name="logOpened">Faux quand l'agent lit lui-même le fichier (remise hors ligne) : pas une ouverture à noter.</param>
    public RemoteEntry Hydrate(Guid fileId, Stream output, bool logOpened = true)
    {
        Hook();
        // Téléchargement pour le hors ligne (lecture par l'agent) : la barre avance pendant un gros fichier.
        var counter = logOpened ? null : _offlineCounter;
        Stream counted = logOpened ? output : new ProgressWriteStream(output, n => { counter?.Add(n); _activity.Add(n); }); // laisse output ouvert
        using var hashing = new HashingStream(counted);
        var entry = folder.DecryptTo(fileId, hashing);
        _hydrated.Enqueue((fileId, entry, hashing.Hash(), _clock.GetUtcNow()));
        // Journal d'activité : qui a ouvert quoi (sans effet si le partage refuse l'écriture, par exemple à un lecteur).
        if (logOpened)
            try { folder.LogActivity(ActivityKind.Opened, fileId, entry.Name, at: _clock.GetUtcNow()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (Monitor.TryEnter(_gate))
        {
            try { ApplyHydrated(); } finally { Monitor.Exit(_gate); }
        }
        return entry;
    }

    private void ApplyHydrated()
    {
        while (_hydrated.TryDequeue(out var h))
        {
            var item = Item(h.Id, h.Entry.Name);
            if (item.BaseTag == h.Entry.VersionTag || item.BaseTag == "")
            {
                item.BaseTag = h.Entry.VersionTag;
                item.Saw(h.Entry);
                item.LocalHash = h.Hash;
                item.HydratedAt = h.At;
            }
        }
    }

    /// <summary>Un passage complet de synchronisation. Appelé périodiquement et à chaque changement détecté.</summary>
    public List<SyncAction> Reconcile()
    {
        lock (_gate)
        {
            _activity.Begin();
            int? files = null;
            int waiting = 0;
            try
            {
                var actions = ReconcileCore(out var localFiles);
                (files, waiting) = Tally(actions, localFiles);
                return actions;
            }
            finally { _activity.End(files, waiting); }
        }
    }

    /// <summary>Bilan d'un passage : fichiers du dossier, et ceux qui attendent encore (ouverts, retenus, en erreur).</summary>
    private (int Files, int Waiting) Tally(List<SyncAction> actions, List<LocalFile> localFiles)
    {
        var known = state.Items.Values.Select(i => i.Name).ToHashSet(FolderPaths.Comparer);
        // Fichiers du poste pas encore envoyés : ils comptent aussi dans le dossier.
        var unsent = localFiles.Where(f => f.FileId is null && !known.Contains(f.Name)).Select(f => f.Name).ToHashSet(FolderPaths.Comparer);
        var waiting = actions.Where(a => a.Kind is SyncActionKind.Skipped or SyncActionKind.Error && a.Detail is not (SameContentText or AdoptedText))
            .Select(a => a.Name).Where(n => known.Contains(n) || unsent.Contains(n)).ToHashSet(FolderPaths.Comparer);
        return (known.Count + waiting.Count(unsent.Contains), waiting.Count);
    }

    /// <summary>
    /// Fichiers qui demandent un travail pendant ce passage, pour l'affichage seulement : rien n'est lu ni comparé de plus
    /// (les modifications locales sont celles déjà repérées par <see cref="HoldMassModifications"/>).
    /// </summary>
    private void PlanActivity(Dictionary<Guid, RemoteEntry> remote, List<LocalFile> localFiles)
    {
        var byId = new Dictionary<Guid, LocalFile>();
        var plain = new Dictionary<string, LocalFile>(FolderPaths.Comparer);
        foreach (var f in localFiles)
            if (f.FileId is { } id) byId.TryAdd(id, f); else plain.TryAdd(f.Name, f);
        var ids = new List<Guid>();
        foreach (var item in state.Items.Values)
        {
            if (!byId.TryGetValue(item.FileId, out var lf)) plain.Remove(item.Name, out lf);
            if (lf is { InUse: true } || _heldLocal.Contains(item.FileId) || _heldModified.Contains(item.FileId)) continue;
            remote.TryGetValue(item.FileId, out var r);
            if (r is null && Held(item.FileId, item.Name)) continue;
            bool work = r is null || lf is null || lf.FileId is null || r.VersionTag != item.BaseTag
                || !string.Equals(r.Name, item.Name, StringComparison.Ordinal) || !string.Equals(lf.Name, item.Name, StringComparison.Ordinal)
                || (_modifiedThisPass.TryGetValue(item.FileId, out var m) && m.Modified) || (!lf.IsHydrated && KeepPlain(lf));
            if (work) ids.Add(item.FileId);
        }
        foreach (var r in remote.Values)
            if (!state.Items.ContainsKey(r.FileId)) { ids.Add(r.FileId); plain.Remove(r.Name); }
        _activity.Plan(ids, folder.CanWrite ? plain.Values.Where(f => !f.InUse).Select(f => f.Name) : []);
    }

    private List<SyncAction> ReconcileCore(out List<LocalFile> localFiles)
    {
        Hook();
        _replayed.Clear();
        ApplyHydrated();
        var actions = new List<SyncAction>();
        var errors = new List<string>();
        var now = _clock.GetUtcNow();
        folder.ForgetInterruptedWrites();
        var (remoteDirs, remoteFiles) = folder.Scan(errors);
        if (NewlyMissing(remoteDirs, remoteFiles).Count > 0)
        {
            RecheckWait();
            errors.Clear();
            (remoteDirs, remoteFiles) = folder.Scan(errors);
            // Toujours absent : peut-être un remplacement interrompu par une coupure, à terminer.
            if (NewlyMissing(remoteDirs, remoteFiles) is { Count: > 0 } missing && folder.FinishInterruptedWrites(missing, now) is > 0 and var finished)
            {
                errors.Clear();
                (remoteDirs, remoteFiles) = folder.Scan(errors);
                actions.Add(new(SyncActionKind.Skipped, "", $"{finished} enregistrement(s) interrompu(s) par une coupure, terminé(s)"));
            }
        }
        state.LastOnline = now;
        HoldSuspiciousDeletions(remoteDirs, remoteFiles, actions);
        HoldSuspiciousLocalDeletions(remoteDirs, remoteFiles, actions);
        _modifiedThisPass.Clear();
        HoldMassModifications(remoteFiles, actions);

        var structure = ReconcileDirectories(remoteDirs, actions);

        // Les chemins des fichiers ne changent que si la structure a changé pendant ce passage : sinon, pas de second parcours.
        var remote = (structure ? folder.List() : remoteFiles).ToDictionary(e => e.FileId);
        _remoteNames = new HashSet<string>(remote.Values.Select(e => e.Name), FolderPaths.Comparer);
        foreach (var e in errors) actions.Add(new(SyncActionKind.Error, e));
        localFiles = local.Enumerate().Where(f => !IsIgnored(f.Name)).ToList();
        var claimed = new HashSet<string>(FolderPaths.Comparer);

        StartOfflineCount(remote.Values, localFiles);
        PlanActivity(remote, localFiles);
        try
        {
            ReconcileKnownFiles(remote, localFiles, claimed, actions, now);
            AddNewRemoteFiles(remote, localFiles, claimed, actions);
            UploadNewLocalFiles(localFiles, claimed, actions, now);
            UpdateOpenMarks(localFiles, now);
        }
        finally
        {
            _offlineCounter?.Finish(_offlineItems);
            _offlineCounter = null;
        }
        return actions;
    }

    /// <summary>1. Fichiers déjà connus : refus, suppressions retenues, rédacteurs périmés, anciennes versions remises, puis rapprochement.</summary>
    private void ReconcileKnownFiles(Dictionary<Guid, RemoteEntry> remote, List<LocalFile> localFiles, HashSet<string> claimed, List<SyncAction> actions, DateTimeOffset now)
    {
        foreach (var item in state.Items.Values.ToList())
        {
            using var step = _activity.Start(item.FileId, item.Name);
            var lf = localFiles.FirstOrDefault(f => f.FileId == item.FileId)
                     ?? localFiles.FirstOrDefault(f => f.FileId is null && FolderPaths.Same(f.Name, item.Name));
            if (lf is not null) claimed.Add(lf.Name);
            remote.TryGetValue(item.FileId, out var r);
            if (r is null && Rejected(item.FileId, item.Name))
            {
                actions.Add(RejectedAction(item.FileId, item.Name));
                continue;
            }
            if (lf is null && LocallyUnreadable(item.Name))
            {
                actions.Add(new(SyncActionKind.Skipped, item.Name, LocalUnreadableText));
                remote.Remove(item.FileId);
                continue;
            }
            if (r is null && Held(item.FileId, item.Name))
            {
                actions.Add(new(SyncActionKind.Skipped, item.Name, HeldText));
                continue;
            }
            if (_heldModified.Contains(item.FileId))
            {
                if (lf is not null) claimed.Add(lf.Name);
                actions.Add(new(SyncActionKind.Skipped, item.Name, HeldModificationText));
                remote.Remove(item.FileId);
                continue;
            }
            if (_heldLocal.Contains(item.FileId))
            {
                actions.Add(new(SyncActionKind.Skipped, item.Name, HeldLocalText));
                remote.Remove(item.FileId); // ni supprimé du partage, ni recréé ici tant que l'utilisateur n'a pas choisi
                continue;
            }
            if (r is not null && r.VersionTag != item.BaseTag && StaleWriter(r) is { } why)
            {
                actions.Add(new(SyncActionKind.Error, item.Name, why));
                remote.Remove(item.FileId);
                continue;
            }
            if (r is not null && r.VersionTag != item.BaseTag && Replayed(item, r) is { } old)
            {
                remote.Remove(item.FileId);
                try { if (PutBack(item, lf, r, actions)) continue; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException || SecureFolder.IsReadError(ex))
                { actions.Add(new(SyncActionKind.Error, item.Name, ex.Message)); }
                _replayed.Add(item.FileId);
                actions.Add(new(SyncActionKind.Error, item.Name, old));
                continue;
            }
            try { ReconcileKnown(item, lf, r, actions, now); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException || SecureFolder.IsReadError(ex))
            {
                actions.Add(new(SyncActionKind.Error, item.Name, ex.Message));
            }
            if (r is not null) remote.Remove(item.FileId);
    }
    }

    /// <summary>2. Nouveaux fichiers du partage : espace réservé sur le poste (copie en conflit d'un fichier local de même nom).</summary>
    private void AddNewRemoteFiles(Dictionary<Guid, RemoteEntry> remote, List<LocalFile> localFiles, HashSet<string> claimed, List<SyncAction> actions)
    {
        foreach (var r in remote.Values)
        {
            using var step = _activity.Start(r.FileId, r.Name);
            if (StaleWriter(r) is { } why) { actions.Add(new(SyncActionKind.Error, r.Name, why)); continue; }
            if (LocallyUnreadable(r.Name)) { actions.Add(new(SyncActionKind.Skipped, r.Name, LocalUnreadableText)); continue; }
            var mine = localFiles.FirstOrDefault(f => f.FileId == r.FileId && !claimed.Contains(f.Name));
            if (mine is not null)
            {
                claimed.Add(mine.Name);
                try { Adopt(mine, r, actions); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException || SecureFolder.IsReadError(ex))
                { actions.Add(new(SyncActionKind.Error, r.Name, ex.Message)); }
                continue;
            }
            var clash = localFiles.FirstOrDefault(f => !claimed.Contains(f.Name) && f.FileId is null && FolderPaths.Same(f.Name, r.Name));
            try
            {
                if (clash is not null)
                {
                    claimed.Add(clash.Name);
                    if (clash.InUse) { actions.Add(new(SyncActionKind.Skipped, clash.Name, "ouvert")); continue; }
                    UploadConflictCopy(clash.Name, actions);
                    if (ChangedSince(clash)) { actions.Add(new(SyncActionKind.Skipped, clash.Name, ChangedDuringPass)); continue; }
                    local.Remove(clash.Name);
                }
                else if (local.Refresh(r.Name) is { } now && !localFiles.Any(f => FolderPaths.Same(f.Name, now.Name) && f.FileId == now.FileId
                    && f.LastWrite == now.LastWrite && f.Length == now.Length))
                {
                    // Créé sous ce nom depuis la lecture du dossier local : l'espace réservé l'écraserait.
                    actions.Add(new(SyncActionKind.Skipped, r.Name, ChangedDuringPass));
                    continue;
                }
                local.CreatePlaceholder(r);
                state.Items[r.FileId] = new SyncItem { FileId = r.FileId, Name = r.Name, BaseTag = r.VersionTag, Revision = r.Revision };
                actions.Add(new(SyncActionKind.PlaceholderCreated, r.Name));
                if (KeepOffline && !Paranoid) HydrateForOffline(r.Name, actions);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException || SecureFolder.IsReadError(ex))
            {
                actions.Add(new(SyncActionKind.Error, r.Name, ex.Message));
            }
    }
    }

    /// <summary>
    /// Fichier du poste déjà relié à ce fichier du partage, mais inconnu de l'état (état perdu ou abîmé) : il est repris
    /// sans rien perdre. Espace réservé : simplement adopté. Contenu présent : comparé à la version du partage ; s'il
    /// diffère, il sera envoyé comme une modification (la version du partage reste dans les versions précédentes).
    /// </summary>
    private void Adopt(LocalFile lf, RemoteEntry r, List<SyncAction> actions)
    {
        var item = new SyncItem { FileId = r.FileId, Name = r.Name, BaseTag = r.VersionTag, Revision = r.Revision };
        if (lf.IsHydrated)
        {
            string remoteHash;
            using (var sink = new HashingStream(Stream.Null))
            {
                folder.DecryptTo(r.FileId, sink);
                remoteHash = sink.Hash();
            }
            item.LocalHash = remoteHash; // si le contenu local diffère, le passage suivant l'envoie comme une modification
            item.HydratedAt = _clock.GetUtcNow();
        }
        state.Items[r.FileId] = item;
        actions.Add(new(SyncActionKind.Skipped, lf.Name, AdoptedText));
    }

    /// <summary>3. Nouveaux fichiers créés par l'utilisateur : envoyés chiffrés sur le partage.</summary>
    private void UploadNewLocalFiles(List<LocalFile> localFiles, HashSet<string> claimed, List<SyncAction> actions, DateTimeOffset now)
    {
        // État reconstruit : un fichier du poste dont le contenu est là, relié à un fichier qui n'est plus sur le partage,
        // est renvoyé comme nouveau plutôt que laissé de côté (il pourrait porter des modifications jamais envoyées).
        var unreadable = folder.Unreadable;
        var orphans = state.Recovered is null ? new List<LocalFile>() : localFiles.Where(f => f.FileId is { } id && f.IsHydrated && !claimed.Contains(f.Name)
            && !state.Items.ContainsKey(id) && !unreadable.Contains(id)).ToList();
        foreach (var lf in localFiles.Where(f => f.FileId is null && !claimed.Contains(f.Name)).Concat(orphans))
        {
            using var step = _activity.Start(null, lf.Name);
            if (lf.InUse) { actions.Add(new(SyncActionKind.Skipped, lf.Name, "ouvert")); continue; }
            if (!folder.CanWrite) { actions.Add(new(SyncActionKind.Error, lf.Name, "lecture seule : non envoyé")); continue; }
            try
            {
                string hash;
                RemoteEntry entry;
                using (var s = local.OpenRead(lf.Name)) (entry, hash) = Upload(lf.Name, s, lf.LastWrite, null, null, lf.Marks == FileMarks.None ? null : lf.Marks);
                local.MarkInSync(lf.Name, entry);
                state.Items[entry.FileId] = new SyncItem
                {
                    Marks = lf.Marks,
                    FileId = entry.FileId, Name = entry.Name, BaseTag = entry.VersionTag, LocalHash = hash, HydratedAt = now,
                    Revision = entry.Revision,
                };
                actions.Add(new(SyncActionKind.Uploaded, lf.Name, "nouveau"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException || SecureFolder.IsReadError(ex))
            {
                actions.Add(new(SyncActionKind.Error, lf.Name, ex.Message));
            }
    }
    }

    /// <summary>Fichiers de ce dossier ouverts sur d'autres postes (selon le dernier passage).</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<OpenMark>> OpenElsewhere { get; private set; } = new Dictionary<Guid, IReadOnlyList<OpenMark>>();
    /// <summary>Fichiers ouverts ici et ailleurs en même temps (risque de copie en conflit), par nom local.</summary>
    public IReadOnlyList<(string Name, IReadOnlyList<OpenMark> Others)> OpenedTogether { get; private set; } = [];

    /// <summary>
    /// Marques « ouvert » : déposées pour les fichiers ouverts sur ce poste (renouvelées à mi-vie), retirées une fois
    /// fermés ; celles des autres postes sont lues pour prévenir l'utilisateur.
    /// </summary>
    private void UpdateOpenMarks(List<LocalFile> localFiles, DateTimeOffset now)
    {
        try
        {
            var marks = folder.OpenMarks(now);
            var openHere = localFiles.Where(f => f.InUse && f.IsHydrated && f.FileId is not null).ToDictionary(f => f.FileId!.Value);
            if (folder.CanWrite)
            {
                var mine = marks.Where(folder.IsMine).ToDictionary(m => m.FileId);
                foreach (var id in openHere.Keys)
                    if (!mine.TryGetValue(id, out var m) || now - m.At >= SecureFolder.OpenMarkLifetime / 2) folder.MarkOpen(id, now);
                foreach (var id in mine.Keys.Where(id => !openHere.ContainsKey(id))) folder.ClearOpen(id);
                foreach (var id in _markedOpen.Where(id => !openHere.ContainsKey(id) && !mine.ContainsKey(id))) folder.ClearOpen(id); // marque expirée laissée
                _markedOpen = openHere.Keys.ToHashSet();
            }
            var others = marks.Where(m => !folder.IsMine(m)).GroupBy(m => m.FileId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<OpenMark>)g.OrderBy(m => m.At).ToList());
            OpenElsewhere = others;
            OpenedTogether = openHere.Where(kv => others.ContainsKey(kv.Key)).Select(kv => (kv.Value.Name, others[kv.Key])).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private HashSet<Guid> _markedOpen = [];

    // ---------- Sous-dossiers ----------

    /// <returns>Vrai si la structure du partage a pu changer (les chemins des fichiers sont alors à relire).</returns>
    private bool ReconcileDirectories(List<RemoteDirectory> remoteDirs, List<SyncAction> actions)
    {
        var localDirs = local.EnumerateDirectories().ToList();
        bool changed = false;
        // Après chaque changement de structure, les chemins des deux côtés sont relus.
        void Refresh() { localDirs = local.EnumerateDirectories().ToList(); remoteDirs = folder.ListDirectories(); changed = true; }
        var claimed = new HashSet<Guid>();

        // 1. Sous-dossiers déjà connus, parents d'abord.
        foreach (var id in state.Directories.Values.OrderBy(d => FolderPaths.Depth(d.Path)).Select(d => d.DirId).ToList())
        {
            if (!state.Directories.TryGetValue(id, out var item)) continue; // retiré avec son parent
            var ld = localDirs.FirstOrDefault(d => d.DirId == id);
            var rd = remoteDirs.FirstOrDefault(d => d.DirId == id);
            if (rd is null && Rejected(id, item.Path))
            {
                if (ld is not null) claimed.Add(id);
                actions.Add(RejectedAction(id, item.Path));
                continue;
            }
            if (LocallyUnreadable(item.Path) || (rd is null && UnreadableHere.Any(u => FolderPaths.IsUnder(u, item.Path))))
            {
                // Ni supprimé du partage (il semble manquer ici), ni effacé d'ici (il pourrait contenir une modification).
                if (ld is not null) claimed.Add(id);
                actions.Add(new(SyncActionKind.Skipped, item.Path, LocalUnreadableText));
                continue;
            }
            if (rd is null && Held(id, item.Path))
            {
                if (ld is not null) claimed.Add(id);
                actions.Add(new(SyncActionKind.Skipped, item.Path, HeldText));
                continue;
            }
            if (_heldLocal.Contains(id))
            {
                actions.Add(new(SyncActionKind.Skipped, item.Path, HeldLocalText));
                continue;
            }
            if (ld is not null) claimed.Add(id);
            ReconcileKnownDirectory(id, item, ld, rd, claimed, actions, Refresh);
        }

        // 2. Nouveaux sous-dossiers du partage.
        foreach (var rd in remoteDirs.Where(d => !state.Directories.ContainsKey(d.DirId)).ToList())
        {
            try
            {
                var existing = localDirs.FirstOrDefault(d => FolderPaths.Same(d.Path, rd.Path));
                if (existing is not null && existing.DirId != rd.DirId) local.MarkDirectoryInSync(existing.Path, rd);
                else if (existing is null) { EnsureLocalParents(FolderPaths.Parent(rd.Path)); local.CreateDirectory(rd); }
                state.Directories[rd.DirId] = new SyncDirectory { DirId = rd.DirId, Path = rd.Path, BaseTag = rd.VersionTag };
                claimed.Add(rd.DirId);
                if (existing is null) actions.Add(new(SyncActionKind.PlaceholderCreated, rd.Path, "dossier"));
                localDirs = local.EnumerateDirectories().ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                actions.Add(new(SyncActionKind.Error, rd.Path, ex.Message));
            }
        }

        // 3. Nouveaux sous-dossiers créés par l'utilisateur, parents d'abord.
        foreach (var ld in localDirs.Where(d => d.DirId is not { } i || !claimed.Contains(i)).OrderBy(d => FolderPaths.Depth(d.Path)).ToList())
        {
            if (ld.DirId is { } known && state.Directories.ContainsKey(known)) continue;
            if (LocallyUnreadable(ld.Path)) continue; // peut-être un sous-dossier déjà connu
            if (!folder.CanWrite) { actions.Add(new(SyncActionKind.Error, ld.Path, "lecture seule : dossier non envoyé")); continue; }
            try
            {
                var created = folder.CreateDirectory(ld.Path);
                local.MarkDirectoryInSync(ld.Path, created);
                state.Directories[created.DirId] = new SyncDirectory { DirId = created.DirId, Path = created.Path, BaseTag = created.VersionTag };
                actions.Add(new(SyncActionKind.Uploaded, ld.Path, "nouveau dossier"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                actions.Add(new(SyncActionKind.Error, ld.Path, ex.Message));
            }
        }
        return changed;
    }

    /// <summary>Sous-dossier déjà connu : renommé ou déplacé d'un côté, supprimé d'un côté, ou disparu des deux.</summary>
    private void ReconcileKnownDirectory(Guid id, SyncDirectory item, LocalDirectory? ld, RemoteDirectory? rd, HashSet<Guid> claimed, List<SyncAction> actions, Action refresh)
    {
        try
        {
            if (ld is not null && rd is not null)
            {
                bool remoteMoved = !string.Equals(rd.Path, item.Path, StringComparison.Ordinal) || rd.VersionTag != item.BaseTag;
                bool localMoved = !string.Equals(ld.Path, item.Path, StringComparison.Ordinal);
                if (remoteMoved)
                {
                    if (!string.Equals(ld.Path, rd.Path, StringComparison.Ordinal))
                    {
                        local.MoveDirectory(ld.Path, rd.Path);
                        actions.Add(new(SyncActionKind.Moved, rd.Path, $"dossier renommé ou déplacé ailleurs (ancien nom : {ld.Path})"));
                    }
                    Rebase(item.Path, rd.Path);
                    item.BaseTag = rd.VersionTag;
                    refresh();
                }
                else if (localMoved)
                {
                    if (!folder.CanWrite)
                    {
                        local.MoveDirectory(ld.Path, rd.Path);
                        actions.Add(new(SyncActionKind.Error, ld.Path, "lecture seule : renommage du dossier annulé"));
                    }
                    else
                    {
                        EnsureRemoteParents(FolderPaths.Parent(ld.Path), actions);
                        var moved = folder.MoveDirectory(id, ld.Path, item.BaseTag);
                        Rebase(item.Path, moved.Path);
                        item.BaseTag = moved.VersionTag;
                        actions.Add(new(SyncActionKind.Moved, moved.Path, $"dossier renommé ou déplacé (ancien nom : {rd.Path})"));
                    }
                    refresh();
                }
            }
            else if (ld is null && rd is not null)
            {
                bool remoteMoved = !string.Equals(rd.Path, item.Path, StringComparison.Ordinal) || rd.VersionTag != item.BaseTag;
                if (!remoteMoved && folder.CanWrite)
                {
                    folder.DeleteDirectory(id, item.BaseTag);
                    ForgetUnder(item.Path);
                    actions.Add(new(SyncActionKind.DeletedRemote, item.Path, "dossier mis dans la corbeille"));
                }
                else
                {
                    // Modifié ailleurs, ou lecture seule : on remet le dossier ; ses fichiers reviennent au passage des fichiers.
                    EnsureLocalParents(FolderPaths.Parent(rd.Path));
                    local.CreateDirectory(rd);
                    Rebase(item.Path, rd.Path);
                    item.BaseTag = rd.VersionTag;
                    actions.Add(new(SyncActionKind.PlaceholderCreated, rd.Path, "dossier restauré"));
                }
                refresh();
            }
            else if (ld is not null && rd is null)
            {
                // Supprimé du partage. On ne supprime chez soi que ce qui n'a pas de modification à envoyer.
                state.Directories.Remove(id);
                bool keep = HasLocalWork(ld.Path) || (_outsideTrash.Contains(id) && folder.CanWrite && HasLocalContent(ld.Path) && folder.FindDirectory(ld.Path) is null);
                if (!keep)
                {
                    local.RemoveDirectory(ld.Path);
                    ForgetUnder(ld.Path);
                    actions.Add(new(SyncActionKind.DeletedLocal, ld.Path, "dossier supprimé ailleurs"));
                }
                else claimed.Remove(id); // recréé sur le partage plus bas, avec ce qu'il contient de nouveau
                refresh();
            }
            else state.Directories.Remove(id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException || SecureFolder.IsReadError(ex))
        {
            actions.Add(new(SyncActionKind.Error, item.Path, ex.Message));
        }
    }

    /// <summary>Chemins enregistrés sous <paramref name="from"/> déplacés sous <paramref name="to"/>.</summary>
    private void Rebase(string from, string to)
    {
        if (string.Equals(from, to, StringComparison.Ordinal)) return;
        string Map(string p) => FolderPaths.IsUnder(p, from) ? to + p[from.Length..] : p;
        foreach (var d in state.Directories.Values) d.Path = Map(d.Path);
        foreach (var i in state.Items.Values) i.Name = Map(i.Name);
    }

    private void ForgetUnder(string path)
    {
        foreach (var d in state.Directories.Values.Where(d => FolderPaths.IsUnder(d.Path, path)).ToList()) state.Directories.Remove(d.DirId);
    }

    /// <summary>Le sous-dossier local contient-il quelque chose qui n'est pas sur le partage (nouveau ou modifié) ?</summary>
    private bool HasLocalWork(string path) =>
        local.Enumerate().Where(f => FolderPaths.IsUnder(f.Name, path) && !IsIgnored(f.Name)).Any(f =>
            f.FileId is null || !state.Items.TryGetValue(f.FileId.Value, out var item) || LocallyModified(item, f))
        || local.EnumerateDirectories().Any(d => FolderPaths.IsUnder(d.Path, path) && !FolderPaths.Same(d.Path, path)
            && (d.DirId is null || !state.Directories.ContainsKey(d.DirId.Value)));

    /// <summary>Le sous-dossier local contient-il des fichiers dont le contenu est sur ce poste ?</summary>
    private bool HasLocalContent(string path) =>
        local.Enumerate().Any(f => FolderPaths.IsUnder(f.Name, path) && !IsIgnored(f.Name) && f.IsHydrated);

    private void EnsureRemoteParents(string path, List<SyncAction> actions)
    {
        if (path.Length == 0 || folder.FindDirectory(path) is not null) return;
        EnsureRemoteParents(FolderPaths.Parent(path), actions);
        var d = folder.CreateDirectory(path);
        var ld = local.EnumerateDirectories().FirstOrDefault(x => FolderPaths.Same(x.Path, path));
        if (ld is not null) local.MarkDirectoryInSync(ld.Path, d);
        state.Directories[d.DirId] = new SyncDirectory { DirId = d.DirId, Path = d.Path, BaseTag = d.VersionTag };
        actions.Add(new(SyncActionKind.Uploaded, path, "nouveau dossier"));
    }

    private void EnsureLocalParents(string path)
    {
        if (path.Length == 0 || local.EnumerateDirectories().Any(d => FolderPaths.Same(d.Path, path))) return;
        var rd = folder.FindDirectory(path) ?? throw new DirectoryNotFoundException(T($"Sous-dossier « {path} » absent du partage.", $"Subfolder \"{path}\" missing from the share."));
        EnsureLocalParents(FolderPaths.Parent(path));
        local.CreateDirectory(rd);
        state.Directories[rd.DirId] = new SyncDirectory { DirId = rd.DirId, Path = rd.Path, BaseTag = rd.VersionTag };
    }

    // ---------- Fichiers ----------

    private void ReconcileKnown(SyncItem item, LocalFile? lf, RemoteEntry? r, List<SyncAction> actions, DateTimeOffset now)
    {
        AdoptReencryption(item, r);
        if (lf is { InUse: true })
        {
            item.LastSeenInUse = now;
            actions.Add(new(SyncActionKind.Skipped, lf.Name, "ouvert"));
            return;
        }
        bool remoteChanged = r is null || r.VersionTag != item.BaseTag;
        bool localChanged = lf is not null && LocallyModified(item, lf);

        if (lf is null && local.Refresh(item.Name) is { } back && (back.FileId is null || back.FileId == item.FileId))
        {
            // Absent quand le dossier a été lu, revenu depuis : une application l'enregistrait (elle retire l'original puis pose le nouveau).
            actions.Add(new(SyncActionKind.Skipped, item.Name, ChangedDuringPass));
            return;
        }

        if (lf is null)
        {
            LocallyDeleted(item, r, remoteChanged, actions);
            return;
        }

        if (r is null)
        {
            RemotelyDeleted(item, lf, localChanged, actions, now);
            return;
        }

        if (remoteChanged)
        {
            TakeRemoteVersion(item, lf, r, localChanged, actions);
            return;
        }

        if (!string.Equals(r.Name, item.Name, StringComparison.Ordinal))
        {
            // Déplacé sur le partage par un autre poste (même version) : on suit, la version du partage l'emporte.
            if (!string.Equals(lf.Name, r.Name, StringComparison.Ordinal))
            {
                EnsureLocalParents(FolderPaths.Parent(r.Name));
                local.Move(lf.Name, r.Name);
                actions.Add(new(SyncActionKind.Moved, r.Name, $"déplacé ailleurs (ancien nom : {lf.Name})"));
            }
            item.Name = r.Name;
            lf = lf with { Name = r.Name };
        }

        if (!localChanged && lf.FileId == item.FileId && !string.Equals(lf.Name, item.Name, StringComparison.Ordinal))
        {
            PushLocalRename(item, lf, r, actions);
            return;
        }

        if (localChanged)
        {
            PushLocalChange(item, lf, actions, now);
            return;
        }

        if (SyncMarks(item, lf, r, actions)) return;

        PurgeOrKeep(item, lf, actions, now);
    }

    /// <summary>
    /// Attributs du fichier : cochés ou décochés sur ce poste, ils sont envoyés (vrai) ; sinon, ceux du partage sont posés
    /// ici. Un fichier dont le partage ne dit rien (écrit par une version plus ancienne) garde ce qu'il a sur ce poste.
    /// </summary>
    private bool SyncMarks(SyncItem item, LocalFile lf, RemoteEntry r, List<SyncAction> actions)
    {
        if (folder.CanWrite && item.Marks is { } before && lf.Marks != before)
        {
            // Les attributs sont chiffrés et signés avec l'en-tête : le fichier est rechiffré en flux sur le partage, comme
            // pour un renommage, sans faire venir son contenu ici.
            var entry = folder.WriteFrom(item.FileId, r.Name, item.FileId, item.BaseTag, r.Modified, lf.Marks);
            item.BaseTag = entry.VersionTag;
            item.Saw(entry);
            item.ContentTag = null;
            item.Marks = lf.Marks;
            local.MarkInSync(lf.Name, entry);
            actions.Add(new(SyncActionKind.Uploaded, lf.Name, "attributs modifiés"));
            return true;
        }
        if (r.Marks is not { } shared) { item.Marks = lf.Marks; return false; }
        // Un lecteur voit tous les fichiers en lecture seule (voir ILocalView.CreatePlaceholder).
        var wanted = folder.CanWrite ? shared : shared | FileMarks.ReadOnly;
        if (lf.Marks != wanted) local.SetMarks(lf.Name, r, wanted);
        // Relu : un attribut que le disque n'a pas gardé ne doit pas passer pour décoché par la personne.
        item.Marks = lf.Marks == wanted ? wanted : local.Refresh(lf.Name)?.Marks;
        return false;
    }

    /// <summary>Rechiffré par un administrateur, même contenu : nouvelle version adoptée sans téléchargement.</summary>
    private void AdoptReencryption(SyncItem item, RemoteEntry? r)
    {
        // Rechiffré par un administrateur (nouvelle clé après un retrait), même contenu : la nouvelle version est adoptée
        // sans rien télécharger ni comparer.
        // Seul un administrateur rechiffre : la mention d'un rédacteur ne suffit pas (il pourrait cacher une modification
        // aux postes qui ont gardé le fichier, et une modification locale l'écraserait ensuite sans conflit).
        if (r is not null && r.VersionTag != item.BaseTag && r.ReencryptedFrom is { } from
            && (from == item.BaseTag || from == item.ContentTag) && string.Equals(r.Name, item.Name, StringComparison.Ordinal)
            && r.AuthorSid is { } by && folder.Journal.Current.Member(by)?.Role.IsAdmin() == true)
        {
            item.ContentTag = from;
            item.BaseTag = r.VersionTag;
            item.Saw(r);
        }
    }

    /// <summary>Supprimé sur ce poste : supprimé du partage, ou remis si modifié ailleurs ou en lecture seule.</summary>
    private void LocallyDeleted(SyncItem item, RemoteEntry? r, bool remoteChanged, List<SyncAction> actions)
    {
        // Supprimé localement.
        if (r is not null && !remoteChanged && folder.CanWrite)
        {
            folder.Delete(item.FileId, item.BaseTag);
            actions.Add(new(SyncActionKind.DeletedRemote, item.Name));
        }
        else if (r is not null)
        {
            // Modifié ailleurs, ou lecture seule : on remet la version du partage.
            EnsureLocalParents(FolderPaths.Parent(r.Name));
            local.CreatePlaceholder(r);
            Reset(item, r);
            actions.Add(new(SyncActionKind.PlaceholderCreated, r.Name, folder.CanWrite ? "modifié ailleurs, restauré" : "lecture seule, restauré"));
            return;
        }
        state.Items.Remove(item.FileId);
    }

    /// <summary>Supprimé du partage : supprimé ici, sauf modification locale à garder.</summary>
    private void RemotelyDeleted(SyncItem item, LocalFile lf, bool localChanged, List<SyncAction> actions, DateTimeOffset now)
    {
        // Supprimé du partage. Sans passer par la corbeille d'Algosafe (supprimé directement sur le serveur), le contenu
        // n'est plus nulle part ailleurs : la copie de ce poste est remise, comme une modification.
        // Déjà remis par un autre poste (même nom sur le partage) : rien à renvoyer, sa version arrive à la place.
        bool lostElsewhere = _outsideTrash.Contains(item.FileId) && lf.IsHydrated && !_remoteNames.Contains(lf.Name);
        if ((localChanged || lostElsewhere) && folder.CanWrite)
        {
            using (var s = local.OpenRead(lf.Name))
            {
                EnsureRemoteParents(FolderPaths.Parent(lf.Name), actions);
                var (entry, hash) = Upload(lf.Name, s, lf.LastWrite, null, null, lf.Marks == FileMarks.None ? null : lf.Marks);
                state.Items.Remove(item.FileId);
                local.MarkInSync(lf.Name, entry);
                state.Items[entry.FileId] = new SyncItem { FileId = entry.FileId, Name = entry.Name, BaseTag = entry.VersionTag, LocalHash = hash, HydratedAt = now, Revision = entry.Revision };
            }
            actions.Add(new(SyncActionKind.Uploaded, lf.Name, localChanged ? "supprimé ailleurs mais modifié ici : conservé"
                : "supprimé du partage sans passer par la corbeille d'Algosafe : la copie de ce poste est remise"));
            return;
        }
        if (ChangedSince(lf)) { actions.Add(new(SyncActionKind.Skipped, lf.Name, ChangedDuringPass)); return; }
        if (localChanged || lostElsewhere) KeepLocalCopy(lf.Name, actions); // lecture seule : la modification n'est pas effacée avec le fichier
        local.Remove(lf.Name);
        state.Items.Remove(item.FileId);
        actions.Add(new(SyncActionKind.DeletedLocal, lf.Name));
    }

    /// <summary>Modifié sur le partage : nouvelle version reçue (copie en conflit si modifié aussi ici).</summary>
    private void TakeRemoteVersion(SyncItem item, LocalFile lf, RemoteEntry r, bool localChanged, List<SyncAction> actions)
    {
        if (localChanged)
        {
            if (SameContent(lf, r) is { } hash)
            {
                // Déjà envoyé, mais l'agent a été arrêté avant de le noter (coupure pendant un passage) : ce n'est pas un conflit.
                if (ChangedSince(lf)) { actions.Add(new(SyncActionKind.Skipped, lf.Name, ChangedDuringPass)); return; }
                local.MarkInSync(lf.Name, r);
                item.BaseTag = r.VersionTag;
                item.Saw(r);
                item.ContentTag = null;
                item.LocalHash = hash;
                item.HydratedAt = _clock.GetUtcNow();
                actions.Add(new(SyncActionKind.Skipped, lf.Name, SameContentText));
                return;
            }
            UploadConflictCopy(lf.Name, actions);
        }
        if (ChangedSince(lf)) { actions.Add(new(SyncActionKind.Skipped, lf.Name, ChangedDuringPass)); return; }
        EnsureLocalParents(FolderPaths.Parent(r.Name));
        local.ReplacePlaceholder(lf.Name, r);
        Reset(item, r);
        actions.Add(new(SyncActionKind.PlaceholderUpdated, r.Name));
        if (KeepOffline && !Paranoid) HydrateForOffline(r.Name, actions);
    }

    /// <summary>Empreinte du contenu si le fichier du poste et la version du partage sont identiques (même nom compris) ; null sinon.</summary>
    private string? SameContent(LocalFile lf, RemoteEntry r)
    {
        if (!lf.IsHydrated || lf.Length != r.Length || !string.Equals(lf.Name, r.Name, StringComparison.Ordinal)) return null;
        try
        {
            string mine;
            using (var s = local.OpenRead(lf.Name)) mine = HashOf(s);
            using var sink = new HashingStream(Stream.Null);
            folder.DecryptTo(r.FileId, sink);
            return sink.Hash() == mine ? mine : null;
        }
        catch (Exception ex) when (SecureFolder.IsReadError(ex)) { return null; }
    }

    /// <summary>Renommé ou déplacé sur ce poste, contenu inchangé : renommage envoyé (annulé en lecture seule).</summary>
    private void PushLocalRename(SyncItem item, LocalFile lf, RemoteEntry r, List<SyncAction> actions)
    {
        // Renommé ou déplacé localement, contenu inchangé.
        if (!folder.CanWrite)
        {
            if (ChangedSince(lf)) { actions.Add(new(SyncActionKind.Skipped, lf.Name, ChangedDuringPass)); return; }
            local.ReplacePlaceholder(lf.Name, r);
            Reset(item, r);
            actions.Add(new(SyncActionKind.Error, lf.Name, "lecture seule : renommage annulé"));
            return;
        }
        EnsureRemoteParents(FolderPaths.Parent(lf.Name), actions);
        RemoteEntry moved;
        if (string.Equals(lf.Leaf, r.Leaf, StringComparison.Ordinal))
            moved = folder.Move(item.FileId, lf.Name, item.BaseTag); // même nom : simple déplacement, rien à rechiffrer
        else
        {
            // Le nom est chiffré dans l'en-tête : on rechiffre en flux sous le nouveau nom (même identifiant).
            moved = folder.WriteFrom(item.FileId, lf.Name, item.FileId, item.BaseTag, r.Modified);
        }
        item.Name = moved.Name;
        item.BaseTag = moved.VersionTag;
        item.Saw(moved);
        local.MarkInSync(lf.Name, moved);
        actions.Add(new(SyncActionKind.Uploaded, lf.Name, $"renommé (ancien nom : {r.Name})"));
    }

    /// <summary>Modifié sur ce poste : nouvelle version envoyée.</summary>
    private void PushLocalChange(SyncItem item, LocalFile lf, List<SyncAction> actions, DateTimeOffset now)
    {
        if (!folder.CanWrite)
        {
            actions.Add(new(SyncActionKind.Error, lf.Name, "lecture seule : modification non envoyée"));
            return;
        }
        try
        {
            EnsureRemoteParents(FolderPaths.Parent(lf.Name), actions);
            using var s = local.OpenRead(lf.Name);
            // Un fichier remplacé par l'application (Office) a pu perdre ses attributs : ceux du partage sont gardés, et remis ici.
            bool marked = lf.FileId is not null && item.Marks is { } before && lf.Marks != before;
            var (entry, hash) = Upload(lf.Name, s, lf.LastWrite, item.FileId, item.BaseTag, marked ? lf.Marks : null);
            item.Marks = lf.FileId is null ? null : lf.Marks;
            item.BaseTag = entry.VersionTag;
            item.Saw(entry);
            item.ContentTag = null;
            item.LocalHash = hash;
            item.Name = entry.Name;
            item.HydratedAt = now;
            local.MarkInSync(lf.Name, entry);
            actions.Add(new(SyncActionKind.Uploaded, lf.Name));
        }
        catch (RemoteChangedException)
        {
            actions.Add(new(SyncActionKind.Skipped, lf.Name, "modifié ailleurs pendant l'envoi : repris au passage suivant"));
        }
    }

    /// <summary>Rien n'a changé : copie en clair effacée après le délai, ou gardée et complétée pour le hors ligne.</summary>
    private void PurgeOrKeep(SyncItem item, LocalFile lf, List<SyncAction> actions, DateTimeOffset now)
    {
        if (lf.IsHydrated)
        {
            // Rien n'a changé : effacer la copie en clair après le délai, sauf si elle doit rester disponible hors ligne.
            var last = new[] { item.HydratedAt, item.LastSeenInUse, lf.LastWrite }.Max() ?? now;
            if (!KeepPlain(lf) && now - last >= EffectivePurgeDelay && !ChangedSince(lf))
            {
                local.Dehydrate(lf.Name);
                item.LocalHash = null;
                item.HydratedAt = null;
                actions.Add(new(SyncActionKind.Purged, lf.Name));
            }
        }
        else if (KeepPlain(lf)) HydrateForOffline(lf.Name, actions);
    }

    private void HydrateForOffline(string name, List<SyncAction> actions)
    {
        if (OfflineCancel.IsCancellationRequested) return; // arrêt demandé : reste un espace réservé
        var counter = _offlineCounter;
        long size = _remoteSizes.TryGetValue(name, out var known) ? known : 0;
        if (counter is not null)
        {
            if (_offlineItem >= _offlineItems) { counter.Grow(size); _offlineItems++; } // fichier arrivé pendant le passage
            counter.Begin(_offlineItem, name, size, size);
        }
        _activity.Transfer(SyncTransfer.Receiving, name, size);
        try
        {
            local.Hydrate(name);
            ApplyHydrated();
            actions.Add(new(SyncActionKind.Downloaded, name, "disponible hors ligne"));
        }
        finally
        {
            if (counter is not null) { counter.End(); _offlineItem++; }
        }
    }

    private Dictionary<string, long> _remoteSizes = new(FolderPaths.Comparer);

    /// <summary>
    /// Début d'un passage d'un dossier disponible hors ligne : compte les fichiers du partage dont ce poste n'a que
    /// l'espace réservé (ou rien), pour la barre de progression.
    /// </summary>
    private void StartOfflineCount(IEnumerable<RemoteEntry> remote, List<LocalFile> localFiles)
    {
        _offlineCounter = null;
        _offlineItem = _offlineItems = 0;
        if (Paranoid) return;
        _remoteSizes = new Dictionary<string, long>(FolderPaths.Comparer);
        foreach (var r in remote) _remoteSizes[r.Name] = r.Length;
        if (OfflineProgress is not { } sink || !KeepOffline) return;
        var hydrated = localFiles.Where(f => f.IsHydrated && f.FileId is not null).Select(f => f.FileId!.Value).ToHashSet();
        long total = 0;
        foreach (var r in remote)
        {
            if (hydrated.Contains(r.FileId)) continue;
            total += r.Length;
            _offlineItems++;
        }
        _offlineCounter = new ProgressCounter(sink, total, _offlineItems);
    }

    /// <summary>
    /// Partage injoignable depuis plus de <see cref="OfflineLimit"/> : on efface les copies en clair qui n'ont pas de
    /// modification à envoyer (le contenu reste sur le partage). Fonctionne sans le partage.
    /// </summary>
    /// <param name="closedFor">
    /// Mode parano : seulement les copies fermées depuis au moins ce délai (sans partage, l'agent continue d'effacer les
    /// fichiers ouverts hors ligne une fois fermés). Null : toutes.
    /// </param>
    public static List<SyncAction> PurgeOfflineCopies(ILocalView local, SyncState state, TimeSpan? closedFor = null,
        DateTimeOffset? now = null, string detail = "hors ligne depuis plus de 7 jours")
    {
        var actions = new List<SyncAction>();
        var at = now ?? DateTimeOffset.UtcNow;
        foreach (var lf in local.Enumerate().Where(f => f.IsHydrated && !f.InUse && f.FileId is not null))
        {
            if (!state.Items.TryGetValue(lf.FileId!.Value, out var item) || item.LocalHash is null) continue;
            if (closedFor is { } wait && at - (new[] { item.HydratedAt, item.LastSeenInUse, lf.LastWrite }.Max() ?? at) < wait) continue;
            try
            {
                string hash;
                using (var s = local.OpenRead(lf.Name)) hash = HashOf(s);
                if (hash != item.LocalHash) continue; // modifié hors ligne : gardé jusqu'à l'envoi
                local.Dehydrate(lf.Name);
                item.LocalHash = null;
                item.HydratedAt = null;
                actions.Add(new(SyncActionKind.Purged, lf.Name, detail));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                actions.Add(new(SyncActionKind.Error, lf.Name, ex.Message));
            }
        }
        return actions;
    }

    /// <summary>Sous-dossiers du poste illisibles à la dernière lecture (voir <see cref="ILocalView.Unreadable"/>).</summary>
    private IReadOnlyCollection<string> UnreadableHere => local.Unreadable;

    private bool LocallyUnreadable(string path) => UnreadableHere.Any(u => FolderPaths.IsUnder(path, u));

    /// <summary>
    /// Le fichier a-t-il changé (enregistré, ouvert, remplacé, effacé) depuis que le dossier local a été lu ? Un passage peut
    /// durer longtemps (gros envois, mise hors ligne) : à vérifier juste avant d'effacer ou de remplacer un fichier du poste.
    /// </summary>
    private bool ChangedSince(LocalFile lf) =>
        local.Refresh(lf.Name) is not { } now || now.InUse || now.FileId != lf.FileId || now.IsHydrated != lf.IsHydrated
        || now.LastWrite != lf.LastWrite || now.Length != lf.Length;

    private SyncAction RejectedAction(Guid id, string path) =>
        folder.Busy.Contains(id) || state.Directories.Values.Any(d => folder.Busy.Contains(d.DirId) && FolderPaths.IsUnder(path, d.Path))
            ? new(SyncActionKind.Skipped, path, BusyText) : new(SyncActionKind.Error, path, RejectedText);

    /// <summary>Éléments connus qui manquent sur le partage, hors corbeille, alors qu'ils n'y manquaient pas au passage précédent.</summary>
    private HashSet<Guid> NewlyMissing(List<RemoteDirectory> remoteDirs, List<RemoteEntry> remoteFiles)
    {
        var present = new HashSet<Guid>(remoteFiles.Select(f => f.FileId).Concat(remoteDirs.Select(d => d.DirId)));
        var missing = state.Items.Values.Select(i => (Id: i.FileId, Path: i.Name)).Concat(state.Directories.Values.Select(d => (Id: d.DirId, d.Path)))
            .Where(k => !present.Contains(k.Id) && !_outsideTrash.Contains(k.Id) && !Rejected(k.Id, k.Path)).Select(k => k.Id).ToList();
        if (missing.Count == 0) return [];
        var trashed = folder.TrashedIds();
        return missing.Where(id => !trashed.Contains(id)).ToHashSet();
    }

    public const string RejectedText = "refusé sur le partage (fichier altéré, déplacé hors d'Algosafe, ou signé par une personne sans droit d'écriture) : la version précédente est conservée sur ce poste";

    private void HoldSuspiciousDeletions(List<RemoteDirectory> remoteDirs, List<RemoteEntry> remoteFiles, List<SyncAction> actions)
    {
        _held = [];
        _outsideTrash = [];
        HeldDeletions = 0;
        var present = new HashSet<Guid>(remoteFiles.Select(f => f.FileId).Concat(remoteDirs.Select(d => d.DirId)));
        var known = state.Items.Values.Select(i => (Id: i.FileId, Path: i.Name))
            .Concat(state.Directories.Values.Select(d => (Id: d.DirId, Path: d.Path))).ToList();
        var missing = known.Where(k => !present.Contains(k.Id) && !Rejected(k.Id, k.Path)).ToList();
        if (missing.Count == 0) return;
        var trashed = folder.TrashedIds();
        var suspicious = missing.Where(k => !trashed.Contains(k.Id)).Select(k => k.Id).ToHashSet();
        // Peu nombreux, ils ne sont pas retenus, mais la copie de ce poste, si son contenu est là, est remise sur le partage.
        _outsideTrash = suspicious;
        if (suspicious.Count < MassDeletionMin || (suspicious.Count < MassDeletionAlways && suspicious.Count * 5 < known.Count)) return;
        if (ConfirmMassDeletion)
        {
            ConfirmMassDeletion = false;
            _outsideTrash = [];
            actions.Add(new(SyncActionKind.Skipped, "", $"{suspicious.Count} suppression(s) faites hors Algosafe, confirmées : appliquées sur ce poste"));
            return;
        }
        _held = suspicious;
        HeldDeletions = suspicious.Count;
        actions.Add(new(SyncActionKind.Error, "", $"{suspicious.Count} élément(s) ont disparu du partage sans passer par la corbeille d'Algosafe. "
            + "Rien n'est effacé sur ce poste tant que vous n'avez pas confirmé."));
    }

    /// <summary>
    /// Éléments connus, absents de ce poste, encore sur le partage à la version connue : le passage les mettrait dans la
    /// corbeille du partage. Nombreux d'un coup, ils sont retenus jusqu'à la décision de l'utilisateur.
    /// </summary>
    private void HoldSuspiciousLocalDeletions(List<RemoteDirectory> remoteDirs, List<RemoteEntry> remoteFiles, List<SyncAction> actions)
    {
        _heldLocal = [];
        HeldLocalDeletions = 0;
        var gone = new HashSet<Guid>();
        int goneFiles = 0;
        if (folder.CanWrite) // en lecture seule, rien n'est supprimé du partage : les éléments sont simplement remis
        {
            var localFiles = local.Enumerate();
            var localIds = localFiles.Where(f => f.FileId is not null).Select(f => f.FileId!.Value).ToHashSet();
            var localNames = new HashSet<string>(localFiles.Where(f => f.FileId is null).Select(f => f.Name), FolderPaths.Comparer);
            var localDirIds = local.EnumerateDirectories().Where(d => d.DirId is not null).Select(d => d.DirId!.Value).ToHashSet();
            var rFiles = remoteFiles.GroupBy(f => f.FileId).ToDictionary(g => g.Key, g => g.First());
            var rDirs = remoteDirs.GroupBy(d => d.DirId).ToDictionary(g => g.Key, g => g.First());
            foreach (var item in state.Items.Values)
                if (!localIds.Contains(item.FileId) && !localNames.Contains(item.Name) && !LocallyUnreadable(item.Name)
                    && rFiles.TryGetValue(item.FileId, out var r) && r.VersionTag == item.BaseTag)
                    gone.Add(item.FileId);
            goneFiles = gone.Count;
            foreach (var d in state.Directories.Values)
                if (!localDirIds.Contains(d.DirId) && !LocallyUnreadable(d.Path) && rDirs.TryGetValue(d.DirId, out var rd)
                    && rd.VersionTag == d.BaseTag && string.Equals(rd.Path, d.Path, StringComparison.Ordinal))
                    gone.Add(d.DirId);
        }
        // Seuls les fichiers comptent pour décider (supprimer un petit sous-dossier ne demande rien) ; les sous-dossiers
        // disparus suivent la décision.
        int known = state.Items.Count;
        if (goneFiles < MassDeletionMin || (goneFiles < MassDeletionAlways && goneFiles * 5 < known))
        {
            ConfirmLocalMassDeletion = RestoreLocalMassDeletion = false;
            return;
        }
        if (RestoreLocalMassDeletion)
        {
            RestoreLocalMassDeletion = ConfirmLocalMassDeletion = false;
            // Oubliés, ils sont recréés depuis le partage par ce même passage, comme des nouveautés.
            foreach (var id in gone) { state.Items.Remove(id); state.Directories.Remove(id); }
            actions.Add(new(SyncActionKind.Skipped, "", $"{gone.Count} élément(s) supprimé(s) sur ce poste : remis depuis le partage à la demande de l'utilisateur"));
            return;
        }
        if (ConfirmLocalMassDeletion)
        {
            ConfirmLocalMassDeletion = false;
            actions.Add(new(SyncActionKind.Skipped, "", $"{gone.Count} suppression(s) faites sur ce poste, confirmées : mises dans la corbeille du partage"));
            return;
        }
        _heldLocal = gone;
        HeldLocalDeletions = gone.Count;
        actions.Add(new(SyncActionKind.Error, "", $"{gone.Count} élément(s) ont disparu de ce poste. "
            + "Ils restent sur le partage, pour tout le monde, tant que vous n'avez pas confirmé."));
    }

    /// <summary>Retenu par le garde-fou, directement ou parce que rangé dans un sous-dossier retenu.</summary>
    private bool Held(Guid id, string path)
    {
        if (_held.Count == 0) return false;
        if (_held.Contains(id)) return true;
        return state.Directories.Values.Any(d => _held.Contains(d.DirId) && FolderPaths.IsUnder(path, d.Path) && !FolderPaths.Same(path, d.Path));
    }

    /// <summary>
    /// Élément présent sur le partage mais refusé à la lecture (ou rangé dans un sous-dossier refusé) : ce n'est pas une suppression.
    /// </summary>
    private bool Rejected(Guid id, string path)
    {
        var bad = folder.Unreadable;
        if (bad.Count == 0) return false;
        if (bad.Contains(id)) return true;
        return state.Directories.Values.Any(d => bad.Contains(d.DirId) && FolderPaths.IsUnder(path, d.Path) && !FolderPaths.Same(path, d.Path));
    }

    /// <summary>
    /// Un membre retiré garde les anciennes clés : il pourrait déposer un fichier chiffré avec une ancienne version de clé.
    /// Une nouveauté écrite avec une version de clé dépassée par quelqu'un qui n'a plus le droit d'écrire est refusée.
    /// </summary>
    private string? StaleWriter(RemoteEntry r)
    {
        var current = folder.Journal.Current;
        if (r.KeyVersion >= current.KeyVersion) return null;
        if (r.AuthorSid is not null && Keys.RoleExtensions.CanWrite(current.Member(r.AuthorSid)?.Role ?? Keys.Role.Reader)) return null;
        return $"refusé : écrit avec une ancienne clé (v{r.KeyVersion}) par {r.AuthorSid ?? "un auteur inconnu"}, qui n'a plus le droit d'écrire";
    }

    // ---------- Rejeu d'une ancienne version (audit du 30/11, M5) ----------

    private readonly HashSet<Guid> _replayed = [];

    private IReadOnlyCollection<Guid> _replayedSeen = [];

    /// <summary>
    /// Fichiers dont le partage présente une version plus ancienne que celle déjà acceptée (dernier passage).
    /// Pendant un passage (qui peut durer longtemps, par exemple quand un dossier devient disponible hors ligne et que tout
    /// son contenu est téléchargé), on n'attend pas : on rend la liste du dernier passage terminé. L'interface lit cette
    /// liste pour construire le menu de l'icône, et elle restait figée jusqu'à la fin du passage.
    /// </summary>
    public IReadOnlyCollection<Guid> ReplayedFiles
    {
        get
        {
            if (!Monitor.TryEnter(_gate)) return Volatile.Read(ref _replayedSeen);
            try { return _replayedSeen = _replayed.ToList(); }
            finally { Monitor.Exit(_gate); }
        }
    }

    /// <summary>Le dossier consulte l'état du poste pour refuser une version plus ancienne à l'ouverture.</summary>
    private void Hook() => folder.KnownRevision ??= id => state.Items.TryGetValue(id, out var i) ? i.Revision : null;

    private static string? Replayed(SyncItem item, RemoteEntry r) =>
        item.Revision is { } known && (r.Revision ?? 0) < known
            ? $"version plus ancienne remise sur le partage hors d'Algosafe (n° {r.Revision ?? 0}, ce poste a déjà reçu le n° {known}) : refusée, la version de ce poste est conservée"
            : null;

    /// <summary>
    /// Une ancienne version a été remise sur le partage, et ce poste a la dernière (ou une modification faite dessus) :
    /// il la renvoie, ce qui annule le rejeu pour tout le monde. Rien n'est fait pour un lecteur ou sans copie locale.
    /// </summary>
    private bool PutBack(SyncItem item, LocalFile? lf, RemoteEntry r, List<SyncAction> actions)
    {
        if (!folder.CanWrite || lf is not { IsHydrated: true, InUse: false } || lf.FileId != item.FileId) return false;
        if (item.LocalHash is null) return false; // copie dont le poste ne connaît pas la provenance
        using var s = local.OpenRead(lf.Name);
        var (entry, hash) = Upload(lf.Name, s, lf.LastWrite, item.FileId, r.VersionTag);
        item.BaseTag = entry.VersionTag;
        item.Saw(entry);
        item.ContentTag = null;
        item.LocalHash = hash;
        local.MarkInSync(lf.Name, entry);
        actions.Add(new(SyncActionKind.Uploaded, entry.Name, "version plus ancienne remise sur le partage hors d'Algosafe : la version de ce poste est renvoyée"));
        return true;
    }

    /// <summary>
    /// Décision de l'utilisateur (serveur restauré depuis une sauvegarde, par exemple) : accepter les versions plus
    /// anciennes refusées au dernier passage. Elles seront reprises au passage suivant.
    /// </summary>
    public int AcceptOlderVersions()
    {
        lock (_gate)
        {
            int n = 0;
            foreach (var id in _replayed)
                if (state.Items.TryGetValue(id, out var item)) { item.Revision = null; n++; }
            _replayed.Clear();
            return n;
        }
    }

    private bool LocallyModified(SyncItem item, LocalFile lf)
    {
        if (!lf.IsHydrated) return false;
        if (_modifiedThisPass.TryGetValue(item.FileId, out var known) && known.Id == lf.FileId && known.LastWrite == lf.LastWrite && known.Length == lf.Length)
            return known.Modified;
        if (lf.FileId is null) return true; // l'application a remplacé l'espace réservé par un nouveau fichier (Office)
        if (item.LocalHash is null) ApplyHydrated(); // ouvert pendant ce passage
        if (item.LocalHash is null) return true;
        bool modified;
        using (var s = local.OpenRead(lf.Name)) modified = HashOf(s) != item.LocalHash;
        _modifiedThisPass[item.FileId] = (modified, lf.FileId, lf.LastWrite, lf.Length);
        return modified;
    }

    /// <summary>
    /// Fichiers connus, encore sur le partage à la version connue, modifiés sur ce poste. Nombreux d'un coup (rançongiciel ?),
    /// ils ne sont pas envoyés tant que l'utilisateur n'a pas choisi.
    /// </summary>
    private void HoldMassModifications(List<RemoteEntry> remoteFiles, List<SyncAction> actions)
    {
        _heldModified = [];
        HeldModifications = 0;
        if (!folder.CanWrite) { ConfirmModifications = RevertModifications = false; return; }
        var rFiles = remoteFiles.GroupBy(f => f.FileId).ToDictionary(g => g.Key, g => g.First());
        var byId = new Dictionary<Guid, LocalFile>();
        // Fichier sans identifiant sous un nom connu : l'espace réservé a été remplacé par un nouveau fichier (application, rançongiciel).
        var plainByName = new Dictionary<string, LocalFile>(FolderPaths.Comparer);
        foreach (var f in local.Enumerate())
            if (f.FileId is { } id) byId.TryAdd(id, f); else plainByName.TryAdd(f.Name, f);
        var modified = new List<(SyncItem Item, LocalFile File, RemoteEntry Remote)>();
        foreach (var item in state.Items.Values)
        {
            if ((!byId.TryGetValue(item.FileId, out var lf) && !plainByName.TryGetValue(item.Name, out lf)) || lf.InUse || !lf.IsHydrated || IsIgnored(lf.Name)) continue;
            if (!rFiles.TryGetValue(item.FileId, out var r) || r.VersionTag != item.BaseTag) continue;
            try { if (lf.FileId is null ? ReplacedByOtherContent(item, lf) : LocallyModified(item, lf)) modified.Add((item, lf, r)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        int n = modified.Count;
        if (n < MassModificationMin || (n < MassModificationAlways && n * 5 < state.Items.Count))
        {
            ConfirmModifications = RevertModifications = false;
            return;
        }
        if (ConfirmModifications)
        {
            ConfirmModifications = RevertModifications = false;
            actions.Add(new(SyncActionKind.Skipped, "", $"{n} fichier(s) modifiés sur ce poste d'un coup, confirmés : envoyés"));
            return;
        }
        if (RevertModifications)
        {
            RevertModifications = false;
            var aside = AsideDirectory is null ? null : Path.Combine(AsideDirectory, _clock.GetLocalNow().ToString("yyyy-MM-dd HH'h'mm'm'ss", System.Globalization.CultureInfo.InvariantCulture));
            int done = 0;
            foreach (var (item, lf, r) in modified)
            {
                try
                {
                    if (aside is not null)
                    {
                        var target = Path.Combine(aside, lf.Name.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        using (var src = local.OpenRead(lf.Name))
                        using (var dst = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                            src.CopyTo(dst);
                    }
                    if (ChangedSince(lf)) throw new IOException(ChangedDuringPass);
                    local.ReplacePlaceholder(lf.Name, r);
                    Reset(item, r);
                    _modifiedThisPass.Remove(item.FileId);
                    done++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    actions.Add(new(SyncActionKind.Error, lf.Name, ex.Message));
                }
            }
            actions.Add(new(SyncActionKind.Skipped, "", $"{done} fichier(s) modifiés sur ce poste d'un coup : version du partage remise"
                + (aside is null ? "" : $", fichiers du poste mis de côté dans {aside}")));
            return;
        }
        _heldModified = modified.Select(m => m.Item.FileId).ToHashSet();
        HeldModifications = n;
        actions.Add(new(SyncActionKind.Error, "", $"{n} fichier(s) ont été modifiés sur ce poste d'un coup (rançongiciel ?). "
            + "Ils ne sont pas envoyés sur le partage tant que vous n'avez pas confirmé."));
    }

    /// <summary>
    /// Fichier ordinaire à la place d'un espace réservé : son contenu est-il un autre que celui que ce poste avait ? (Un
    /// dossier retiré puis remis laisse des fichiers ordinaires au contenu inchangé : rien de suspect.)
    /// </summary>
    private bool ReplacedByOtherContent(SyncItem item, LocalFile lf)
    {
        if (item.LocalHash is null) return true;
        using var s = local.OpenRead(lf.Name);
        return HashOf(s) != item.LocalHash;
    }

    private (RemoteEntry Entry, string Hash) Upload(string name, Stream content, DateTimeOffset modified, Guid? id, string? expectedTag, FileMarks? marks = null)
    {
        // Le fichier est lu une seule fois, en flux : l'empreinte se calcule pendant le chiffrement.
        _activity.Transfer(SyncTransfer.Sending, name, content.CanSeek ? content.Length : 0);
        using var hashing = new Crypto.HashingReadStream(new ProgressReadStream(content, _activity.Add));
        var entry = folder.Write(name, hashing, modified, id, expectedTag, marks);
        return (entry, Convert.ToHexString(hashing.Hash()));
    }

    private void UploadConflictCopy(string localName, List<SyncAction> actions)
    {
        if (!folder.CanWrite)
        {
            KeepLocalCopy(localName, actions);
            return;
        }
        var conflictName = ConflictName(localName, userLabel, _clock.GetLocalNow());
        using var s = local.OpenRead(localName);
        Upload(conflictName, s, _clock.GetUtcNow(), null, null);
        actions.Add(new(SyncActionKind.Conflict, localName, T($"votre version est enregistrée sous « {FolderPaths.Leaf(conflictName)} »", $"your version is saved as \"{FolderPaths.Leaf(conflictName)}\"")));
    }

    /// <summary>
    /// Lecture seule : la version modifiée sur ce poste ne peut pas être envoyée. Plutôt que de l'effacer, elle est
    /// gardée sur ce poste seulement, en fichier ordinaire « nom (conflit …) », avant que le fichier ne soit remplacé ou retiré.
    /// </summary>
    private void KeepLocalCopy(string localName, List<SyncAction> actions)
    {
        var names = new HashSet<string>(local.Enumerate().Select(f => f.Name), FolderPaths.Comparer);
        var copy = ConflictName(localName, userLabel, _clock.GetLocalNow());
        var stem = FolderPaths.Combine(FolderPaths.Parent(copy), Path.GetFileNameWithoutExtension(FolderPaths.Leaf(copy)));
        var ext = Path.GetExtension(copy);
        for (int i = 2; names.Contains(copy); i++) copy = $"{stem} {i}{ext}";
        local.CopyToPlain(localName, copy);
        actions.Add(new(SyncActionKind.Conflict, localName, T($"lecture seule : votre version est gardée sur ce poste seulement, sous « {FolderPaths.Leaf(copy)} » (non envoyée)",
            $"read-only: your version is kept on this PC only, as \"{FolderPaths.Leaf(copy)}\" (not sent)")));
    }

    /// <summary>« nom (conflit Utilisateur date).ext », dans le même sous-dossier.</summary>
    public static string ConflictName(string path, string user, DateTimeOffset when)
    {
        var leaf = FolderPaths.Leaf(path);
        var ext = Path.GetExtension(leaf);
        var stem = Path.GetFileNameWithoutExtension(leaf);
        return FolderPaths.Combine(FolderPaths.Parent(path), $"{stem} (conflit {user} {when:yyyy-MM-dd HH'h'mm}){ext}");
    }

    private SyncItem Item(Guid id, string name)
    {
        if (!state.Items.TryGetValue(id, out var item))
            state.Items[id] = item = new SyncItem { FileId = id, Name = name };
        return item;
    }

    private static void Reset(SyncItem item, RemoteEntry r)
    {
        item.Name = r.Name;
        item.BaseTag = r.VersionTag;
        item.Saw(r);
        item.ContentTag = null;
        item.LocalHash = null;
        item.HydratedAt = null;
        item.Marks = null;
    }

    private static string HashOf(Stream s) => Convert.ToHexString(SHA256.HashData(s));

    /// <summary>Calcule l'empreinte de ce qui est écrit, au passage.</summary>
    private sealed class HashingStream(Stream inner) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public string Hash() => Convert.ToHexString(_hash.GetHashAndReset());
        public override void Write(byte[] buffer, int offset, int count) { _hash.AppendData(buffer, offset, count); inner.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { _hash.AppendData(buffer); inner.Write(buffer); }
        public override void Flush() => inner.Flush();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _hash.Dispose(); base.Dispose(disposing); }
    }
}
