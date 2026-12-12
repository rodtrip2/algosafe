using Algosafe.Core.Diagnostics;
using System.Security.AccessControl;
using System.Text.Json;
using Algosafe.Agent.CloudFiles;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;
using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>Un dossier du partage relié à un dossier local de l'utilisateur.</summary>
public sealed record FolderLink(string SharePath, string LocalName)
{
    /// <summary>Identifiant du dossier, retenu pour pouvoir démarrer sans le partage (hors ligne).</summary>
    public Guid? FolderId { get; set; }
    /// <summary>Disponible hors ligne : tous les fichiers restent déchiffrés sur le poste (7 jours au plus sans partage).</summary>
    public bool Offline { get; set; }
    /// <summary>Durée sans contact avec le partage avant d'effacer les copies en clair : 7 jours par défaut, 14 ou 30 ; 0 = sans limite.</summary>
    public int? OfflineDays { get; set; }
    /// <summary>
    /// Mode parano (facultatif) : aucune copie en clair gardée sur le poste. Un fichier est déchiffré à l'ouverture et
    /// effacé 2 minutes après sa fermeture ; « disponible hors ligne » garde une copie chiffrée des .sec à la place.
    /// </summary>
    public bool Paranoid { get; set; }
    /// <summary>Liste des services retenue (et épinglée) à l'ajout du dossier, si elle n'est pas juste à côté de lui (0.19.3).</summary>
    public string? Services { get; set; }
    /// <summary>Annuaire retenu à l'ajout du dossier, s'il n'est pas juste à côté de lui (0.19.3).</summary>
    public string? Directory { get; set; }
    /// <summary>
    /// Dernier nom du dossier vu par ce poste (0.37.0) : le nom signé dans le journal, sinon celui du dossier du partage.
    /// La copie locale suit un renommage tant que son nom est celui-ci (pas de « nom sur ce poste » choisi à part).
    /// </summary>
    public string? LastName { get; set; }

    /// <summary>Copie chiffrée du dossier sur le poste (mode parano et disponible hors ligne).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string MirrorPath => Path.Combine(AgentConfig.AppData, "copie-chiffree", (FolderId ?? Guid.Empty).ToString());

    /// <summary>Efface la copie chiffrée (dossier retiré du poste, désinstallation).</summary>
    public void DeleteMirror() { try { EncryptedMirror.Delete(MirrorPath); } catch (IOException) { } DeleteIndex(); }

    /// <summary>Index de recherche dans le contenu, chiffré, sur ce poste seulement (jamais en mode parano).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string IndexPath => Path.Combine(AgentConfig.AppData, "index", (FolderId ?? Guid.Empty) + ".idx");

    public bool DeleteIndex() => Algosafe.Core.Search.ContentIndex.Delete(IndexPath);

    /// <summary>Limite effective (null : sans limite).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public TimeSpan? OfflineLimit => OfflineDays switch { null => SyncEngine.OfflineLimit, 0 => null, var d => TimeSpan.FromDays(d.Value) };

    [System.Text.Json.Serialization.JsonIgnore] public string OfflineLabel => OfflineDays switch { null or 7 => T("7 jours", "7 days"), 0 => T("sans limite", "no limit"), var d => T($"{d} jours", $"{d} days") };
}

/// <summary>Réglages de l'agent, dans %LOCALAPPDATA%\Algosafe\agent.json.</summary>
public sealed class AgentConfig
{
    public List<FolderLink> Folders { get; set; } = [];
    /// <summary>Dossier local qui contient les dossiers synchronisés (par défaut %USERPROFILE%\Algosafe).</summary>
    public string? LocalRoot { get; set; }
    /// <summary>Annuaire des clés de signature, s'il n'est pas à côté des dossiers.</summary>
    public string? Directory { get; set; }
    /// <summary>Liste des services signée par le responsable des services, si elle n'est pas à côté des dossiers.</summary>
    public string? Services { get; set; }
    /// <summary>
    /// Dernière liste des services vérifiée sur ce poste, et son annuaire (0.20.0) : retenus même quand plus aucun dossier
    /// n'est relié, pour que « Services et responsables… » la retrouve (avant, elle n'était cherchée qu'à côté des dossiers).
    /// Simple mémoire du poste : contrairement à <see cref="Services"/>, elle ne remplace pas la liste trouvée près d'un dossier.
    /// </summary>
    public string? LastServices { get; set; }
    public string? LastDirectory { get; set; }
    /// <summary>Derniers réglages du parc suivis par ce poste (0.20.0) : retrouvés même sans dossier relié.</summary>
    public string? LastFleet { get; set; }
    /// <summary>Empreinte dont le code de certification a déjà été montré à l'ouverture (0.44.0) : une fois par clé.</summary>
    public string? CertificationCodeShown { get; set; }
    public int PurgeMinutes { get; set; } = 60;
    /// <summary>Dossier des mises à jour signées (par défaut « algosafe\mises-a-jour » à côté des dossiers).</summary>
    public string? Updates { get; set; }
    /// <summary>Disque de sauvegarde (par ex. « E:\\ ») : sauvegarde quotidienne dès qu'il est branché.</summary>
    public string? Backup { get; set; }
    /// <summary>Réglages du parc signés par les installateurs, s'ils ne sont pas à côté des dossiers.</summary>
    public string? Fleet { get; set; }
    /// <summary>
    /// Dossiers des autres postes de la personne déjà proposés sur ce poste (0.32.0), pour ne pas reposer la question à
    /// chaque démarrage : liste triée des chemins du partage.
    /// </summary>
    public string? RoamingOffered { get; set; }

    public static string AppData => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Algosafe");
    public static string ConfigPath => Path.Combine(AppData, "agent.json");
    public string Root => LocalRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Algosafe");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static AgentConfig Load() =>
        File.Exists(ConfigPath) ? JsonSerializer.Deserialize<AgentConfig>(File.ReadAllText(ConfigPath), Options) ?? new() : new();

    public void Save()
    {
        System.IO.Directory.CreateDirectory(AppData);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, Options));
    }
}

/// <summary>
/// Fait vivre un dossier : racine Cloud Files, moteur de synchronisation, passages périodiques
/// (toutes les minutes) et déclenchés par les changements locaux ou sur le partage.
/// Si le partage est injoignable, les fichiers disponibles hors ligne restent utilisables ; l'agent réessaie
/// chaque minute et efface les copies en clair après 7 jours sans partage.
/// </summary>
internal sealed class FolderAgent : IDisposable
{
    private readonly FolderLink _link;
    private readonly AgentConfig _config;
    private readonly IMemberKeyProtector _protector;
    private readonly IdentityStore _identities;
    private readonly CloudFilesView _view;
    private readonly SyncState _state;
    private readonly SyncRoot _root;
    private readonly string _statePath;
    /// <summary>Versions de fichiers déjà vues valides par ce poste (pour rechiffrer après un retrait).</summary>
    private readonly KnownVersions? _known;
    private readonly Action<string> _log;
    private readonly System.Threading.Timer _timer;
    private readonly System.Threading.Timer _debounce;
    private readonly FileSystemWatcher _localWatcher;
    private readonly object _syncLock = new();
    private readonly string _servicesPath;
    /// <summary>Faux si la liste a été trouvée par recherche (dossier parent, autre dossier relié) : elle n'est alors suivie que déjà épinglée.</summary>
    private readonly bool _servicesChosen;
    private ServiceDirectory? _services;
    private string? _servicesWarning;
    private SecureFolder? _folder;
    private SyncEngine? _engine;
    private FileSystemWatcher? _shareWatcher;
    /// <summary>Mode parano sans partage : moteur de lecture seule sur la copie chiffrée, pour ouvrir les fichiers.</summary>
    private SecureFolder? _mirrorFolder;
    private SyncEngine? _mirrorEngine;
    private readonly object _mirrorLock = new();

    public string LocalPath { get; }

    /// <summary>
    /// Dossier à ouvrir dans l'Explorateur : le dossier créé sur le partage lui-même quand il est transparent (il montre
    /// alors les fichiers en clair), sinon la copie locale. Partage injoignable : la copie locale, sans attendre le réseau.
    /// </summary>
    public string ExplorerPath => ShareRedirect.Enabled && (IsOpen || LastSync is null) && ShareRedirect.IsApplied(_link.SharePath) ? _link.SharePath : LocalPath;

    public string Name => _link.LocalName;

    /// <summary>Nom du dossier : signé dans le journal par un administrateur, sinon le dernier connu sur ce poste.</summary>
    public string FolderName => _folder?.Journal.Current.Name ?? _link.LastName ?? ShareLeaf;
    private string ShareLeaf => Path.GetFileName(_link.SharePath.TrimEnd('\\', '/'));

    /// <summary>Changement d'emplacement à faire par l'appelant, agent arrêté : dossier renommé ou retrouvé ailleurs sur le partage.</summary>
    /// <param name="SharePath">Dossier du partage à suivre désormais.</param>
    /// <param name="MoveShare">Vrai : renommer le dossier du partage en <paramref name="SharePath"/> (agent d'un administrateur).</param>
    /// <param name="LocalName">Nom voulu pour la copie locale.</param>
    /// <param name="FolderName">Nom du dossier à retenir (<see cref="FolderLink.LastName"/>) une fois la copie locale renommée.</param>
    public sealed record Relocation(string SharePath, bool MoveShare, string LocalName, string FolderName);

    /// <summary>Le dossier doit changer d'emplacement (voir <see cref="Relocation"/>).</summary>
    public event Action<FolderAgent, Relocation>? RelocationNeeded;
    private DateTimeOffset _relocateAfter;
    /// <summary>Renommage demandé sur ce poste (pas un renommage à la main à annuler).</summary>
    private bool _renaming;

    /// <summary>
    /// Renommer le dossier (administrateurs) : le nom est signé dans le journal ; le dossier du partage et la copie locale
    /// sont renommés juste après par <see cref="RelocationNeeded"/>, ou plus tard si un fichier y est ouvert.
    /// </summary>
    public void Rename(string name)
    {
        lock (_syncLock)
        {
            if (_folder is null) throw new IOException(T("Le partage est injoignable.", "The share is unreachable."));
            Access().Rename(name);
            SyncRemote(force: true);
            _relocateAfter = default;
            _renaming = true;
            try { Run(); } // passage complet : les changements locaux partent avant que le dossier soit arrêté pour être renommé
            finally { _renaming = false; }
        }
    }

    /// <summary>
    /// Emplacement signé (0.39.0) : un dossier déplacé sans Algosafe n'est pas synchronisé. Une personne autorisée le
    /// remet à son emplacement signé (comme pour un nom), ou confirme le nouvel emplacement (menu, ou changement
    /// d'emplacement fait à la main sur ce poste) ; les autres attendent. Vrai : passage arrêté là.
    /// </summary>
    private bool CheckPlace()
    {
        var folder = _folder!;
        var record = folder.Journal.Current;
        if (record.Location is not { } signed || PlaceHere is not { } here || FolderLocation.Same(here, signed))
        {
            PlaceRefused = false;
            ConfirmPlaceOnNextRun = false;
            return false;
        }
        if (CanMove && ConfirmPlaceOnNextRun)
        {
            ConfirmPlaceOnNextRun = false;
            Access().Move(here);
            RefreshIfJournalChanged();
            _log("Nouvel emplacement du dossier confirmé (signé dans le journal) : " + here);
            PlaceRefused = false;
            return false;
        }
        HasProblem = true;
        PlaceRefused = true;
        if (CanMove && DateTimeOffset.UtcNow >= _relocateAfter
            && FolderLocation.PathFor(Places.Resolve(_link.SharePath), signed, Places.Roots()) is { } back && CanMoveBack(back))
        {
            _relocateAfter = DateTimeOffset.UtcNow.AddMinutes(15);
            LastStatus = T("déplacé sans Algosafe : remis à son emplacement", "moved without Algosafe: put back in its place");
            _log($"Dossier déplacé sans Algosafe ({here}, emplacement signé : {signed}) : remis en place.");
            Notify?.Invoke(T("Dossier déplacé sans Algosafe", "Folder moved without Algosafe"),
                T($"« {Name} » a été déplacé sur le partage sans passer par Algosafe. Vous pouvez le déplacer : Algosafe le remet à sa place. Pour le déplacer, utilisez « Déplacer le dossier… ».",
                  $"\"{Name}\" was moved on the share without going through Algosafe. You can move it: Algosafe puts it back in its place. To move it, use \"Move the folder…\"."));
            RelocationNeeded?.Invoke(this, new Relocation(Places.SameFormAs(back, _link.SharePath), true, _link.LocalName, _link.LastName ?? ShareLeaf));
            return true;
        }
        LastStatus = CanMove
            ? T("déplacé sans Algosafe : confirmez ce nouvel emplacement ou remettez-le en place", "moved without Algosafe: confirm this new location or put it back")
            : T("déplacé sans autorisation : synchronisation suspendue (demandez à une personne autorisée)", "moved without permission: sync suspended (ask an allowed person)");
        if (!_placeWarned)
        {
            _placeWarned = true;
            _log($"Dossier hors de son emplacement signé ({here} au lieu de {signed}) : synchronisation suspendue.");
        }
        return true;
    }

    private bool _placeWarned;

    /// <summary>On peut remettre le dossier là : son dossier parent existe et la place est libre.</summary>
    private static bool CanMoveBack(string target)
    {
        try
        {
            var parent = Path.GetDirectoryName(target.TrimEnd('\\', '/'));
            return parent is not null && System.IO.Directory.Exists(parent) && !System.IO.Directory.Exists(target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Confirme l'emplacement actuel (personne autorisée) : signé dans le journal, les autres postes reprennent.</summary>
    public void ConfirmPlace()
    {
        lock (_syncLock)
        {
            if (_folder is null) throw new IOException(T("Le partage est injoignable.", "The share is unreachable."));
            if (PlaceHere is not { } here) throw new InvalidOperationException(T("L'emplacement de ce dossier n'est pas contrôlé (dossier local).", "This folder's location is not controlled (local folder)."));
            Access().Move(here);
            _log("Emplacement actuel confirmé : " + here);
            PlaceRefused = false;
            Run();
        }
    }

    /// <summary>
    /// Déplace le dossier dans <paramref name="destinationParent"/> (personne autorisée, même serveur ou même stockage) :
    /// l'emplacement est signé si le dossier en a déjà un ou une règle, puis le dossier est déplacé par l'agent ; un
    /// renvoi laissé dans l'ancien dossier parent aide les autres postes à le retrouver.
    /// </summary>
    public void MoveTo(string destinationParent)
    {
        lock (_syncLock)
        {
            if (_folder is null) throw new IOException(T("Le partage est injoignable.", "The share is unreachable."));
            if (!CanMove) throw new UnauthorizedAccessException(T("Vous n'êtes pas autorisé à déplacer ce dossier.", "You are not allowed to move this folder."));
            var from = Places.Resolve(_link.SharePath);
            var parent = Places.Resolve(destinationParent).TrimEnd('\\', '/');
            var target = Path.Combine(parent, ShareLeaf);
            if (FolderRelocation.SamePath(target, from)) throw new InvalidOperationException(T("Le dossier est déjà là.", "The folder is already there."));
            if (System.IO.Directory.Exists(target)) throw new IOException(T("Un dossier de ce nom existe déjà à cet endroit.", "A folder with this name already exists there."));
            if (target.StartsWith(from.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(T("Impossible de déplacer le dossier dans lui-même.", "Cannot move the folder into itself."));
            if (!string.Equals(Path.GetPathRoot(target), Path.GetPathRoot(from), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(T("Algosafe ne déplace un dossier que sur le même partage. Pour un autre partage ou serveur : faites-le déplacer (service informatique), puis « Changer l'emplacement réseau… ».",
                    "Algosafe only moves a folder within the same share. For another share or server: have it moved (IT department), then \"Change network location…\"."));
            var record = _folder.Journal.Current;
            if (record.Location is not null || record.MoveControl is not null)
            {
                var key = Places.KeyOf(target) ?? throw new InvalidOperationException(T("Cet emplacement n'est pas contrôlable (dossier local).", "This location cannot be controlled (local folder)."));
                if (!FolderLocation.Same(key, record.Location)) { Access().Move(key); RefreshIfJournalChanged(); }
            }
            SyncRemote(force: true);
            try
            {
                var hints = Path.Combine(Path.GetDirectoryName(from.TrimEnd('\\', '/'))!, MoveHints);
                var dir = System.IO.Directory.CreateDirectory(hints);
                dir.Attributes |= FileAttributes.Hidden;
                File.WriteAllText(Path.Combine(hints, _link.FolderId + ".txt"), target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Renvoi vers le nouvel emplacement non écrit : " + ex.Message); }
            _log($"Dossier déplacé par Algosafe : {from} → {target}");
            _relocateAfter = default;
            RelocationNeeded?.Invoke(this, new Relocation(Places.SameFormAs(target, _link.SharePath), true, _link.LocalName, _link.LastName ?? ShareLeaf));
        }
    }

    /// <summary>Qui peut renommer ou déplacer (propriétaire) ; l'emplacement actuel est fixé s'il ne l'est pas encore.</summary>
    public void SetMoveControl(string control, IReadOnlyList<string>? movers)
    {
        lock (_syncLock)
        {
            if (_folder is null) throw new IOException(T("Le partage est injoignable.", "The share is unreachable."));
            if (FleetMoveControl is { } fleet && !FolderKeys.AtLeastAsStrict(control, fleet))
                throw new InvalidOperationException(T("L'installateur du parc impose une règle plus stricte.", "The fleet installer enforces a stricter rule."));
            Access().SetMoveControl(control, movers, _folder.Journal.Current.Location is null ? PlaceHere : null);
            SyncRemote(force: true);
            Run();
        }
    }

    /// <summary>Dossier caché des renvois laissés par « Déplacer le dossier… » dans l'ancien dossier parent.</summary>
    public const string MoveHints = ".algosafe-deplacements";

    /// <summary>
    /// Règle du parc (0.39.0) : l'agent du propriétaire l'inscrit dans le dossier, avec son emplacement actuel, si le
    /// dossier n'a pas encore d'emplacement ou une règle moins stricte. Une fois par démarrage au plus en cas d'échec.
    /// </summary>
    private void ApplyFleetMoveControl()
    {
        if (_fleetControlTried || FleetMoveControl is not { } fleet || !IsOwner) return;
        var record = _folder!.Journal.Current;
        var current = FolderKeys.MoveControlOf(record);
        bool stricter = !FolderKeys.AtLeastAsStrict(current, fleet);
        if (!stricter && record.Location is not null) return;
        var here = PlaceHere;
        if (!stricter && here is null) return; // rien à fixer : dossier local
        _fleetControlTried = true;
        try
        {
            var control = stricter ? fleet : current;
            Access().SetMoveControl(control, control == FolderKeys.MoveByDesignated ? record.Movers : null, record.Location is null ? here : null);
            _log($"Règle du parc inscrite dans le dossier : renommer ou déplacer = {control}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or InvalidDataException)
        {
            _log("Règle du parc non inscrite dans le dossier : " + ex.Message);
        }
    }

    private bool _fleetControlTried;

    /// <summary>
    /// Suit le nom signé : l'agent d'un administrateur renomme le dossier du partage ; chaque poste renomme sa copie
    /// locale si elle portait l'ancien nom. Un échec (fichier ouvert) est retenté un quart d'heure plus tard.
    /// </summary>
    private void CheckName()
    {
        var folder = _folder;
        if (folder is null) return;
        var signed = folder.Journal.Current.Name;
        var last = _link.LastName ?? ShareLeaf;
        // Seul un nom signé par un administrateur compte. Un dossier renommé à la main sur le partage (Explorateur du
        // serveur, autre poste) est suivi à son nouvel emplacement, mais garde son nom partout : l'agent d'un
        // administrateur lui redonne son nom (le nom signé, sinon le dernier connu).
        var name = signed ?? last;
        bool moveShare = !string.Equals(ShareLeaf, name, StringComparison.Ordinal) && CanMove && RemoteShares.For(_link.SharePath) is null;
        bool renamed = !string.Equals(name, last, StringComparison.Ordinal);
        if (!moveShare && !renamed) return;
        if (DateTimeOffset.UtcNow < _relocateAfter) return;
        _relocateAfter = DateTimeOffset.UtcNow.AddMinutes(15);
        bool follows = string.Equals(_link.LocalName, last, StringComparison.OrdinalIgnoreCase);
        var share = moveShare ? Path.Combine(Path.GetDirectoryName(_link.SharePath.TrimEnd('\\', '/'))!, name) : _link.SharePath;
        if (moveShare && !_renaming)
        {
            _log("Dossier du partage renommé à la main, sans signature : son nom lui est redonné.");
            Notify?.Invoke(T("Dossier renommé à la main sur le partage", "Folder renamed by hand on the share"),
                T($"« {ShareLeaf} » a été renommé sur le partage sans passer par Algosafe. Vous pouvez renommer ce dossier : Algosafe lui redonne son nom, « {name} ». Pour le renommer, utilisez « Renommer le dossier… ».",
                  $"\"{ShareLeaf}\" was renamed on the share without going through Algosafe. You can rename this folder: Algosafe gives it back its name, \"{name}\". To rename it, use \"Rename the folder…\"."));
        }
        if (renamed) _log(follows ? "Dossier renommé par un administrateur : la copie locale prend le nouveau nom." : "Dossier renommé par un administrateur (nom local choisi à part, gardé).");
        RelocationNeeded?.Invoke(this, new Relocation(share, moveShare, follows ? name : _link.LocalName, name));
    }

    /// <summary>
    /// Dossier du partage introuvable : renommé (par un administrateur, ou à la main) ou déplacé sur le partage (0.38.0) ?
    /// On le cherche par son identifiant : d'abord à côté (renommage), puis, au plus une fois par quart d'heure, sous
    /// l'ancien dossier parent, un niveau plus haut et à côté des autres dossiers reliés à ce poste. Une seule copie
    /// trouvée : elle est suivie, et son journal sera vérifié en entier à la réouverture. Plusieurs : rien n'est suivi,
    /// l'utilisateur choisit avec « Changer l'emplacement réseau… ».
    /// </summary>
    private bool FollowMovedShare()
    {
        try
        {
            if (_link.FolderId is not { } id || System.IO.Directory.Exists(_link.SharePath)) return false;
            var parent = Path.GetDirectoryName(_link.SharePath.TrimEnd('\\', '/'));
            // Renvoi laissé par « Déplacer le dossier… » (0.39.0) : simple indication, le dossier est vérifié à la réouverture.
            if (!string.IsNullOrEmpty(parent) && File.Exists(Path.Combine(parent, MoveHints, id + ".txt")))
            {
                var hinted = File.ReadAllText(Path.Combine(parent, MoveHints, id + ".txt")).Trim();
                if (hinted.Length > 0 && System.IO.Directory.Exists(hinted) && FolderJournal.FolderIdOnDisk(hinted) == id)
                {
                    _log("Dossier du partage retrouvé à l'emplacement où il a été déplacé : " + hinted);
                    RelocationNeeded?.Invoke(this, new Relocation(hinted, false, _link.LocalName, _link.LastName ?? ShareLeaf));
                    return true;
                }
            }
            if (!string.IsNullOrEmpty(parent) && System.IO.Directory.Exists(parent) && FolderJournal.FindById(parent, id) is { } renamed)
            {
                _log("Dossier du partage retrouvé sous un autre nom : " + Names.Of(Path.GetFileName(renamed)));
                RelocationNeeded?.Invoke(this, new Relocation(renamed, false, _link.LocalName, _link.LastName ?? ShareLeaf));
                return true;
            }
            if (DateTimeOffset.UtcNow - _lastMoveSearch < MoveSearchInterval) return false;
            _lastMoveSearch = DateTimeOffset.UtcNow;
            var places = MoveSearchPlaces(parent).ToList();
            if (places.Count == 0) return false;
            var found = ShareMove.FindById(places, id);
            if (found.Count > 1)
            {
                MovedCopies = found;
                _log($"Dossier du partage introuvable, {found.Count} copies trouvées ailleurs : à choisir avec « Changer l'emplacement réseau… ».");
                return false;
            }
            MovedCopies = [];
            if (found.Count == 0) return false;
            _log("Dossier du partage retrouvé à un autre emplacement : " + found[0]);
            RelocationNeeded?.Invoke(this, new Relocation(found[0], false, _link.LocalName, _link.LastName ?? ShareLeaf));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static readonly TimeSpan MoveSearchInterval = TimeSpan.FromMinutes(15);
    private DateTimeOffset _lastMoveSearch = DateTimeOffset.MinValue;

    /// <summary>
    /// Au dernier passage, le partage répondait (dossier parent présent) mais plus le dossier : il a sans doute été
    /// déplacé. Retenu par le passage de synchronisation pour ne pas interroger le réseau depuis l'interface.
    /// </summary>
    public bool ShareMissing { get; private set; }

    private bool CheckShareMissing()
    {
        try
        {
            var parent = Path.GetDirectoryName(_link.SharePath.TrimEnd('\\', '/'));
            return !System.IO.Directory.Exists(_link.SharePath) && !string.IsNullOrEmpty(parent) && System.IO.Directory.Exists(parent);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Copies du dossier trouvées ailleurs sur le partage quand il y en a plusieurs (sinon vide).</summary>
    public IReadOnlyList<string> MovedCopies { get; private set; } = [];

    /// <summary>Où chercher un dossier déplacé : ancien parent, son parent, et les parents des autres dossiers reliés (s'ils répondent).</summary>
    private IEnumerable<string> MoveSearchPlaces(string? parent)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrEmpty(parent))
        {
            candidates.Add(parent);
            if (Path.GetDirectoryName(parent) is { Length: > 0 } up && !IsShareRoot(up)) candidates.Add(up);
        }
        foreach (var f in _config.Folders)
            if (!ReferenceEquals(f, _link) && f.FolderId != _link.FolderId && Path.GetDirectoryName(f.SharePath.TrimEnd('\\', '/')) is { Length: > 0 } p)
                candidates.Add(p);
        foreach (var c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            bool exists;
            try { exists = System.IO.Directory.Exists(c); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { exists = false; }
            if (exists) yield return c;
        }
    }

    /// <summary>« \\serveur » seul n'est pas un dossier qu'on peut parcourir.</summary>
    private static bool IsShareRoot(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) && path.TrimEnd('\\').Count(c => c == '\\') <= 2;

    public DateTimeOffset? LastSync { get; private set; }
    /// <summary>État « à jour » (comparé par le diagnostic).</summary>
    public static string UpToDate => T("à jour", "up to date");

    public string LastStatus { get; private set; } = T("démarrage", "starting");
    /// <summary>Un problème mérite l'attention (icône d'alerte).</summary>
    public bool HasProblem { get; private set; }
    /// <summary>Avis d'utilisation des clés de récupération (administrateurs seulement), du plus ancien au plus récent.</summary>
    public IReadOnlyList<NoticeReport> Notices { get; private set; } = [];
    /// <summary>Le dossier est-il ouvert (journal vérifié) ? Sinon le rôle est inconnu.</summary>
    public bool IsOpen => _folder is not null;

    public bool IsAdmin => _folder?.Journal.Current.Member(_folder.MySid)?.Role.IsAdmin() == true;

    /// <summary>Propriétaire du dossier.</summary>
    public bool IsOwner => _folder?.Journal.Current.Member(_folder.MySid)?.Role == Role.Owner;

    /// <summary>Entrée courante du journal (null : dossier pas ouvert).</summary>
    public FolderKeyRecord? Current => _folder?.Journal.Current;

    /// <summary>
    /// Peut renommer ou déplacer le dossier (0.39.0) : la règle signée dans le dossier, et celle du parc si elle est plus
    /// stricte (en attendant que l'agent du propriétaire l'inscrive dans le dossier).
    /// </summary>
    public bool CanMove
    {
        get
        {
            var folder = _folder;
            if (folder is null || !FolderKeys.CanMove(folder.Journal.Current, folder.MySid)) return false;
            var role = folder.Journal.Current.Member(folder.MySid)!.Role;
            return FleetMoveControl switch
            {
                FolderKeys.MoveByOwner => role == Role.Owner,
                FolderKeys.MoveByAdmins => role.IsAdmin(),
                _ => true,
            };
        }
    }

    /// <summary>Règle du parc pour ce compte (null : chaque propriétaire choisit).</summary>
    public static string? FleetMoveControl =>
        Algosafe.Core.Fleet.FleetCache.Read().FolderMoveControl is { } v && (v == FolderKeys.MoveByOwner || v == FolderKeys.MoveByAdmins) ? v : null;

    /// <summary>
    /// Le dossier n'est pas à son emplacement signé (déplacé sans Algosafe) : la synchronisation est suspendue jusqu'à ce
    /// qu'une personne autorisée le remette en place ou confirme ce nouvel emplacement.
    /// </summary>
    public bool PlaceRefused { get; private set; }

    /// <summary>Emplacement de ce dossier, au sens du journal (null : chemin local ordinaire, non contrôlé).</summary>
    public string? PlaceHere => Places.KeyOf(_link.SharePath);

    /// <summary>Confirmer l'emplacement actuel au prochain passage (changement d'emplacement fait à la main sur ce poste).</summary>
    public bool ConfirmPlaceOnNextRun { get; set; }
    public event Action? StatusChanged;

    /// <summary>Modifications de la liste d'accès (fenêtre « Partager »), toujours sur le journal relu du partage.</summary>
    public FolderAccess Access() => new(() => SecureFolder.LoadJournal(_link.SharePath, PinStore.Default(), ServiceVersion),
        _protector, _identities) { BeforeNewKeyVersion = RememberBeforeNewKey, DomainRule = DomainRule };

    /// <summary>Règle « comptes du domaine seulement » qui s'applique à ce dossier (dossier de service, liste qui la porte), sinon null.</summary>
    public Algosafe.Core.Services.DomainRule? DomainRule =>
        _folder?.Journal.Current.Service is null ? null : _services?.Current.DomainOnly;

    /// <summary>
    /// Juste avant un retrait (ou un passage en lecteur) fait depuis ce poste : tout ce qui est sur le partage et que ce
    /// poste accepte est retenu, versions précédentes et corbeille comprises, pour être rechiffré ensuite.
    /// </summary>
    private void RememberBeforeNewKey()
    {
        try
        {
            var folder = _folder;
            if (folder is null || _known is null) return;
            int n = _known.Add(folder.AcceptedVersions());
            if (n > 0) _log($"Avant le changement de clé : {n} version(s) de fichiers retenue(s) pour le rechiffrement.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            _log("Versions à rechiffrer non retenues : " + ex.Message);
        }
    }

    /// <summary>Retient les versions actuelles de l'état de synchronisation (elles deviendront des versions précédentes).</summary>
    private void RememberCurrentVersions()
    {
        if (_known is null) return;
        var versions = new List<(Guid, string)>();
        foreach (var (id, item) in _state.Items)
        {
            if (item.BaseTag is { Length: > 0 } b) versions.Add((id, b));
            if (item.ContentTag is { Length: > 0 } c) versions.Add((id, c));
        }
        foreach (var (id, dir) in _state.Directories)
            if (dir.BaseTag is { Length: > 0 } b) versions.Add((id, b));
        _known.Add(versions);
    }

    /// <summary>
    /// Le journal du partage diffère de celui que ce poste a vérifié, et ne peut pas être complété tout seul : une entrée
    /// différente a été ajoutée après une restauration. Un administrateur choisit (<see cref="RestoreJournal"/>, <see cref="KeepShareJournal"/>).
    /// </summary>
    public bool JournalRepairNeeded { get; private set; }

    /// <summary>Ce poste peut-il proposer la réparation ? (son utilisateur est administrateur dans le journal qu'il a vérifié)</summary>
    public bool CanRepairJournal
    {
        get
        {
            if (_link.FolderId is not { } id) return false;
            var pins = PinStore.Default();
            if (!ChainCopies.CanRestore(pins, id.ToString())) return false;
            try
            {
                var last = ChainCopies.Copy(pins, id.ToString(), pins.LatestSeen(id.ToString())!.Value);
                return last is not null && FolderKeyRecord.FromJson(last).Member(MySid)?.Role.IsAdmin() == true;
            }
            catch (Exception ex) when (ex is IOException or JsonException) { return false; }
        }
    }

    /// <summary>Entrées du journal du partage qui diffèrent de celles vérifiées par ce poste (pour les montrer avant de choisir).</summary>
    public IReadOnlyList<FolderKeyRecord> DivergentJournalEntries()
    {
        if (_link.FolderId is not { } id) return [];
        return ChainCopies.DivergentEntries(PinStore.Default(), id.ToString(), FolderJournal.JournalDirectory(_link.SharePath))
            .Select(f => FolderKeyRecord.FromJson(File.ReadAllBytes(f))).ToList();
    }

    /// <summary>Remet sur le partage le journal vérifié par ce poste ; les entrées divergentes sont mises de côté et renvoyées.</summary>
    public IReadOnlyList<FolderKeyRecord> RestoreJournal()
    {
        if (!CanRepairJournal) throw new UnauthorizedAccessException(T("Seul un administrateur du dossier peut réparer le journal.", "Only a folder administrator can repair the journal."));
        lock (_syncLock)
        {
            var aside = SecureFolder.RestoreJournalFromThisPc(_link.SharePath, _link.FolderId!.Value, PinStore.Default(), ServiceVersion);
            _log($"Journal remis depuis ce poste : {aside.Count} entrée(s) du partage mise(s) de côté dans .algosafe\\journal-ecarte.");
            JournalRepairNeeded = false;
            Run();
            return aside;
        }
    }

    /// <summary>Accepte sur ce poste le journal du partage tel qu'il est (les entrées vérifiées en plus sont oubliées).</summary>
    public void KeepShareJournal()
    {
        if (!CanRepairJournal) throw new UnauthorizedAccessException(T("Seul un administrateur du dossier peut réparer le journal.", "Only a folder administrator can repair the journal."));
        lock (_syncLock)
        {
            PinStore.Default().ForgetLatest(_link.FolderId!.Value.ToString());
            _log("Journal du partage accepté tel quel sur ce poste (décision d'un administrateur).");
            JournalRepairNeeded = false;
            Run();
        }
    }

    public string MySid => _protector.CurrentUserSid;

    /// <summary>Instantané du dossier sur le disque de sauvegarde (journal relu sur le partage).</summary>
    public Algosafe.Core.Backup.BackupResult BackupTo(string disk, bool force = false, IProgress<Algosafe.Core.Text.WorkProgress>? progress = null)
    {
        var journal = SecureFolder.LoadJournal(_link.SharePath, PinStore.Default(), ServiceVersion);
        var lastResorts = _services?.Versions.Where(v => v.LastResort is not null).Select(v => v.LastResort!.PublicKey).ToList();
        var personal = Algosafe.Core.Backup.BackupStore.PersonalKeysOf(journal.Current, lastResorts);
        var result = Algosafe.Core.Backup.BackupStore.Backup(disk, _link.SharePath, journal, _protector, personal, force: force, progress: progress);
        try { Algosafe.Core.Backup.BackupStore.WriteMarker(_link.SharePath, MySid); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Trace de sauvegarde non écrite : " + ex.Message); }
        return result;
    }

    /// <summary>Conflits en attente de choix (copie « (conflit …) » à côté du fichier), vus au dernier passage.</summary>
    public IReadOnlyList<ConflictPair> Conflicts { get; private set; } = [];

    /// <summary>Résout un conflit sur le partage (garder sa version, ou celle du partage), puis synchronise.</summary>
    public void Resolve(ConflictPair pair, bool keepCopy)
    {
        lock (_syncLock)
        {
            if (_folder is null || !_folder.CanWrite) throw new UnauthorizedAccessException(T("Il faut le droit d'écrire dans ce dossier.", "You need the right to write in this folder."));
            if (keepCopy) Algosafe.Core.Sync.Conflicts.KeepCopy(_folder, pair); else Algosafe.Core.Sync.Conflicts.KeepShared(_folder, pair);
            _log($"Conflit résolu ({(keepCopy ? "copie gardée" : "version du partage gardée")}) : {Names.Of(pair.Original.Name)}");
            Run();
        }
    }

    /// <summary>Éléments disparus du partage hors Algosafe, gardés sur ce poste par le garde-fou (dernier passage).</summary>
    public int HeldDeletions => _engine?.HeldDeletions ?? 0;
    private int _heldNotified;

    /// <summary>L'utilisateur confirme que les suppressions faites hors Algosafe étaient voulues : elles s'appliquent sur ce poste.</summary>
    public void ConfirmDeletions()
    {
        lock (_syncLock)
        {
            if (_engine is null) return;
            _engine.ConfirmMassDeletion = true;
            _log($"Suppressions hors Algosafe confirmées par l'utilisateur ({HeldDeletions}).");
            Run();
        }
    }

    /// <summary>Fichiers dont le partage présente une version plus ancienne que celle déjà reçue (dernier passage).</summary>
    public int ReplayedFiles => _engine?.ReplayedFiles.Count ?? 0;
    private int _replayedNotified;

    /// <summary>L'utilisateur accepte les versions plus anciennes du partage (serveur restauré depuis une sauvegarde).</summary>
    public void AcceptOlderVersions()
    {
        lock (_syncLock)
        {
            if (_engine is null) return;
            _log($"Versions plus anciennes du partage acceptées par l'utilisateur ({_engine.AcceptOlderVersions()}).");
            Run();
        }
    }

    /// <summary>Fichiers déposés en clair sur le partage, vus au dernier contrôle.</summary>
    public IReadOnlyList<SecureFolder.PlainFile> PlainFiles { get; private set; } = [];
    public bool CanWrite => _folder?.CanWrite == true;
    private readonly HashSet<string> _rejectedSeen = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _plainSeen = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _lastPlainCheck = DateTimeOffset.MinValue;
    private DateTimeOffset _lastBackupWarning = DateTimeOffset.MinValue;

    /// <summary>
    /// Toutes les 10 minutes : un fichier déposé en clair sur le partage (sans passer par Algosafe) est lisible par
    /// quiconque a les droits du serveur ; on le signale aux membres.
    /// </summary>
    private void CheckPlainFiles()
    {
        if (_folder is null || DateTimeOffset.UtcNow - _lastPlainCheck < TimeSpan.FromMinutes(10)) return;
        _lastPlainCheck = DateTimeOffset.UtcNow;
        PlainFiles = _folder.FindPlainFiles();
        var fresh = PlainFiles.Where(p => _plainSeen.Add(p.PhysicalPath)).ToList();
        if (fresh.Count == 0) return;
        foreach (var p in fresh) _log("Fichier en clair sur le partage : " + Names.Of(p.PhysicalPath));
        Notify?.Invoke(T("Fichier en clair sur le partage", "Unencrypted file on the share"),
            $"{Name}: {string.Join(", ", fresh.Take(3).Select(p => p.LogicalPath))}{(fresh.Count > 3 ? T($" et {fresh.Count - 3} autre(s)", $" and {fresh.Count - 3} more") : "")}. "
            + (CanWrite ? T("Menu Algosafe > dossier > « Fichiers en clair » pour les chiffrer.", "Algosafe menu > folder > \"Unencrypted files\" to encrypt them.") : T("Prévenez un rédacteur du dossier.", "Tell an editor of the folder.")));
    }

    /// <summary>Identifiant sur le partage d'un fichier de ce dossier local (null s'il n'en fait pas partie ou n'est pas encore envoyé).</summary>
    public Guid? FileIdOf(string localPath)
    {
        var rel = Path.GetRelativePath(LocalPath, Path.GetFullPath(localPath));
        if (rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel)) return null;
        var name = rel.Replace('\\', '/');
        lock (_syncLock) return _folder?.List().FirstOrDefault(e => FolderPaths.Same(e.Name, name))?.FileId;
    }

    public List<FileVersion> Versions(Guid fileId)
    {
        lock (_syncLock) return _folder?.ListVersions(fileId) ?? [];
    }

    /// <summary>Remet une version précédente sur le partage (la version actuelle rejoint l'historique), puis synchronise.</summary>
    public void RestoreVersion(Guid fileId, FileVersion version)
    {
        lock (_syncLock)
        {
            if (_folder is null || !_folder.CanWrite) throw new UnauthorizedAccessException(T("Il faut le droit d'écrire dans ce dossier.", "You need the right to write in this folder."));
            var e = _folder.RestoreVersion(fileId, version);
            _log($"Version du {version.ReplacedAt.ToLocalTime():dd/MM/yyyy HH:mm} remise : {Names.Of(e.Name)}");
            Run();
        }
    }

    /// <summary>
    /// Vérifie toutes les signatures du dossier (fichiers, versions, corbeille, journal d'activité) sans rien modifier.
    /// Lit tout le contenu chiffré : à lancer hors du fil de l'interface. Null si le partage est injoignable.
    /// </summary>
    public SecureFolder.VerifyReport? Verify(IProgress<Algosafe.Core.Text.WorkProgress>? progress = null)
    {
        SecureFolder? folder;
        lock (_syncLock) folder = _folder;
        if (folder is null) return null;
        var r = folder.Verify(work: progress);
        _log($"Vérification complète : {r.Files} fichier(s), {r.Versions} version(s), {r.TrashFiles} en corbeille, {r.ActivityEntries} événement(s) ; {r.Problems.Count} problème(s).");
        foreach (var p in r.Problems) _log("  problème : " + p);
        return r;
    }

    /// <summary>Journal d'activité du dossier (administrateurs), du plus récent au plus ancien.</summary>
    public List<ActivityEntry> Activity(TimeSpan period, List<string>? rejected = null)
    {
        SecureFolder? folder;
        lock (_syncLock) folder = _folder;
        return folder?.ReadActivity(DateTimeOffset.UtcNow - period, rejected) ?? [];
    }

    /// <summary>Contenu de la corbeille du dossier (vide si le partage est injoignable).</summary>
    public List<TrashItem> Trash()
    {
        lock (_syncLock) return _folder?.ListTrash() ?? [];
    }

    /// <summary>Remet un élément de la corbeille sur le partage, puis synchronise : il réapparaît dans l'Explorateur.</summary>
    public string RestoreFromTrash(TrashItem item)
    {
        lock (_syncLock)
        {
            if (_folder is null || !_folder.CanWrite) throw new UnauthorizedAccessException(T("Il faut le droit d'écrire dans ce dossier.", "You need the right to write in this folder."));
            var path = _folder.RestoreFromTrash(item);
            _log($"Restauré depuis la corbeille : {Names.Of(path)}");
            Run();
            return path;
        }
    }

    /// <summary>
    /// Vide toute la corbeille du dossier (administrateurs) : les éléments sont effacés définitivement du partage.
    /// Renvoie le nombre d'éléments effacés.
    /// </summary>
    public int EmptyTrash()
    {
        lock (_syncLock)
        {
            if (_folder is null) throw new IOException(T("Le partage est injoignable.", "The share is unreachable."));
            if (!IsAdmin || !_folder.CanWrite) throw new UnauthorizedAccessException(T("Seuls les administrateurs du dossier vident sa corbeille.", "Only the folder's administrators can empty its recycle bin."));
            var n = _folder.PurgeTrash(TimeSpan.Zero);
            _log($"Corbeille vidée par l'utilisateur : {n} élément(s) effacé(s) définitivement.");
            return n;
        }
    }

    /// <summary>Identité de ce poste pour ce dossier (ouvre aussi les sauvegardes des dossiers personnels).</summary>
    internal IMemberKeyProtector Protector => _protector;

    /// <summary>Ce qui permet de récupérer le dossier si son propriétaire ou ses membres perdent leur compte.</summary>
    public sealed record RecoveryInfo(string? Service, IReadOnlyList<string> Labels, bool IsOwner, IReadOnlyList<string> OtherServices, string? ServicesProblem);

    /// <summary>Service du dossier, clés de récupération et services proposés pour un changement (null si le partage est injoignable).</summary>
    public RecoveryInfo? Recovery()
    {
        SecureFolder? folder;
        lock (_syncLock) folder = _folder;
        if (folder is null) return null;
        var current = folder.Journal.Current;
        var lastResorts = _services?.Versions.Where(v => v.LastResort is not null).Select(v => Convert.ToBase64String(v.LastResort!.PublicKey)).ToHashSet() ?? [];
        var labels = current.Recovery.Select(r => lastResorts.Contains(Convert.ToBase64String(r.PublicKey)) ? T($"{r.Label} (dernier recours)", $"{r.Label} (last resort)") : r.Label).ToList();
        var others = new List<string>();
        string? problem = null;
        if (current.Service is not null)
        {
            if (_services is null) problem = T("Liste des services introuvable, ou pas encore vérifiée sur ce poste (saisissez son empreinte dans « Réglages… »).", "Department list not found, or not yet checked on this PC (enter its fingerprint in \"Settings…\").");
            else
            {
                others = _services.Current.Services.Select(s => s.Name).Where(n => !string.Equals(n, current.Service, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
                if (_services.Current.Sequence <= (current.ServiceListSequence ?? 0))
                    problem = T("La liste des services n'a pas changé depuis le dernier rattachement de ce dossier : demandez au responsable des services de la mettre à jour (par exemple d'y ajouter le service voulu), puis recommencez.",
                                "The department list has not changed since this folder was last attached: ask the departments manager to update it (for example to add the wanted department), then try again.");
            }
        }
        return new RecoveryInfo(current.Service, labels, current.Member(folder.MySid)?.Role == Role.Owner, others, problem);
    }

    /// <summary>
    /// Rattache le dossier à un autre service (propriétaire) : les clés de récupération deviennent celles de ce service
    /// (nouvelle version de clé, l'ancien service n'ouvre pas les fichiers écrits ensuite).
    /// </summary>
    public string ChangeService(string service)
    {
        lock (_syncLock)
        {
            if (_folder is null) throw new IOException(T("Le partage est injoignable.", "The share is unreachable."));
            var current = _folder.Journal.Current;
            if (current.Service is null) throw new InvalidOperationException(T("Dossier personnel : il n'est rattaché à aucun service.", "Personal folder: it belongs to no department."));
            if (current.Member(_folder.MySid)?.Role != Role.Owner) throw new UnauthorizedAccessException(T("Seul le propriétaire change le service du dossier.", "Only the owner changes the folder's department."));
            LoadServices();
            if (_services is null) throw new InvalidOperationException(T("Liste des services introuvable, ou pas encore vérifiée sur ce poste (saisissez son empreinte dans « Réglages… »).", "Department list not found, or not yet checked on this PC (enter its fingerprint in \"Settings…\")."));
            var list = _services.Current;
            var expected = list.RecoveryFor(service) ?? throw new ArgumentException(T($"Service inconnu : {service}.", $"Unknown department: {service}."));
            if (list.Sequence <= (current.ServiceListSequence ?? 0))
                throw new InvalidOperationException(T("La liste des services n'a pas changé depuis le dernier rattachement de ce dossier : demandez au responsable des services de la mettre à jour, puis recommencez.",
                                                      "The department list has not changed since this folder was last attached: ask the departments manager to update it, then try again."));
            var name = list.Service(service)!.Name;
            using var key = _identities.OpenOwn(_protector);
            using var ring = FolderKeys.Unlock(current, _protector);
            var (record, newRing) = FolderKeys.Rewrap(current, ring, expected, name, list.Sequence, _protector, key);
            newRing.Dispose();
            _folder.Journal.Append(record);
            var who = string.Join(", ", expected.Select(r => r.Label));
            _log($"Dossier rattaché au service {name} : récupération par {who} (version de clé {record.KeyVersion}).");
            RefreshIfJournalChanged();
            return who;
        }
    }

    /// <summary>
    /// Dossier personnel (propriétaire) : nouveau code personnel, montré une seule fois. L'ancien code n'ouvre plus les
    /// fichiers écrits ensuite (nouvelle version de clé).
    /// </summary>
    public string NewPersonalCode()
    {
        lock (_syncLock)
        {
            if (_folder is null) throw new IOException(T("Le partage est injoignable.", "The share is unreachable."));
            var current = _folder.Journal.Current;
            if (current.Service is not null) throw new InvalidOperationException(T("Ce dossier est rattaché à un service : ses clés de récupération viennent de la liste des services.", "This folder belongs to a department: its recovery keys come from the department list."));
            if (current.Member(_folder.MySid)?.Role != Role.Owner) throw new UnauthorizedAccessException(T("Seul le propriétaire change le code personnel.", "Only the owner can change the personal code."));
            try { LoadServices(); } catch (InvalidDataException) { _services = null; }
            var lastResort = _services?.Current.LastResort;
            var (pub, priv, code) = PersonalFolder.NewKey(Environment.UserName);
            using var key = _identities.OpenOwn(_protector);
            using var ring = FolderKeys.Unlock(current, _protector);
            var (record, newRing) = FolderKeys.Rewrap(current, ring, PersonalFolder.Recovery(pub, lastResort), null, null, _protector, key);
            newRing.Dispose();
            _folder.Journal.Append(record);
            PersonalFolder.SavePrivate(_link.SharePath, priv);
            _log($"Nouveau code personnel (version de clé {record.KeyVersion}) ; le code n'est pas journalisé.");
            RefreshIfJournalChanged();
            return code;
        }
    }

    private DateTimeOffset _lastTrashPurge = DateTimeOffset.MinValue;

    /// <summary>Une fois par jour, l'agent d'un administrateur vide la corbeille (plus de 90 jours), le journal d'activité (plus de 13 mois) et les restes d'opérations interrompues.</summary>
    private void PurgeTrash()
    {
        if (_folder is null || !IsAdmin || !_folder.CanWrite || DateTimeOffset.UtcNow - _lastTrashPurge < TimeSpan.FromDays(1)) return;
        _lastTrashPurge = DateTimeOffset.UtcNow;
        try
        {
            var n = _folder.PurgeTrash(SecureFolder.DefaultTrashRetention);
            if (n > 0) _log($"Corbeille : {n} élément(s) supprimé(s) depuis plus de 90 jours retiré(s).");
            var months = _folder.PurgeActivity(SecureFolder.ActivityRetention);
            if (months > 0) _log($"Journal d'activité : {months} mois de plus de 13 mois retiré(s).");
            var left = _folder.PurgeLeftovers();
            if (left > 0) _log($"Partage : {left} fichier(s) temporaire(s) ou marque(s) abandonné(s) par une opération interrompue effacé(s).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Corbeille non vidée : " + ex.Message); }
    }

    /// <summary>Chiffre les fichiers en clair signalés et les retire du partage. Renvoie le nombre de fichiers chiffrés.</summary>
    public int EncryptPlainFiles(IProgress<Algosafe.Core.Text.WorkProgress>? progress = null)
    {
        lock (_syncLock)
        {
            if (_folder is null || !_folder.CanWrite) throw new UnauthorizedAccessException(T("Il faut le droit d'écrire dans ce dossier.", "You need the right to write in this folder."));
            int n = 0;
            var plain = _folder.FindPlainFiles();
            long Weight(SecureFolder.PlainFile p) => SecureFolder.EncryptPasses * p.Length + 256 * 1024;
            var counter = new Algosafe.Core.Text.ProgressCounter(progress, plain.Sum(Weight), plain.Count);
            foreach (var p in plain)
            {
                counter.Begin(n, p.LogicalPath, p.Length, Weight(p));
                _folder.EncryptPlainFile(p, counter.Add);
                counter.End();
                _log("Chiffré et retiré du partage : " + Names.Of(p.PhysicalPath));
                n++;
            }
            counter.Finish(plain.Count);
            _lastPlainCheck = DateTimeOffset.MinValue;
            PlainFiles = [];
            Run();
            return n;
        }
    }

    private DateTimeOffset _lastOwnKeyCheck = DateTimeOffset.MinValue;
    private readonly HashSet<string> _foreignCertWarned = [];

    /// <summary>
    /// Garde-fou des identités certifiées (0.43.0), une fois par jour : la clé notée pour ce compte dans la liste d'accès
    /// doit être la sienne. Sinon un administrateur, ou un certificat, a fait entrer une autre clé à son nom : prévenir.
    /// </summary>
    private void CheckOwnKey()
    {
        if (_folder is null || DateTimeOffset.UtcNow - _lastOwnKeyCheck < TimeSpan.FromHours(1)) return;
        _lastOwnKeyCheck = DateTimeOffset.UtcNow;
        try
        {
            using var key = _identities.OpenOwn(_protector);
            var access = Access();
            // Certificat d'une autre clé à mon nom (revue du 12/12, M2) : un responsable a pu certifier une fausse clé.
            var foreign = access.Certificates.Find(_folder.MySid).Where(c => !c.Covers(key.PublicKey)).Select(c => c.CertifierSid).Distinct().ToList();
            if (foreign.Count > 0 && _foreignCertWarned.Add(string.Join(",", foreign)))
            {
                _log("[Garde-fou] Certificat d'une autre clé à votre nom, déposé par " + string.Join(", ", foreign));
                Notify?.Invoke(T("Fausse identité certifiée à votre nom ?", "Fake identity certified in your name?"),
                    T($"Une clé qui n'est pas la vôtre a été certifiée à votre nom par {string.Join(", ", foreign.Select(People.Name))}. Prévenez l'installateur du parc tout de suite.",
                      $"A key that is not yours was certified in your name by {string.Join(", ", foreign.Select(People.Name))}. Tell the fleet installer right away."));
            }
            if (!access.OwnKeyMismatch(key.PublicKey)) return;
            _log("[Garde-fou] La clé de signature notée pour ce compte dans la liste d'accès n'est pas la sienne.");
            Notify?.Invoke(T("Clé inattendue à votre nom", "Unexpected key in your name"),
                T($"Dans « {Name} », la clé notée pour vous n'est pas la vôtre. Prévenez l'administrateur du dossier : quelqu'un a peut-être ajouté une fausse clé à votre nom.",
                  $"In \"{Name}\", the key recorded for you is not yours. Tell the folder's administrator: someone may have added a fake key in your name."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or System.Security.Cryptography.CryptographicException) { }
    }

    /// <summary>Administrateurs : prévenir une fois par jour si personne n'a sauvegardé le dossier depuis 7 jours.</summary>
    private void CheckBackupAge()
    {
        if (_folder is null || !IsAdmin || DateTimeOffset.UtcNow - _lastBackupWarning < TimeSpan.FromDays(1)) return;
        var created = _folder.Journal.Entries[0].Timestamp;
        var last = Algosafe.Core.Backup.BackupStore.LatestMarker(_link.SharePath)?.Taken ?? created;
        var days = (int)(DateTimeOffset.UtcNow - last).TotalDays;
        if (days < 7) return;
        _lastBackupWarning = DateTimeOffset.UtcNow;
        Notify?.Invoke(T("Dossier non sauvegardé", "Folder not backed up"), T($"« {Name} » n'a été sauvegardé par personne depuis {days} jours. Branchez votre disque de sauvegarde ou demandez à un membre.", $"\"{Name}\" has not been backed up by anyone for {days} days. Plug in your backup disk or ask a member."));
    }
    public IdentityStore Identities => _identities;

    /// <summary>Liste des services épinglée de ce dossier (null : aucune), lue au besoin.</summary>
    public ServiceListRecord? ServicesRecord
    {
        get
        {
            if (_services is null) { try { LoadServices(); } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { } }
            return _services?.Current;
        }
    }
    /// <summary>Emplacement de la liste des services de ce dossier (elle peut ne pas exister).</summary>
    public string ServicesPath => _servicesPath;
    public event Action<string, string>? Notify;

    /// <param name="protector">Null : identité de ce poste (compte du domaine ou identité sans domaine).</param>
    public FolderAgent(FolderLink link, AgentConfig config, IMemberKeyProtector? protector, Action<string> log)
    {
        _link = link;
        _config = config;
        _log = msg => log($"[{link.LocalName}] {msg}");
        LocalPath = Path.Combine(config.Root, link.LocalName);
        _identities = ShareLayout.Identities(config, link.SharePath);
        _protector = protector ?? PcIdentity.For(_identities);
        _ = Task.Run(() => People.Learn(_identities));
        _servicesPath = ShareLayout.ServicesPath(config, link.SharePath);
        _servicesChosen = ShareLayout.ServicesPathChosen(config, link.SharePath, _servicesPath);
        _view = new CloudFilesView(LocalPath, () => _folder is { CanWrite: false }, _log) { NoContentIndex = () => Paranoid };

        try { OpenFolder(); }
        catch (Exception ex) when (ex is IOException && link.FolderId is not null)
        {
            _log("Partage injoignable au démarrage : fichiers disponibles hors ligne seulement (" + ex.Message + ")");
        }
        catch (InvalidDataException ex) when (link.FolderId is not null)
        {
            // Journal refusé (par exemple partage restauré depuis une sauvegarde) : l'agent démarre quand même, pour que
            // le menu propose la réparation ; le passage suivant affiche le problème.
            _log("Journal du dossier refusé au démarrage : " + ex.Message);
        }
        var folderId = _folder?.Journal.Current.FolderId ?? link.FolderId!.Value;
        link.FolderId = folderId;
        _statePath = Path.Combine(AgentConfig.AppData, "etat", folderId + ".json");
        _known = KnownVersions.For(folderId);
        _state = SyncState.Load(_statePath);
        if (_folder is not null) CreateEngine();

        _root = new SyncRoot(LocalPath, Hydrate, () => Trigger(), _log);
        _log("Déclaration de la racine Cloud Files : " + LocalPath);
        _root.Register(folderId, typeof(FolderAgent).Assembly.GetName().Version?.ToString() ?? "0.1");
        _log("Connexion de la racine Cloud Files");
        _root.Connect();
        _log("Racine connectée");
        _ = Task.Run(ApplyContentIndexing);

        _debounce = new System.Threading.Timer(_ => SyncFromTimer(), null, Timeout.Infinite, Timeout.Infinite);
        _timer = new System.Threading.Timer(_ => SyncFromTimer(), null, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));

        _localWatcher = new FileSystemWatcher(LocalPath) { IncludeSubdirectories = true, EnableRaisingEvents = true };
        _localWatcher.Changed += (_, _) => Trigger();
        _localWatcher.Created += (_, _) => Trigger();
        _localWatcher.Deleted += (_, _) => Trigger();
        _localWatcher.Renamed += (_, _) => Trigger();
        if (_folder is not null) WatchShare();
    }

    public FolderLink Link => _link;

    /// <summary>Dossier disponible hors ligne (réglage enregistré par l'appelant).</summary>
    public bool KeepOffline
    {
        get => _link.Offline;
        set
        {
            bool before = Paranoid;
            _link.Offline = value;
            if (_engine is not null) _engine.KeepOffline = value;
            ParanoidChanged(before);
        }
    }

    /// <summary>
    /// Mode parano en vigueur : choisi (réglage enregistré par l'appelant), ou imposé parce que le dossier est disponible
    /// hors ligne sur un disque sans BitLocker (<see cref="ParanoidForced"/>).
    /// </summary>
    public bool Paranoid
    {
        get => _link.Paranoid || ParanoidForced;
        set
        {
            bool before = Paranoid;
            _link.Paranoid = value;
            ParanoidChanged(before);
        }
    }

    /// <summary>Hors ligne sur un disque sans BitLocker : rien en clair n'est gardé (copie chiffrée à la place).</summary>
    public bool ParanoidForced => _link.Offline && !_link.Paranoid && !DiskEncryption.IsProtected(LocalPath, _log);

    private void ParanoidChanged(bool before)
    {
        bool now = Paranoid;
        if (_engine is not null) _engine.Paranoid = now;
        if (now == before) return;
        _ = Task.Run(ApplyContentIndexing);
        if (now) { DropIndex(); _ = Task.Run(() => PurgePlainCopiesNow(ParanoidForced ? "disque sans BitLocker" : "activation")); }
    }

    // ---------- Recherche dans le contenu ----------

    private readonly object _indexLock = new();
    private Algosafe.Core.Search.ContentIndex? _index;
    private int _indexing;
    private readonly CancellationTokenSource _indexStop = new();
    /// <summary>Lecture par passage : la suite au passage suivant (une minute plus tard), pour ne pas encombrer le réseau.</summary>
    private const long IndexBytesPerPass = 256L << 20;

    /// <summary>Fichiers pas encore lus par l'index (0 : index à jour).</summary>
    public int IndexPending { get; private set; }

    /// <summary>Fichiers dont le contenu contient tous les mots (rien en mode parano : pas d'index).</summary>
    public List<Algosafe.Core.Search.ContentIndex.Hit> SearchContent(string query) =>
        Paranoid ? [] : LoadIndex()?.Search(query) ?? [];

    private Algosafe.Core.Search.ContentIndex? LoadIndex()
    {
        lock (_indexLock)
        {
            if (_index is null && _link.FolderId is { } id && !Paranoid)
            {
                try { _index = Algosafe.Core.Search.ContentIndex.Open(_link.IndexPath, id, _protector); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
                { _log("Index de recherche indisponible : " + ex.Message); }
            }
            return _index;
        }
    }

    /// <summary>Mode parano, ou accès perdu : l'index est effacé du poste.</summary>
    private void DropIndex()
    {
        lock (_indexLock) _index = null;
        IndexPending = 0;
        if (_link.DeleteIndex()) _log("Index de recherche dans le contenu effacé de ce poste.");
    }

    /// <summary>Après un passage réussi : met l'index à jour en arrière-plan (fichiers nouveaux ou modifiés seulement).</summary>
    private void ScheduleIndexing()
    {
        if (Paranoid) { if (File.Exists(_link.IndexPath)) DropIndex(); return; }
        if (_folder is null || Interlocked.Exchange(ref _indexing, 1) == 1) return;
        var folder = _folder;
        _ = Task.Run(() =>
        {
            try { IndexPass(folder); }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException)
            { _log("Index de recherche non mis à jour : " + ex.Message); }
            finally { Interlocked.Exchange(ref _indexing, 0); }
        });
    }

    private void IndexPass(SecureFolder folder)
    {
        var index = LoadIndex();
        if (index is null) return;
        List<Algosafe.Core.Search.ContentIndex.Source> files;
        lock (_syncLock) files = folder.List().Select(e => new Algosafe.Core.Search.ContentIndex.Source(e.FileId, e.Name, e.VersionTag, e.Length)).ToList();
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        try
        {
            var result = index.Update(files, id =>
            {
                // Un fichier à la fois sous le verrou de synchronisation : un passage n'attend jamais plus d'un fichier.
                lock (_syncLock)
                {
                    if (Paranoid || _folder != folder) throw new OperationCanceledException();
                    var plain = new MemoryStream();
                    folder.DecryptTo(id, plain);
                    plain.Position = 0;
                    return plain;
                }
            }, IndexBytesPerPass, _indexStop.Token);
            IndexPending = result.Remaining;
            if (Paranoid) { DropIndex(); return; }
            if (result.Changed)
            {
                index.Save(_link.IndexPath);
                if (result.Indexed > 0)
                    _log($"Index de recherche : {result.Indexed} fichier(s) lu(s)" + (result.Remaining > 0 ? $", {result.Remaining} restant(s)." : "."));
            }
        }
        finally { Thread.CurrentThread.Priority = ThreadPriority.Normal; }
    }

    /// <summary>
    /// Mode parano : contenu exclu de l'index de Windows Search (les noms restent cherchables) ; sinon, indexation rétablie.
    /// </summary>
    private void ApplyContentIndexing()
    {
        try
        {
            int n;
            lock (_syncLock) n = _view.ApplyContentIndexing();
            if (n > 0) _log(Paranoid ? $"Mode parano : contenu de {n} élément(s) exclu de l'index de recherche de Windows (noms toujours cherchables)."
                : $"Indexation du contenu par Windows rétablie pour {n} élément(s).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Réglage de l'indexation impossible : " + ex.Message); }
    }

    /// <summary>Copie chiffrée du dossier sur le poste (mode parano et disponible hors ligne).</summary>
    public string MirrorPath => _link.MirrorPath;

    /// <summary>Après un passage en ligne : copie chiffrée tenue à jour en mode parano hors ligne, effacée sinon.</summary>
    private void UpdateMirror()
    {
        try
        {
            if (Paranoid && KeepOffline)
            {
                var (copied, removed) = EncryptedMirror.Refresh(_link.SharePath, MirrorPath);
                if (copied + removed > 0) _log($"Copie chiffrée hors ligne : {copied} fichier(s) copié(s), {removed} retiré(s).");
            }
            else if (EncryptedMirror.Delete(MirrorPath)) _log("Copie chiffrée hors ligne effacée.");
            CloseMirror();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _log("Copie chiffrée hors ligne non mise à jour : " + ex.Message);
        }
    }

    private void CloseMirror()
    {
        lock (_mirrorLock)
        {
            _mirrorEngine = null;
            _mirrorFolder?.Dispose();
            _mirrorFolder = null;
        }
    }

    /// <summary>
    /// Sans partage, en mode parano : ouvre la copie chiffrée en lecture seule (journal épinglé, signatures vérifiées).
    /// Le moteur sert seulement à déchiffrer et à noter l'ouverture dans l'état, jamais à synchroniser.
    /// </summary>
    private SyncEngine? MirrorEngine()
    {
        if (!Paranoid || !KeepOffline || !Directory.Exists(FolderJournal.JournalDirectory(MirrorPath))) return null;
        lock (_mirrorLock)
        {
            if (_mirrorEngine is not null) return _mirrorEngine;
            var journal = SecureFolder.LoadJournal(MirrorPath, PinStore.Default(), trackLatest: false);
            _mirrorFolder = new SecureFolder(MirrorPath, journal, FolderKeys.Unlock(journal.Current, _protector), null, _protector.CurrentUserSid)
                { IsKnownVersion = KnownVersion };
            _mirrorEngine = new SyncEngine(_mirrorFolder, _view, _state, Environment.UserName);
            return _mirrorEngine;
        }
    }

    /// <summary>
    /// Mode parano : efface tout de suite les copies en clair fermées et non modifiées (verrouillage de la session,
    /// mise en veille, arrêt de l'agent). Les modifications pas encore envoyées sont gardées.
    /// </summary>
    public void PurgePlainCopiesNow(string why)
    {
        if (!Paranoid) return;
        lock (_syncLock)
        {
            var actions = SyncEngine.PurgeOfflineCopies(_view, _state, TimeSpan.Zero, DateTimeOffset.UtcNow, "mode parano : " + why);
            foreach (var a in actions) _log(Line(a));
            if (actions.Count > 0) { try { _state.Save(_statePath); } catch (IOException) { } }
        }
    }

    private void OpenFolder()
    {
        _log("Ouverture du dossier chiffré : " + _link.SharePath);
        LoadServices();
        _folder = SecureFolder.Open(_link.SharePath, _protector, _identities, PinStore.Default(), ServiceVersion,
            n => _log($"Journal du partage plus court que celui vérifié par ce poste (restauration d'une sauvegarde ?) : {n} entrée(s) remise(s) depuis ce poste."));
        _folder.IsKnownVersion = KnownVersion;
        if (_link.FolderId is { } known && known != _folder.Journal.Current.FolderId)
        {
            _folder.Dispose();
            _folder = null;
            throw new InvalidDataException(T("Ce n'est plus le même dossier Algosafe à cet emplacement : retirez-le puis ajoutez-le de nouveau.", "This is no longer the same Algosafe folder at this location: remove it, then add it again."));
        }
    }

    /// <summary>
    /// Version déjà vue par ce poste (état de synchronisation) : elle reste lisible même si son auteur a perdu l'accès
    /// depuis, alors qu'une version apparue ensuite, chiffrée avec une ancienne clé, est refusée.
    /// </summary>
    private bool KnownVersion(Guid id, string tag)
    {
        var state = _state;
        return (state.Items.TryGetValue(id, out var item) && (item.BaseTag == tag || item.ContentTag == tag))
            || (state.Directories.TryGetValue(id, out var dir) && dir.BaseTag == tag)
            || _known?.Contains(id, tag) == true;
    }

    /// <summary>Version de la liste des services, lue dans la liste la plus récente chargée (elle est relue à chaque passage).</summary>
    private ServiceListRecord? ServiceVersion(long sequence) => _services?.At(sequence);

    /// <summary>Liste des services (facultative) : sert à vérifier et appliquer les clés de récupération des cadres.</summary>
    private bool _unpinnedServicesWarned;

    /// <summary>Ce poste suit-il des réglages du parc épinglés ?</summary>
    private bool InFleet()
    {
        try { return FleetService.Load(_config) is not null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { return false; }
    }

    private void LoadServices()
    {
        if (!ServiceDirectory.Exists(_servicesPath)) { _services = null; return; }
        // Une liste trouvée plus haut dans le partage n'est jamais épinglée sans empreinte en arrière-plan : n'importe qui
        // peut en déposer une. Elle sert dès que ce poste l'a vérifiée (fenêtres de l'agent, Réglages).
        if (!_servicesChosen && !ServiceDirectory.IsPinned(_servicesPath, PinStore.Default())) { _services = null; return; }
        // Dans un parc, la liste n'est jamais épinglée à l'aveugle à la première ouverture : seulement avec l'empreinte du
        // programme d'installation des postes (ou saisie dans Réglages). Une liste déposée avant elle par quelqu'un d'autre
        // ne serait sinon jamais détectée sur ce poste (revue du 12/12, M1).
        if (!ServiceDirectory.IsPinned(_servicesPath, PinStore.Default()) && InFleet())
        {
            if (!_unpinnedServicesWarned)
            {
                _unpinnedServicesWarned = true;
                Warn(T("Liste des services non épinglée sur ce poste : elle n'est pas utilisée. Indiquez son empreinte dans « Réglages… » (ou réinstallez avec le programme d'installation du parc).",
                       "Department list not pinned on this PC: it is not used. Enter its fingerprint in \"Settings…\" (or reinstall with the fleet installation program)."));
            }
            _services = null;
            return;
        }
        _services = ServiceDirectory.LoadPinned(_servicesPath, PinStore.Default());
        People.SetShared("services:" + _servicesPath, _services.Current.SharedAccounts());
    }

    /// <summary>
    /// La liste d'accès a été modifiée par un autre poste (membre ajouté, retiré, nouvelle version de clé) :
    /// le dossier est rouvert pour en tenir compte, sans redémarrer l'agent.
    /// </summary>
    private void RefreshIfJournalChanged()
    {
        if (_folder is null) return;
        if (FolderJournal.CountOnDisk(_link.SharePath) == _folder.Journal.Entries.Count)
        {
            // Stockage en ligne : même nombre d'entrées, mais la dernière a pu être remplacée par celle d'un autre poste
            // (la réouverture le détecte, et les entrées de ce poste sont gardées pour être réunies : AcceptProviderReplacement).
            var onDisk = FolderJournal.LastHashOnDisk(_link.SharePath);
            if (onDisk is null || onDisk.AsSpan().SequenceEqual(_folder.Journal.Current.Hash())) return;
        }
        var old = _folder;
        _log("Liste d'accès modifiée : réouverture du dossier.");
        OpenFolder();
        CreateEngine();
        old.Dispose();
    }

    /// <summary>
    /// Agent d'un administrateur : si la liste des services a changé (nouveau responsable de service ou des services, clé de dernier
    /// recours), les clés de récupération du dossier sont ré-emballées (nouvelle version de clé).
    /// </summary>
    /// <summary>
    /// Le responsable des services a changé depuis la dernière fois que ce poste a lu la liste (deux responsables peuvent le
    /// remplacer) : tout le monde est prévenu, une fois (revue du 12/12, E2).
    /// </summary>
    private void CheckServicesHead()
    {
        if (_services is null) return;
        try
        {
            var pins = PinStore.Default();
            var file = "responsable-" + ServiceDirectory.PinName(_servicesPath) + ".txt";
            var path = pins.PathOf(file);
            var head = _services.Current.PoleSid;
            var known = File.Exists(path) ? File.ReadAllText(path).Trim() : null;
            if (known == head) return;
            pins.SaveText(file, head);
            if (known is null) return;
            _log($"Responsable des services changé : {known} -> {head}.");
            Notify?.Invoke(T("Nouveau responsable des services", "New head of departments"),
                T($"La liste des services désigne maintenant {People.Name(head)} comme responsable des services, à la place de {People.Name(known)}. Si ce n'était pas prévu, prévenez la direction.",
                  $"The department list now names {People.Name(head)} as head of departments, instead of {People.Name(known)}. If this was not planned, tell the management."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string? _recoveryConfirmed, _pendingRecoveryChange;

    /// <summary>Changement des clés de récupération demandé par la liste des services, en attente de confirmation (null : aucun).</summary>
    public string? PendingRecovery { get; private set; }

    /// <summary>Un administrateur confirme le changement affiché par <see cref="PendingRecovery"/> : il est appliqué tout de suite.</summary>
    public void ConfirmRecovery()
    {
        if (_pendingRecoveryChange is null) return;
        _recoveryConfirmed = _pendingRecoveryChange;
        lock (_syncLock) ApplyServiceList();
    }

    private void ApplyServiceList()
    {
        if (_folder is null || !IsAdmin) return;
        try { LoadServices(); }
        catch (InvalidDataException ex) { Warn(T("Liste des services refusée : ", "Service list refused: ") + ex.Message); return; }
        if (_services is null) return;
        var list = _services.Current;
        var current = _folder.Journal.Current;
        var service = current.Service;
        IReadOnlyList<RecoveryPublicKey>? expected;
        if (service is null)
        {
            // Dossier personnel : son propriétaire garde son code personnel, et la clé de dernier recours suit la liste.
            if (current.Member(_folder.MySid)?.Role != Role.Owner) return;
            var lastResorts = _services.Versions.Where(v => v.LastResort is not null).Select(v => Convert.ToBase64String(v.LastResort!.PublicKey)).ToHashSet();
            var personal = current.Recovery.Where(r => !lastResorts.Contains(Convert.ToBase64String(r.PublicKey)))
                .Select(r => new RecoveryPublicKey(r.Label, r.PublicKey)).ToList();
            if (personal.Count == 0) return;
            expected = list.LastResort is null ? personal : [.. personal, list.LastResort];
        }
        else
        {
            expected = list.RecoveryFor(service);
            if (expected is null) { Warn(T($"Le service « {service} » n'est pas dans la liste des services.", $"The service \"{service}\" is not in the service list.")); return; }
        }
        if (FolderKeys.SameRecovery(expected.Select(r => r.PublicKey), current.Recovery.Select(r => r.PublicKey)))
        {
            PendingRecovery = null;
            return;
        }
        // Nouveaux détenteurs de récupération : appliqués seulement après la confirmation d'un administrateur du dossier, qui
        // les voit (revue du 12/12, E2). Sinon le responsable des services, ou une session volée, ouvrait tous les dossiers.
        var added = expected.Where(e => !current.Recovery.Any(r => r.PublicKey.AsSpan().SequenceEqual(e.PublicKey))).ToList();
        var removed = current.Recovery.Where(r => !expected.Any(e => e.PublicKey.AsSpan().SequenceEqual(r.PublicKey))).ToList();
        var change = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Algosafe.Core.Crypto.Primitives.Concat(
            [.. expected.Select(e => e.PublicKey), BitConverter.GetBytes(list.Sequence)])));
        if (change != _recoveryConfirmed)
        {
            var who = string.Join(", ", added.Select(a => $"{a.Label} ({Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(a.PublicKey))[..16]})"));
            var text = T($"Nouvelles clés de récupération demandées par la liste des services v{list.Sequence} : {(who.Length > 0 ? who : "aucune")}"
                         + (removed.Count > 0 ? $" ; retirées : {string.Join(", ", removed.Select(r => r.Label))}" : "") + ".",
                         $"New recovery keys requested by department list v{list.Sequence}: {(who.Length > 0 ? who : "none")}"
                         + (removed.Count > 0 ? $"; removed: {string.Join(", ", removed.Select(r => r.Label))}" : "") + ".");
            bool fresh = PendingRecovery != text;
            PendingRecovery = text;
            _pendingRecoveryChange = change;
            if (fresh)
            {
                _log("Changement des clés de récupération en attente de confirmation : " + text);
                Notify?.Invoke(T("Clés de récupération à confirmer", "Recovery keys to confirm"),
                    T($"{Name} : {text} Vérifiez-le auprès du responsable, puis menu Algosafe > ce dossier > « Clés de récupération à confirmer ».",
                      $"{Name}: {text} Check it with the manager, then Algosafe menu > this folder > \"Recovery keys to confirm\"."));
                StatusChanged?.Invoke();
            }
            return;
        }
        try
        {
            using var key = _identities.OpenOwn(_protector);
            using var ring = FolderKeys.Unlock(current, _protector);
            var (record, newRing) = service is null
                ? FolderKeys.Rewrap(current, ring, expected, null, null, _protector, key)
                : FolderKeys.Rewrap(current, ring, expected, list.Service(service)!.Name, list.Sequence, _protector, key);
            newRing.Dispose();
            _folder.Journal.Append(record);
            PendingRecovery = null;
            var text = $"Récupération par {string.Join(", ", expected.Select(r => r.Label))} (liste des services v{list.Sequence}).";
            _log("Clés de récupération mises à jour : " + text);
            Notify?.Invoke(T("Clés de récupération mises à jour", "Recovery keys updated"),
                T($"{Name} : {text}", $"{Name}: recovery by {string.Join(", ", expected.Select(r => r.Label))} (service list v{list.Sequence})."));
            RefreshIfJournalChanged();
        }
        catch (IOException ex) { _log("Ré-emballage différé (un autre administrateur l'a peut-être déjà fait) : " + ex.Message); }
        catch (InvalidDataException ex) { Warn(T("Ré-emballage refusé : ", "Re-wrapping refused: ") + ex.Message); }
    }

    private int _aclAppliedFor = -1;
    private bool _aclRefused;

    /// <summary>Agent d'un administrateur : refus NTFS d'écrire pour les lecteurs, à chaque changement de la liste d'accès.</summary>
    private void ApplyAcl()
    {
        if (_folder is null || !IsAdmin || _aclRefused || _folder.Journal.Entries.Count == _aclAppliedFor) return;
        try
        {
            var (added, removed) = ShareAcl.Apply(_link.SharePath, _folder.Journal.Current, _folder.Journal.Entries.SelectMany(e => e.Members).Select(m => m.Sid));
            if (added + removed > 0) _log($"Droits NTFS : refus d'écriture posé pour {added} lecteur(s), retiré pour {removed}.");
            _aclAppliedFor = _folder.Journal.Entries.Count;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or PrivilegeNotHeldException or IOException or InvalidOperationException or PlatformNotSupportedException)
        {
            _aclRefused = true; // pas le droit de modifier les autorisations : les signatures protègent seules
            _log("Droits NTFS non modifiables sur ce dossier (les signatures restent la protection) : " + ex.Message);
        }
    }

    private void Warn(string message)
    {
        if (_servicesWarning == message) return;
        _servicesWarning = message;
        _log(message);
        Notify?.Invoke(T("Liste des services", "Service list"), $"{Name} : {message}");
    }

    private void CreateEngine()
    {
        _engine = new SyncEngine(_folder!, _view, _state, Environment.UserName)
        {
            PurgeDelay = TimeSpan.FromMinutes(_config.PurgeMinutes),
            KeepOffline = _link.Offline,
            Paranoid = Paranoid,
        };
    }

    private void WatchShare()
    {
        try
        {
            // Les partages SMB transmettent les notifications de changement : les autres postes voient vite les nouveautés.
            _shareWatcher = new FileSystemWatcher(_link.SharePath) { IncludeSubdirectories = true, EnableRaisingEvents = true };
            FileSystemEventHandler onChange = (_, e) => { if (!IsMeta(e.FullPath)) Trigger(); };
            _shareWatcher.Changed += onChange;
            _shareWatcher.Created += onChange;
            _shareWatcher.Deleted += onChange;
            _shareWatcher.Renamed += (_, e) => Trigger();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException) { _log("Surveillance du partage indisponible : " + ex.Message); }
    }

    /// <summary>Versions, corbeille et fichiers temporaires de l'agent : pas un changement à synchroniser.</summary>
    private bool IsMeta(string path) =>
        path.Contains(Path.DirectorySeparatorChar + Algosafe.Core.Keys.FolderJournal.MetaDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Ligne de journal d'une action (sans tiret ni nom vides).</summary>
    /// <summary>Noms masqués dans agent.log (étiquette propre au poste, voir <see cref="LogNames"/>).</summary>
    internal static LogNames Names { get; } = LogNames.Load(Path.Combine(AgentConfig.AppData, "journal-noms.cle"));

    private static string Line(SyncAction a) =>
        $"{a.Kind} : " + string.Join(" — ", new[] { Names.Of(a.Name), Names.InDetail(a.Detail) }.Where(x => !string.IsNullOrEmpty(x)));

    private long Hydrate(Guid fileId, Stream output, bool byAgent)
    {
        if (_engine is { } engine)
        {
            var counted = new CountingStream(output);
            try
            {
                var length = engine.Hydrate(fileId, counted, logOpened: !byAgent).Length;
                // Hors du rappel de Windows : retrouver le nom du compte peut interroger l'annuaire.
                if (!byAgent && engine.OpenElsewhere.TryGetValue(fileId, out var others) && others.Count > 0)
                    Task.Run(() => Notify?.Invoke(T("Fichier déjà ouvert ailleurs", "File already open elsewhere"),
                        T($"Ce fichier est ouvert par {string.Join(", ", others.Select(m => Who(m)))} depuis {others[0].At.ToLocalTime():HH:mm}. "
                        + "Pour éviter une copie en conflit, attendez qu'il soit fermé avant de le modifier.",
                        $"This file is open by {string.Join(", ", others.Select(m => Who(m)))} since {others[0].At.ToLocalTime():HH:mm}. "
                        + "To avoid a conflict copy, wait until it is closed before editing it.")));
                return length;
            }
            // Partage perdu depuis le dernier passage : en mode parano hors ligne, la copie chiffrée prend le relais,
            // seulement si rien n'a encore été transmis à Windows.
            catch (IOException ex) when (counted.Written == 0 && MirrorEngine() is not null)
            {
                _log("Partage injoignable à l'ouverture, lecture depuis la copie chiffrée : " + ex.Message);
            }
        }
        return (MirrorEngine() ?? throw new IOException(T("Partage injoignable : ce fichier n'est pas disponible hors ligne.", "Share unreachable: this file is not available offline."))).Hydrate(fileId, output, logOpened: !byAgent).Length;
    }

    private sealed class CountingStream(Stream inner) : Stream
    {
        public long Written { get; private set; }
        public override void Write(byte[] buffer, int offset, int count) { inner.Write(buffer, offset, count); Written += count; }
        public override void Write(ReadOnlySpan<byte> data) { inner.Write(data); Written += data.Length; }
        public override void Flush() => inner.Flush();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>Regroupe les rafales de changements (enregistrement Office…) en un seul passage.</summary>
    private void Trigger() => _debounce.Change(TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);

    /// <summary>Passage déclenché par une minuterie : ignoré si un passage est déjà en cours.</summary>
    private void SyncFromTimer()
    {
        if (!Monitor.TryEnter(_syncLock)) return;
        try { Run(); } finally { Monitor.Exit(_syncLock); }
    }

    /// <summary>Passage demandé explicitement : attend la fin d'un passage en cours.</summary>
    public void SyncNow()
    {
        lock (_syncLock) Run();
    }

    private void Run()
    {
        try
        {
            if (_removingHere) { HasProblem = false; LastStatus = T("retrait du chiffrement en cours", "removing encryption"); return; }
            if (CheckDecryption()) return;
            SyncRemote(force: false);
            // Dossier du partage disparu (renommé ?) : surtout ne pas prendre ses fichiers pour supprimés.
            if (!System.IO.Directory.Exists(_link.SharePath))
                throw new DirectoryNotFoundException(T("Dossier du partage introuvable.", "Share folder not found."));
            ShareMissing = false;
            MovedCopies = [];
            if (_engine is null)
            {
                OpenFolder();
                CreateEngine();
                WatchShare();
                _log("Partage de nouveau joignable.");
            }
            SetAsideJournalCopies();
            RefreshIfJournalChanged();
            _folder!.RequireAccess();
            _accessLost = false;
            ApplyFleetMoveControl();
            if (CheckPlace()) return;
            MergeLostBranches();
            ApplyServiceList();
            CheckServicesHead();
            RemoveExpiredMembers();
            RemoveOutOfDomainMembers();
            UpgradeToPostQuantum();
            AcceptInvitationAnswers();
            WarnOwnExpiry();
            ApplyAcl();
            WatchShareShortcut();
            TidyShareView();
            var actions = _engine!.Reconcile();
            AdoptProviderCopies();
            SyncRemote(force: true);
            _engine.SaveState(_statePath);
            RememberCurrentVersions();
            JournalRepairNeeded = false;
            UpdateMirror();
            ReencryptAfterRemoval();
            WarnOpenedTogether();
            CheckNotices();
            Conflicts = Algosafe.Core.Sync.Conflicts.Find(_folder!.List());
            CheckPlainFiles();
            CheckBackupAge();
            CheckOwnKey();
            PurgeTrash();
            ScheduleIndexing();
            foreach (var a in actions.Where(a => a.Kind != SyncActionKind.Skipped))
                _log(Line(a));
            foreach (var c in actions.Where(a => a.Kind == SyncActionKind.Conflict))
                Notify?.Invoke(T("Conflit de modification", "Edit conflict"), $"{c.Name} : {c.Detail}");
            // Version refusée (signée par un lecteur, fichier altéré) : prévenir une fois par fichier.
            foreach (var r in actions.Where(a => a.Detail == SyncEngine.RejectedText && _rejectedSeen.Add(a.Name)))
                Notify?.Invoke(T("Version refusée", "Version refused"), T($"{r.Name} : une version déposée sur le partage n'est pas valide (signée par une personne sans droit d'écriture, ou altérée). La version précédente reste sur ce poste.", $"{r.Name}: a version put on the share is not valid (signed by a person without write rights, or altered). The previous version stays on this PC.")
                    + (IsAdmin ? T(" Vous êtes administrateur : vérifiez qui a modifié ce fichier.", " You are an administrator: check who modified this file.") : ""));
            if (_engine.HeldDeletions > 0 && _engine.HeldDeletions != _heldNotified)
                Notify?.Invoke(T("Suppressions suspectes sur le partage", "Suspicious deletions on the share"),
                    T($"{_engine.HeldDeletions} élément(s) de « {Name} » ont disparu du partage sans passer par la corbeille d'Algosafe "
                    + "(suppression directe sur le serveur, droits modifiés, ou rançongiciel). Ils restent sur ce poste. "
                    + "Menu Algosafe > ce dossier > « Suppressions suspectes » pour décider.",
                    $"{_engine.HeldDeletions} item(s) of \"{Name}\" disappeared from the share without going through the Algosafe recycle bin "
                    + "(direct deletion on the server, rights changed, or ransomware). They stay on this PC. "
                    + "Algosafe menu > this folder > \"Suspicious deletions\" to decide."));
            _heldNotified = _engine.HeldDeletions;
            int replayed = _engine.ReplayedFiles.Count;
            if (replayed > 0 && replayed != _replayedNotified)
                Notify?.Invoke(T("Anciennes versions remises sur le partage", "Old versions put back on the share"),
                    T($"{replayed} fichier(s) de « {Name} » ont été remplacés sur le partage par une version plus ancienne que celle déjà reçue par ce poste : "
                    + "elle est refusée. Menu Algosafe > ce dossier > « Versions plus anciennes refusées » pour décider.",
                    $"{replayed} file(s) of \"{Name}\" were replaced on the share by an older version than the one this PC already received: "
                    + "it is refused. Algosafe menu > this folder > \"Older versions refused\" to decide."));
            _replayedNotified = replayed;
            int errors = actions.Count(a => a.Kind == SyncActionKind.Error);
            int pending = actions.Count(a => a.Kind == SyncActionKind.Skipped);
            HasProblem = errors > 0;
            LastStatus = errors > 0 ? T($"{errors} problème(s)", $"{errors} problem(s)") : pending > 0 ? T($"{pending} fichier(s) ouvert(s) en attente", $"{pending} open file(s) waiting")
                : ReencryptPending > 0 ? T($"rechiffrement après un retrait : {ReencryptPending} restant(s)", $"re-encrypting after a removal: {ReencryptPending} left")
                : MergePending > 0 ? T($"réunion de modifications simultanées : {MergePending} élément(s) à rechiffrer", $"merging simultaneous changes: {MergePending} item(s) to re-encrypt")
                : KeepOffline ? (Paranoid ? T("à jour, hors ligne (copie chiffrée)", "up to date, offline (encrypted copy)") : T("à jour, disponible hors ligne", "up to date, available offline")) : UpToDate;
            // En fin de passage seulement : les changements locaux sont partis avant un éventuel renommage.
            CheckName();
        }
        catch (UnauthorizedAccessException ex) when (ex is Algosafe.Core.Keys.NotAMemberException or Algosafe.Core.Keys.AccessEndedException)
        {
            // Retiré du dossier par un administrateur, ou accès temporaire terminé : plus rien n'est synchronisé.
            HasProblem = true;
            LastStatus = ex is Algosafe.Core.Keys.AccessEndedException ? T("accès terminé", "access ended") : T("vous n'êtes plus membre", "you are no longer a member");
            _log("Synchronisation impossible : " + ex.Message);
            ClearAfterAccessLoss(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (FollowMovedShare())
            {
                HasProblem = false;
                LastStatus = T("dossier renommé sur le partage : reprise sous son nouveau nom", "folder renamed on the share: resuming under its new name");
                return;
            }
            HasProblem = true;
            ShareMissing = CheckShareMissing();
            LastStatus = MovedCopies.Count > 1 ? T("dossier déplacé sur le partage, plusieurs copies trouvées : choisissez « Changer l'emplacement réseau… »", "folder moved on the share, several copies found: choose \"Change network location…\"")
                : ShareMissing ? T("dossier du partage introuvable (déplacé ?) : « Changer l'emplacement réseau… »", "share folder not found (moved?): \"Change network location…\"")
                : T("partage injoignable", "share unreachable");
            _log("Synchronisation impossible : " + ex);
            ApplyParanoidOffline();
            ApplyOfflineLimit();
        }
        catch (InvalidDataException ex) when (AcceptProviderReplacement())
        {
            HasProblem = false;
            LastStatus = T("liste d'accès modifiée en même temps sur deux postes : réunion en cours", "access list changed on two PCs at once: merging");
            _log("Journal remplacé par le stockage en ligne (" + ex.Message + ") : entrées de ce poste gardées pour être réunies.");
        }
        catch (InvalidDataException ex) when (_link.FolderId is { } id && ChainCopies.CanRestore(PinStore.Default(), id.ToString())
            && ChainCopies.DivergentEntries(PinStore.Default(), id.ToString(), FolderJournal.JournalDirectory(_link.SharePath)).Count > 0)
        {
            HasProblem = true;
            JournalRepairNeeded = true;
            LastStatus = T("journal de clés différent de celui vérifié par ce poste : un administrateur doit choisir", "key journal differs from the one verified by this PC: an administrator must choose");
            _log("Synchronisation impossible : " + ex.Message);
        }
        catch (Exception ex)
        {
            HasProblem = true;
            LastStatus = T("erreur", "error");
            _log("Synchronisation impossible : " + ex);
        }
        finally
        {
            LastSync = DateTimeOffset.Now;
            StatusChanged?.Invoke();
        }
    }

    /// <summary>
    /// Les administrateurs du dossier sont avertis de chaque utilisation d'une clé de récupération (décision du 25/11).
    /// Les avis déjà signalés sont retenus sur le poste, dans etat\&lt;dossier&gt;.avis.json.
    /// </summary>
    private void CheckNotices()
    {
        if (_folder is null || !IsAdmin) return;
        try { RecoveryNotices.FlushQueue(); } catch (IOException) { }
        var reports = RecoveryNotices.Read(_link.SharePath, _folder.Journal);
        Notices = reports;
        if (reports.Count == 0) return;
        var seenPath = Path.ChangeExtension(_statePath, ".avis.json");
        var seen = File.Exists(seenPath) ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(seenPath)) ?? [] : new HashSet<string>();
        var fresh = reports.Where(r => !seen.Contains(RecoveryNotices.KeyOf(r))).ToList();
        if (fresh.Count == 0) return;
        foreach (var r in fresh) _log("AVIS DE RÉCUPÉRATION : " + r.Describe());
        NoticeRaised?.Invoke(this, fresh);
        foreach (var r in fresh) seen.Add(RecoveryNotices.KeyOf(r));
        File.WriteAllText(seenPath, JsonSerializer.Serialize(seen));
    }

    /// <summary>Nouveaux avis de récupération à montrer à l'administrateur.</summary>
    public event Action<FolderAgent, IReadOnlyList<NoticeReport>>? NoticeRaised;

    /// <summary>Agent d'un administrateur : les accès temporaires terminés sont retirés (puis les fichiers rechiffrés).</summary>
    private void RemoveExpiredMembers()
    {
        if (_folder is null || !IsAdmin) return;
        var now = DateTimeOffset.UtcNow;
        var expired = FolderKeys.Expired(_folder.Journal.Current, now);
        if (expired.Count == 0) return;
        try
        {
            if (Access().RemoveExpired(now) is null) return;
            var who = string.Join(", ", expired.Select(m => Who(m.Sid)));
            _log($"Accès temporaire terminé, retiré : {who}");
            Notify?.Invoke(T("Accès temporaire terminé", "Temporary access ended"), T($"{Name} : accès retiré à {who} (date de fin passée). Les fichiers vont être rechiffrés.", $"{Name}: access removed for {who} (end date passed). The files will be re-encrypted."));
            RefreshIfJournalChanged();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _log("Retrait des accès temporaires différé : " + ex.Message);
        }
    }

    private DateTimeOffset _lastPostQuantumCheck = DateTimeOffset.MinValue;
    private int _postQuantumCheckedFor = -1;

    /// <summary>
    /// Agent d'un administrateur : dès qu'un membre a une clé post-quantique (réglage du parc, identité sans domaine
    /// hybride), nouvelle version de clé pour que son enveloppe le soit aussi ; les fichiers existants sont ensuite
    /// rechiffrés (<see cref="ReencryptAfterRemoval"/>). Vérifié à chaque changement du journal, et au plus une fois
    /// par heure sinon (lecture des fiches de l'annuaire).
    /// </summary>
    private void UpgradeToPostQuantum()
    {
        if (_folder is null || !IsAdmin || !_folder.CanWrite) return;
        int count = _folder.Journal.Entries.Count;
        var now = DateTimeOffset.UtcNow;
        if (count == _postQuantumCheckedFor && now - _lastPostQuantumCheck < TimeSpan.FromHours(1)) return;
        _postQuantumCheckedFor = count;
        _lastPostQuantumCheck = now;
        try
        {
            var who = FolderKeys.PostQuantumUpgradable(_folder.Journal.Current, _protector).Select(m => Who(m.Sid)).ToList();
            if (who.Count == 0 || Access().UpgradeToPostQuantum() is not { } record) return;
            _log($"Protection post-quantique : nouvelle version de clé {record.KeyVersion} pour {string.Join(", ", who)} ; les fichiers vont être rechiffrés.");
            RefreshIfJournalChanged();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _log("Passage en post-quantique différé : " + ex.Message);
        }
    }

    /// <summary>
    /// Agent d'un administrateur (0.25.0) : réponses aux invitations envoyées depuis ce poste, déposées par les invités dans
    /// <c>.algosafe/invitations</c> du dossier partagé. Chaque réponse est vérifiée avec le code gardé ici, puis la personne
    /// est ajoutée ; une réponse refusée est effacée (le code n'est jamais réutilisable).
    /// </summary>
    private void AcceptInvitationAnswers()
    {
        if (_folder is null || !IsAdmin) return;
        var now = DateTimeOffset.UtcNow;
        IReadOnlyList<Algosafe.Core.Invitations.PendingInvitations.Pending> pending;
        try { pending = AgentInvitations.Store.All(now, _folder.Journal.Current.FolderId); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        foreach (var p in pending)
        {
            var path = Algosafe.Core.Invitations.InvitationRules.ResponsePath(_link.SharePath, p.Invitation.Id);
            if (!File.Exists(path)) continue;
            try
            {
                var response = AgentInvitations.ReadResponse(path);
                Access().AcceptInvitation(p.Invitation, p.Code, response, now);
                AgentInvitations.Store.Remove(p.Invitation.Id);
                File.Delete(path);
                _log($"Invitation acceptée : {response.Identity.Sid} ({p.Person}), {p.Invitation.Role}");
                Notify?.Invoke(T("Invitation acceptée", "Invitation accepted"),
                    T($"{Name} : {response.Identity.Name} ({p.Person}) a rejoint le dossier comme {p.Invitation.Role.ToDisplay()}.",
                      $"{Name}: {response.Identity.Name} ({p.Person}) joined the folder as {p.Invitation.Role.ToDisplay()}."));
                RefreshIfJournalChanged();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                           or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
            {
                _log("Réponse d'invitation refusée : " + ex.Message);
                try { File.Delete(path); } catch (IOException) { }
                Notify?.Invoke(T("Réponse d'invitation refusée", "Invitation answer refused"), $"{Name} ({p.Person}) : {ex.Message}");
            }
            catch (IOException ex) { _log("Réponse d'invitation différée : " + ex.Message); }
        }
    }

    private bool _keptOnDevice;

    /// <summary>Fournisseur du stockage en ligne qui synchronise le dossier du partage (null pour un partage réseau).</summary>
    public string? CloudProvider { get; private set; }

    /// <summary>
    /// Stockage en ligne (0.26.0) : les fichiers techniques restent disponibles hors ligne (épinglés une fois par démarrage),
    /// et les copies en conflit du journal laissées par le fournisseur sont mises de côté (une seule modification gardée).
    /// </summary>
    private void SetAsideJournalCopies()
    {
        if (!_keptOnDevice)
        {
            _keptOnDevice = true;
            try
            {
                if (RemoteShares.For(_link.SharePath) is not null) CloudProvider = "WebDAV";
                else if (Algosafe.Core.Files.CloudStorage.ProviderOf(_link.SharePath) is { } root)
                {
                    CloudProvider = root.Provider;
                    var n = Algosafe.Core.Files.CloudStorage.KeepOnDevice(Path.Combine(_link.SharePath, FolderJournal.MetaDirectory));
                    _log($"Stockage en ligne {root.Provider} : {n} élément(s) technique(s) gardé(s) sur l'appareil.");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Stockage en ligne : " + ex.Message); }
        }
        try
        {
            var n = FolderJournal.SetAsideProviderCopies(_link.SharePath);
            if (CloudProvider is not null) n += FolderJournal.SetAsideBrokenTail(_link.SharePath);
            if (n == 0) return;
            _log($"{n} entrée(s) du journal en conflit mise(s) de côté (stockage en ligne), à réunir.");
            Notify?.Invoke(T("Modification simultanée de la liste d'accès", "Simultaneous change to the access list"),
                T($"{Name} : la liste d'accès a été modifiée en même temps sur deux postes. L'agent d'un administrateur va réunir les deux modifications.",
                  $"{Name}: the access list was changed on two PCs at once. An administrator's agent will merge both changes."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Copies en conflit du journal : " + ex.Message); }
    }

    /// <summary>
    /// Stockage WebDAV sans application (0.27.0) : la copie locale qui tient lieu de partage est synchronisée avant le
    /// passage (nouveautés des autres) et après (envoi de ce qui a changé ici). Injoignable : on continue sur la copie.
    /// </summary>
    private void SyncRemote(bool force)
    {
        try { RemoteShares.SyncFor(_link.SharePath, force, _log); }
        catch (IOException ex) { _log(ex.Message + T(" Les changements seront envoyés plus tard.", " Changes will be sent later.")); }
    }

    /// <summary>
    /// Stockage en ligne (0.26.0) : le journal du partage diffère de celui vérifié par ce poste parce que le fournisseur a
    /// gardé les entrées d'un autre poste à la place des siennes. Les entrées de ce poste sont mises de côté pour être réunies
    /// (<see cref="MergeLostBranches"/>), puis la chaîne du partage est acceptée au prochain passage. Sur un partage réseau,
    /// rien ne change : un administrateur choisit (<see cref="RestoreJournal"/>).
    /// </summary>
    private bool AcceptProviderReplacement()
    {
        try
        {
            if (_link.FolderId is not { } id || (Algosafe.Core.Files.CloudStorage.ProviderOf(_link.SharePath) is null && RemoteShares.For(_link.SharePath) is null)) return false;
            var pins = PinStore.Default();
            var name = id.ToString();
            FolderJournal.SetAsideProviderCopies(_link.SharePath);
            FolderJournal.SetAsideBrokenTail(_link.SharePath);
            var divergent = ChainCopies.DivergentEntries(pins, name, FolderJournal.JournalDirectory(_link.SharePath));
            if (divergent.Count == 0 || pins.LatestSeen(name) is not { } seen) return false;
            var first = long.Parse(Path.GetFileNameWithoutExtension(divergent[0]), System.Globalization.CultureInfo.InvariantCulture);
            var mine = new List<byte[]>();
            for (long i = first; i <= seen; i++) if (ChainCopies.Copy(pins, name, i) is { } bytes) mine.Add(bytes);
            var theirs = divergent.Select(f => Algosafe.Core.Files.ShareLimits.ReadAllBytes(f, Algosafe.Core.Files.ShareLimits.ChainEntry)).ToList();
            if (!JournalMerge.ReplacementAcceptable(theirs, mine, DateTimeOffset.UtcNow))
            {
                // Pas une modification simultanée : la marque de dernière entrée reste, le journal du partage est refusé.
                _log("Journal du partage remplacé par des entrées d'une personne qui n'est plus administratrice, ou trop anciennes : refusé.");
                return false;
            }
            JournalMerge.KeepReplaced(_link.SharePath, mine);
            pins.ForgetLatest(name);
            Notify?.Invoke(T("Modification simultanée de la liste d'accès", "Simultaneous change to the access list"),
                T($"{Name} : un autre administrateur a modifié la liste d'accès en même temps que vous, sur un autre poste. Les deux modifications vont être réunies automatiquement.",
                  $"{Name}: another administrator changed the access list at the same time as you, on another PC. Both changes will be merged automatically."));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidDataException)
        {
            _log("Réunion du journal impossible : " + ex.Message);
            return false;
        }
    }

    private readonly HashSet<string> _mergeSkipped = [];
    private int _mergeSkippedFor = -1;
    /// <summary>Éléments encore chiffrés avec une clé d'une modification simultanée perdue.</summary>
    public int MergePending { get; private set; }

    /// <summary>
    /// Agent d'un administrateur (0.26.0) : réunit les modifications simultanées de la liste d'accès perdues sur un stockage
    /// en ligne. La modification perdue est refaite par une nouvelle entrée signée (un retrait l'emporte toujours), puis les
    /// fichiers chiffrés entre-temps avec une clé perdue sont rechiffrés, 256 Mo au plus par passage.
    /// </summary>
    private void MergeLostBranches()
    {
        if (_folder is null || !IsAdmin || !_folder.CanWrite) return;
        // Les modifications simultanées n'arrivent que sur un stockage en ligne ou WebDAV : sur un partage réseau, CreateNew
        // fait échouer le second administrateur, et une « branche perdue » ne peut être qu'une fabrication (revue du 12/12, C1).
        if (CloudProvider is null) { MergePending = 0; return; }
        if (!Directory.Exists(JournalMerge.AsideRoot(_link.SharePath))) { MergePending = 0; return; }
        int count = _folder.Journal.Entries.Count;
        if (count != _mergeSkippedFor) { _mergeSkipped.Clear(); _mergeSkippedFor = count; }
        IReadOnlyList<LostBranch> branches;
        try { branches = JournalMerge.Find(_folder.Journal, ServiceVersion); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Réunion du journal différée : " + ex.Message); return; }
        int pending = 0;
        foreach (var b in branches)
        {
            var branchId = Convert.ToHexString(b.Tip.Hash());
            if (_mergeSkipped.Contains(branchId)) continue;
            var plan = JournalMerge.Plan(b, _folder.Journal.Current);
            if (!plan.Empty)
            {
                try
                {
                    var journal = SecureFolder.LoadJournal(_link.SharePath, PinStore.Default(), ServiceVersion);
                    plan = JournalMerge.Plan(b, journal.Current);
                    if (!plan.Empty)
                    {
                        using var key = _identities.OpenOwn(_protector);
                        using var ring = FolderKeys.Unlock(journal.Current, _protector);
                        var (record, newRing) = JournalMerge.Apply(plan, journal.Current, ring, _protector, key)!.Value;
                        newRing?.Dispose();
                        journal.Append(record);
                    }
                }
                catch (IOException ex) { _log("Réunion du journal différée : " + ex.Message); return; }
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
                {
                    _log("Réunion du journal impossible : " + ex.Message);
                    _mergeSkipped.Add(branchId);
                    continue;
                }
                var parts = new List<string>();
                if (plan.Removed.Count > 0) parts.Add(T("retrait de ", "removal of ") + string.Join(", ", plan.Removed.Select(Who)));
                if (plan.Added.Count > 0) parts.Add(T("ajout de ", "addition of ") + string.Join(", ", plan.Added.Select(Who)));
                if (plan.Changed.Count > 0) parts.Add(T("rôle ou fin d'accès de ", "role or access end of ") + string.Join(", ", plan.Changed.Select(Who)));
                var text = string.Join(" ; ", parts);
                _log("Modification simultanée réunie : " + text + (plan.NotReplayed.Count > 0 ? " ; non refait : " + string.Join(" ; ", plan.NotReplayed) : ""));
                Notify?.Invoke(T("Modifications simultanées réunies", "Simultaneous changes merged"),
                    T($"{Name} : modification refaite sur la liste gardée ({text}).", $"{Name}: change redone on the kept list ({text}).")
                    + (plan.NotReplayed.Count > 0 ? T(" À refaire à la main : ", " To redo by hand: ") + string.Join(" ; ", plan.NotReplayed) : ""));
                RefreshIfJournalChanged();
                return; // dossier rouvert : la suite au prochain passage
            }
            if (b.HasLostKeys)
            {
                Dictionary<uint, byte[]> lost;
                try { lost = JournalMerge.LostKeys(b, _protector); }
                catch (UnauthorizedAccessException) { _mergeSkipped.Add(branchId); continue; } // pas membre de la branche : un autre administrateur s'en charge
                try
                {
                    var r = _folder.ReencryptLostKeyFiles(lost, b.WriterKey, 256L * 1024 * 1024);
                    if (r.Done > 0) _log($"Modification simultanée : {r.Done} élément(s) rechiffré(s) avec la clé actuelle, {r.Remaining} restant(s).");
                    foreach (var e in r.Errors.Where(_reencryptErrors.Add)) _log("Rechiffrement impossible : " + e);
                    if (r.Remaining > 0) { pending += r.Remaining; continue; }
                }
                finally { foreach (var k in lost.Values) System.Security.Cryptography.CryptographicOperations.ZeroMemory(k); }
            }
            if (plan.Empty && plan.NotReplayed.Count > 0)
                Notify?.Invoke(T("Modifications simultanées : à refaire", "Simultaneous changes: to redo"),
                    T($"{Name} : à refaire à la main si c'était voulu : ", $"{Name}: to redo by hand if it was intended: ") + string.Join(" ; ", plan.NotReplayed));
            try
            {
                JournalMerge.MarkMerged(b, _link.SharePath);
                _log($"Modification simultanée du {b.Tip.Timestamp.ToLocalTime():dd/MM HH:mm} entièrement réunie.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Réunion du journal : " + ex.Message); }
        }
        MergePending = pending;
    }

    /// <summary>Copies en conflit des fichiers (stockage en ligne) rangées dans les versions précédentes, avec un avis.</summary>
    private void AdoptProviderCopies()
    {
        if (_folder is null) return;
        try
        {
            var names = _folder.AdoptProviderCopies();
            if (names.Count == 0) return;
            _log($"Copies en conflit du fournisseur rangées dans les versions précédentes : {string.Join(", ", names)}");
            Notify?.Invoke(T("Modification simultanée", "Simultaneous change"),
                T($"{Name} : {string.Join(", ", names.Take(3))}{(names.Count > 3 ? "…" : "")} modifié(s) en même temps sur deux postes. L'autre version est dans « Versions précédentes ».",
                  $"{Name}: {string.Join(", ", names.Take(3))}{(names.Count > 3 ? "…" : "")} changed at the same time on two PCs. The other version is under \"Previous versions\"."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Copies en conflit : " + ex.Message); }
    }

    private DateOnly _domainWarned;

    /// <summary>
    /// Agent d'un administrateur du domaine, quand la liste des services n'autorise que les comptes du domaine (0.24.0) : les
    /// membres hors domaine ajoutés après la règle sont retirés tout de suite, les autres à la fin du préavis (prévenu chaque jour).
    /// </summary>
    private void RemoveOutOfDomainMembers()
    {
        if (_folder is null || !IsAdmin || DomainRule is not { } rule || !rule.Allows(_folder.MySid)) return;
        var now = DateTimeOffset.UtcNow;
        var current = _folder.Journal.Current;
        var outside = FolderKeys.OutOfDomain(current, rule);
        if (outside.Count == 0) return;
        var due = FolderKeys.OutOfDomainDue(_folder.Journal.Entries, rule, now);
        var owner = outside.FirstOrDefault(m => m.Role == Role.Owner);
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (owner is not null && _domainWarned != today)
            Warn(T($"Le propriétaire de « {Name} » ({Who(owner.Sid)}) n'est pas un compte du domaine : il doit transmettre la propriété à un compte du domaine.",
                   $"The owner of \"{Name}\" ({Who(owner.Sid)}) is not a domain account: they must hand ownership over to a domain account."));
        if (due.Count == 0)
        {
            var waiting = outside.Where(m => m.Role != Role.Owner).ToList();
            if (waiting.Count == 0 || _domainWarned == today) { _domainWarned = today; return; }
            _domainWarned = today;
            Notify?.Invoke(T("Comptes hors domaine", "Accounts outside the domain"),
                T($"{Name} : votre organisation n'autorise que les comptes de son domaine. Accès retiré le {rule.RemovalDate.LocalDateTime:dd/MM/yyyy} à : {string.Join(", ", waiting.Select(m => Who(m.Sid)))}.",
                  $"{Name}: your organisation only allows accounts of its domain. Access removed on {rule.RemovalDate.LocalDateTime:yyyy-MM-dd} for: {string.Join(", ", waiting.Select(m => Who(m.Sid)))}."));
            return;
        }
        _domainWarned = today;
        try
        {
            if (Access().RemoveOutOfDomain(now) is null) return;
            var who = string.Join(", ", due.Select(m => Who(m.Sid)));
            _log($"Comptes hors domaine retirés (règle de la liste des services) : {who}");
            Notify?.Invoke(T("Comptes hors domaine retirés", "Accounts outside the domain removed"),
                T($"{Name} : accès retiré à {who} (votre organisation n'autorise que les comptes de son domaine). Les fichiers vont être rechiffrés.",
                  $"{Name}: access removed for {who} (your organisation only allows accounts of its domain). The files will be re-encrypted."));
            RefreshIfJournalChanged();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _log("Retrait des comptes hors domaine différé : " + ex.Message);
        }
    }

    private DateTimeOffset _lastTidy = DateTimeOffset.MinValue;

    /// <summary>
    /// Toutes les 10 minutes : le dossier du partage ne montre que les fichiers (éléments techniques cachés) et l'avis
    /// « Fichiers chiffrés par Algosafe » (voir <see cref="Algosafe.Core.Files.ShareView"/>). Les dossiers créés avant la 0.19.0 sont mis en
    /// ordre au premier passage.
    /// </summary>
    private void TidyShareView()
    {
        if (DateTimeOffset.UtcNow - _lastTidy < TimeSpan.FromMinutes(10)) return;
        _lastTidy = DateTimeOffset.UtcNow;
        if (Algosafe.Core.Files.ShareView.Tidy(_link.SharePath, English) is > 0 and var n)
            _log($"Dossier du partage mis en ordre ({n} élément(s) : avis, éléments techniques cachés).");
    }

    private readonly HashSet<string> _shortcutWarned = [];

    /// <summary>desktop.ini et target.lnk du dossier du partage (dossier transparent) : altérés, remis ou signalés.</summary>
    private void WatchShareShortcut()
    {
        string? found;
        try { found = ShareRedirect.Watch(_link); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        { found = null; _log("Vérification du dossier transparent impossible : " + ex.Message); }
        CheckIntranetOnce();
        if (found is null) { _shortcutWarned.Clear(); return; }
        _log("Dossier transparent : " + found);
        if (_shortcutWarned.Add(found))
            Notify?.Invoke(T("Dossier du partage modifié", "Share folder changed"), $"{Name} : {found}");
    }

    private bool _intranetChecked;

    /// <summary>
    /// Partage désigné par une adresse IP, un nom à points ou un lecteur réseau : Windows le classe en zone Internet et
    /// demande confirmation à l'ouverture du dossier (raccourci de dossier du dossier transparent, mais aussi raccourcis
    /// et fichiers ouverts depuis le partage). Une fois par démarrage, que le dossier soit transparent ou non : le
    /// serveur est ajouté aux sites intranet du compte, et l'utilisateur est prévenu (rouvrir la session, ou zone
    /// Internet imposée).
    /// </summary>
    private void CheckIntranetOnce()
    {
        if (_intranetChecked) return;
        _intranetChecked = true;
        if (ShareRedirect.CheckIntranet(_link.SharePath, _log) is { } message)
            Notify?.Invoke(T("Ouverture du dossier sans avertissement de Windows", "Opening the folder without a Windows warning"), $"{Name} : {message}");
    }

    private bool _accessLost;

    /// <summary>
    /// Plus d'accès au dossier (retrait ou fin d'accès temporaire) : ce poste efface de lui-même les copies en clair non
    /// modifiées, la copie chiffrée hors ligne et l'index de recherche. Les fichiers modifiés et pas encore envoyés restent
    /// (ils sont à l'utilisateur) : il est prévenu une fois.
    /// </summary>
    private void ClearAfterAccessLoss(string why)
    {
        DropIndex();
        CloseMirror();
        try { if (EncryptedMirror.Delete(MirrorPath)) _log("Copie chiffrée hors ligne effacée (plus d'accès au dossier)."); }
        catch (IOException ex) { _log("Copie chiffrée non effacée : " + ex.Message); }
        var actions = SyncEngine.PurgeOfflineCopies(_view, _state, TimeSpan.Zero, DateTimeOffset.UtcNow, "plus d'accès au dossier");
        foreach (var a in actions) _log(Line(a));
        if (actions.Count > 0) { try { _state.Save(_statePath); } catch (IOException) { } }
        if (_accessLost) return;
        _accessLost = true;
        int kept = _view.Enumerate().Count(f => f.IsHydrated);
        Notify?.Invoke(T("Accès au dossier terminé", "Folder access ended"), T($"{why} Les copies de « {Name} » sur ce poste ont été effacées."
            + (kept > 0 ? $" {kept} fichier(s) modifié(s) ou ouvert(s) restent dans le dossier : enregistrez-les ailleurs si besoin, ils ne seront plus synchronisés." : ""),
            $"{why} The copies of \"{Name}\" on this PC have been erased."
            + (kept > 0 ? $" {kept} modified or open file(s) remain in the folder: save them elsewhere if needed, they will no longer be synchronised." : "")));
    }

    // ---------- Retrait du chiffrement ----------

    /// <summary>Retrait du chiffrement lancé depuis ce poste : aucune synchronisation pendant l'opération.</summary>
    private volatile bool _removingHere;
    private bool _decryptedSeen;

    /// <summary>Marque de retrait du chiffrement trouvée sur le partage (null : aucune).</summary>
    public DecryptionMark? Decryption { get; private set; }

    /// <summary>Le chiffrement du dossier a été retiré par un administrateur : l'application détache le dossier de ce poste.</summary>
    public event Action<FolderAgent, DecryptionMark>? Decrypted;

    /// <summary>Fichiers modifiés ou ouverts restés dans le dossier local (après l'effacement des copies inchangées).</summary>
    public int KeptLocalFiles { get { try { return _view.Enumerate().Count(f => f.IsHydrated); } catch (IOException) { return 0; } } }

    /// <summary>
    /// Une marque signée par un administrateur dit que le chiffrement est retiré ou en cours de retrait : on ne synchronise
    /// plus (les fichiers chiffrés disparaissent du partage, ce n'est pas une suppression). Une fois fini, les copies
    /// inchangées du poste sont effacées et l'application détache le dossier.
    /// </summary>
    private bool CheckDecryption()
    {
        if (_link.FolderId is not { } id) return false;
        DecryptionMark? mark;
        try
        {
            if (_services is null) { try { LoadServices(); } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { } }
            mark = FolderDecryption.Check(_link.SharePath, PinStore.Default(), id, ServiceVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        Decryption = mark;
        if (mark is null) return false;
        HasProblem = false;
        if (!mark.Finished)
        {
            LastStatus = mark.Sid == MySid
                ? T("retrait du chiffrement interrompu : à reprendre (menu du dossier)", "encryption removal interrupted: resume it (folder menu)")
                : T($"retrait du chiffrement en cours par {Who(mark.Sid)}", $"encryption being removed by {Who(mark.Sid)}");
            return true;
        }
        LastStatus = T("chiffrement retiré", "encryption removed");
        if (_decryptedSeen) return true;
        _decryptedSeen = true;
        _log($"Chiffrement du dossier retiré par {Who(mark.Sid)} le {mark.At.LocalDateTime:dd/MM/yyyy HH:mm} : le dossier va être détaché de ce poste.");
        DropIndex();
        CloseMirror();
        try { EncryptedMirror.Delete(MirrorPath); } catch (IOException ex) { _log("Copie chiffrée non effacée : " + ex.Message); }
        var actions = SyncEngine.PurgeOfflineCopies(_view, _state, TimeSpan.Zero, DateTimeOffset.UtcNow, "chiffrement retiré");
        foreach (var a in actions) _log(Line(a));
        if (actions.Count > 0) { try { _state.Save(_statePath); } catch (IOException) { } }
        Decrypted?.Invoke(this, mark);
        return true;
    }

    /// <summary>Inventaire avant le retrait du chiffrement (refus éventuels, nombre de fichiers, versions, corbeille).</summary>
    public FolderDecryption.Survey InspectRemoval()
    {
        var folder = _folder ?? throw new InvalidOperationException(T("Le dossier n'est pas ouvert (partage injoignable ?).", "The folder is not open (share unreachable?)."));
        return FolderDecryption.Inspect(folder);
    }

    /// <summary>
    /// Retire le chiffrement du dossier, sur place (administrateurs seulement). Les dernières modifications de ce poste sont
    /// d'abord envoyées ; ensuite plus rien n'est synchronisé. On peut arrêter et reprendre.
    /// </summary>
    public FolderDecryption.Result RemoveEncryption(IProgress<Algosafe.Core.Text.WorkProgress>? progress, CancellationToken cancel)
    {
        SecureFolder folder;
        lock (_syncLock)
        {
            if (Decryption is not { Finished: false }) Run(); // dernières modifications de ce poste envoyées
            if (_folder is null) OpenFolder(); // reprise : le passage s'arrête à la marque, sans rouvrir le dossier
            folder = _folder ?? throw new InvalidOperationException(T("Le dossier n'est pas ouvert (partage injoignable ?).", "The folder is not open (share unreachable?)."));
            _removingHere = true;
        }
        try
        {
            _log("Retrait du chiffrement : début.");
            var result = FolderDecryption.Run(folder, progress, cancel);
            _log($"Retrait du chiffrement : {result.Decrypted} fichier(s) déchiffré(s), {result.Failed.Count} refusé(s), {result.NotDone} pas encore fait(s)"
                 + (result.Finished ? " ; terminé." : " ; à reprendre."));
            foreach (var (path, reason) in result.Failed) _log($"Resté chiffré : {Names.Of(path)} ({reason})");
            return result;
        }
        finally
        {
            _removingHere = false;
            SyncNow(); // marque relue : « à reprendre », ou chiffrement retiré (dossier détaché)
        }
    }

    private DateOnly _expiryWarned;

    /// <summary>Mon accès est temporaire et se termine dans moins de 3 jours : prévenir une fois par jour.</summary>
    private void WarnOwnExpiry()
    {
        if (_folder?.Journal.Current.Member(_folder.MySid)?.Expires is not { } end) return;
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (end - DateTimeOffset.UtcNow > TimeSpan.FromDays(3) || _expiryWarned == today) return;
        _expiryWarned = today;
        Notify?.Invoke(T("Accès temporaire", "Temporary access"), T($"Votre accès à « {Name} » se termine le {end.LocalDateTime:dd/MM à HH:mm}. "
            + "Ses copies sur ce poste seront alors effacées : enregistrez votre travail ; un administrateur du dossier peut prolonger l'accès.",
            $"Your access to \"{Name}\" ends on {end.LocalDateTime:dd/MM} at {end.LocalDateTime:HH:mm}. "
            + "Its copies on this PC will then be erased: save your work; an administrator of the folder can extend the access."));
    }

    private HashSet<string> _togetherSeen = [];

    /// <summary>Compte Windows (DOMAINE\nom) d'un SID, ou le SID s'il ne se résout pas (hors réseau).</summary>
    internal static string Who(string sid) => People.Name(sid);

    /// <summary>Qui a ouvert le fichier : « vous (autre poste) » quand c'est ce même compte sur un autre PC.</summary>
    private string Who(OpenMark m) => m.Sid == MySid ? T("vous, sur un autre poste", "you, on another PC") : Who(m.Sid);

    /// <summary>Fichiers ouverts sur d'autres postes : nom local, compte, depuis quand.</summary>
    public List<(string Name, string Who, DateTimeOffset Since)> OpenElsewhere()
    {
        var engine = _engine;
        if (engine is null) return [];
        return engine.OpenElsewhere.SelectMany(kv => kv.Value.Select(m =>
                (_state.Items.TryGetValue(kv.Key, out var item) ? item.Name : "(fichier)", Who(m), m.At)))
            .OrderBy(x => x.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Ouvert ici et sur un autre poste : l'utilisateur est prévenu une fois, tant que cela dure.</summary>
    private void WarnOpenedTogether()
    {
        var current = new HashSet<string>();
        foreach (var (name, others) in _engine!.OpenedTogether)
            foreach (var m in others)
            {
                var key = $"{m.FileId}|{m.Sid}|{m.Pc}";
                current.Add(key);
                if (!_togetherSeen.Contains(key))
                    Notify?.Invoke(T("Fichier ouvert sur un autre poste", "File open on another PC"),
                        T($"« {name} » est aussi ouvert par {Who(m)} (depuis {m.At.ToLocalTime():HH:mm}). Si vous l'enregistrez tous les deux, "
                        + "votre version sera gardée en copie « (conflit …) » : rien n'est perdu, mais il faudra choisir.",
                        $"\"{name}\" is also open by {Who(m)} (since {m.At.ToLocalTime():HH:mm}). If you both save it, "
                        + "your version will be kept as a \"(conflit …)\" copy: nothing is lost, but you will have to choose."));
            }
        _togetherSeen = current;
    }

    private int _reencryptedFor = -1;
    private readonly HashSet<string> _reencryptErrors = [];
    /// <summary>Éléments encore chiffrés avec une clé qu'un ancien membre (ou un ancien cadre) connaît.</summary>
    public int ReencryptPending { get; private set; }

    /// <summary>
    /// Agent d'un administrateur : après le retrait d'un membre, le remplacement d'une clé de récupération ou le passage
    /// en post-quantique, les
    /// fichiers existants sont rechiffrés avec la nouvelle clé, 256 Mo au plus par passage, pour qu'une personne qui n'a
    /// plus accès ne puisse pas les lire avec les anciennes clés (si elle garde des droits NTFS sur le partage).
    /// </summary>
    private void ReencryptAfterRemoval()
    {
        if (_folder is null || !IsAdmin || !_folder.CanWrite) return;
        int count = _folder.Journal.Entries.Count;
        if (count == _reencryptedFor) return;
        var below = _folder.Journal.RevokedBelow();
        if (below == 0) { _reencryptedFor = count; ReencryptPending = 0; return; }
        var r = _folder.ReencryptOldFiles(below, 256L * 1024 * 1024);
        if (r.Done > 0) _log($"Rechiffrement (retrait ou passage en post-quantique) : {r.Done} élément(s) rechiffré(s), {r.Remaining} restant(s).");
        foreach (var e in r.Errors.Where(_reencryptErrors.Add)) _log("Rechiffrement impossible : " + e);
        ReencryptPending = r.Remaining;
        if (r.Remaining == 0) _reencryptedFor = count;
        else if (r.Done == 0) _reencryptedFor = count; // seulement des éléments illisibles : pas de nouvel essai avant le prochain changement
    }

    /// <summary>Mode parano sans partage : les fichiers ouverts depuis la copie chiffrée sont effacés une fois fermés.</summary>
    private void ApplyParanoidOffline()
    {
        if (!Paranoid) return;
        var actions = SyncEngine.PurgeOfflineCopies(_view, _state, SyncEngine.ParanoidPurgeDelay, DateTimeOffset.UtcNow, "mode parano");
        foreach (var a in actions) _log(Line(a));
        if (actions.Count > 0) { try { _state.Save(_statePath); } catch (IOException) { } }
    }

    /// <summary>Plus de 7 jours sans partage : les copies en clair non modifiées sont effacées (et la copie chiffrée).</summary>
    private void ApplyOfflineLimit()
    {
        if (_link.OfflineLimit is not { } limit) return; // « sans limite », choisi en connaissance de cause
        if (_state.LastOnline is not { } last || DateTimeOffset.UtcNow - last < limit) return;
        CloseMirror();
        try { if (EncryptedMirror.Delete(MirrorPath)) _log("Copie chiffrée hors ligne effacée (trop longtemps sans partage)."); }
        catch (IOException ex) { _log("Copie chiffrée non effacée : " + ex.Message); }
        var actions = SyncEngine.PurgeOfflineCopies(_view, _state);
        foreach (var a in actions) _log(Line(a));
        if (actions.Count > 0) { try { _state.Save(_statePath); } catch (IOException) { } }
        LastStatus = T($"hors ligne depuis le {last.ToLocalTime():dd/MM}", $"offline since {last.ToLocalTime():dd/MM}");
    }

    public void Dispose()
    {
        _indexStop.Cancel();
        _timer.Dispose();
        _debounce.Dispose();
        _localWatcher.Dispose();
        _shareWatcher?.Dispose();
        try { PurgePlainCopiesNow("arrêt de l'agent"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _root.Dispose();
        CloseMirror();
        try { if (_engine is not null) _engine.SaveState(_statePath); else _state.Save(_statePath); } catch (IOException) { }
        _folder?.Dispose();
    }
}
