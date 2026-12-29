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

// Emplacement du dossier sur le partage : renommage, déplacement, dossier introuvable ou déplacé.
internal sealed partial class FolderAgent
{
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
            Notify?.Invoke(NoticeTarget.Folder, T("Dossier déplacé sans Algosafe", "Folder moved without Algosafe"),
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
            Notify?.Invoke(NoticeTarget.Folder, T("Dossier renommé à la main sur le partage", "Folder renamed by hand on the share"),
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
}
