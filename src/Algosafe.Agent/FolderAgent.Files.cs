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

// Actions sur les fichiers : sauvegarde, conflits, versions, vérification, activité, corbeille, fichiers en clair.
internal sealed partial class FolderAgent
{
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

    /// <summary>Fichiers modifiés sur ce poste d'un coup, pas envoyés par le garde-fou rançongiciel (dernier passage).</summary>
    public int HeldModifications => _engine?.HeldModifications ?? 0;

    private int _heldModifiedNotified;

    /// <summary>Où sont mis de côté les fichiers du poste quand la version du partage est remise.</summary>
    public string? AsideDirectory => _engine?.AsideDirectory;

    /// <summary>Décision sur les modifications retenues : les envoyer, ou remettre la version du partage (fichiers du poste mis de côté).</summary>
    public void DecideModifications(bool send)
    {
        lock (_syncLock)
        {
            if (_engine is null) return;
            if (send) _engine.ConfirmModifications = true; else _engine.RevertModifications = true;
            _log($"Modifications en attente ({HeldModifications}) : {(send ? "envoi confirmé par l'utilisateur" : "version du partage à remettre")}.");
            Run();
        }
    }

    /// <summary>Ce que donnerait « Remettre le dossier à une date » (null si le partage est injoignable).</summary>
    public RollbackPlan? PlanRollback(DateTimeOffset at)
    {
        SecureFolder? folder;
        folder = CurrentFolder;
        return folder is null ? null : FolderRollback.Plan(folder, at);
    }

    /// <summary>Remet le dossier à la date du plan ; renvoie les problèmes. À lancer hors du fil de l'interface.</summary>
    public List<string> ApplyRollback(RollbackPlan plan, Action<int, int>? progress = null)
    {
        SecureFolder? folder;
        folder = CurrentFolder;
        if (folder is null) throw new IOException(T("Partage injoignable.", "Share unreachable."));
        _log($"Dossier remis au {plan.At.ToLocalTime():dd/MM/yyyy HH:mm} : {plan.Versions.Count} version(s), {plan.FromTrash.Count} élément(s) de la corbeille.");
        var problems = FolderRollback.Apply(folder, plan, progress);
        foreach (var p in problems) _log("  problème : " + p);
        SyncNow(); // attend un passage en cours : deux passages à la fois se gêneraient
        return problems;
    }

    /// <summary>Éléments disparus de ce poste d'un coup, gardés sur le partage par le garde-fou (dernier passage).</summary>
    public int HeldLocalDeletions => _engine?.HeldLocalDeletions ?? 0;

    private int _heldLocalNotified;

    /// <summary>
    /// Décision sur les suppressions faites sur ce poste : <paramref name="deleteFromShare"/> les met dans la corbeille du
    /// partage (pour tout le monde), sinon les éléments sont remis sur ce poste depuis le partage.
    /// </summary>
    public void DecideLocalDeletions(bool deleteFromShare)
    {
        lock (_syncLock)
        {
            if (_engine is null) return;
            if (deleteFromShare) _engine.ConfirmLocalMassDeletion = true; else _engine.RestoreLocalMassDeletion = true;
            _log($"Suppressions faites sur ce poste ({HeldLocalDeletions}) : {(deleteFromShare ? "confirmées par l'utilisateur" : "à remettre depuis le partage")}.");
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
        var unreadable = new List<string>();
        PlainFiles = _folder.FindPlainFiles(unreadable); // un sous-dossier illisible n'arrête pas le contrôle des autres
        foreach (var d in unreadable.Where(d => _plainSeen.Add(d))) _log("Sous-dossier en clair illisible avec les droits de ce compte : " + Names.Of(d));
        CheckNestedFolders();
        var fresh = PlainFiles.Where(p => _plainSeen.Add(p.PhysicalPath)).ToList();
        if (fresh.Count == 0) return;
        foreach (var p in fresh) _log("Fichier en clair sur le partage : " + Names.Of(p.PhysicalPath));
        Notify?.Invoke(NoticeTarget.PlainFiles, T("Fichier en clair sur le partage", "Unencrypted file on the share"),
            $"{Name}: {string.Join(", ", fresh.Take(3).Select(p => p.LogicalPath))}{(fresh.Count > 3 ? T($" et {fresh.Count - 3} autre(s)", $" and {fresh.Count - 3} more") : "")}. "
            + (CanWrite ? T("Menu Algosafe > dossier > « Fichiers en clair » pour les chiffrer.", "Algosafe menu > folder > \"Unencrypted files\" to encrypt them.") : T("Prévenez un rédacteur du dossier.", "Tell an editor of the folder.")));
    }

    /// <summary>Dossiers Algosafe rangés dans celui-ci et chiffrés par erreur avec lui (0.50.0 et avant), à remettre en place.</summary>
    public IReadOnlyList<NestedFolderRepair.Nested> NestedFolders { get; private set; } = [];

    private bool _nestedNotified;

    private void CheckNestedFolders()
    {
        if (_folder is null) return;
        NestedFolders = NestedFolderRepair.Find(_folder.List());
        if (NestedFolders.Count == 0 || _nestedNotified) return;
        _nestedNotified = true;
        foreach (var n in NestedFolders) _log($"Dossier Algosafe chiffré par erreur dans celui-ci : {Names.Of(n.LogicalPath)} ({n.Files} fichier(s)).");
        Notify?.Invoke(NoticeTarget.Nested, T("Dossier Algosafe à remettre en place", "Algosafe folder to put back"),
            T($"{Name} : « {NestedFolders[0].LogicalPath} » a été chiffré une seconde fois avec ce dossier. Rien n'est perdu : menu Algosafe > dossier > « Remettre en place » pour le rendre de nouveau joignable.",
              $"{Name}: \"{NestedFolders[0].LogicalPath}\" was encrypted a second time with this folder. Nothing is lost: Algosafe menu > folder > \"Put back\" to make it reachable again."));
    }

    /// <summary>Remet en place sur le partage un dossier Algosafe chiffré par erreur dans celui-ci (voir <see cref="NestedFolderRepair"/>).</summary>
    public NestedFolderRepair.Result PutBackNested(NestedFolderRepair.Nested nested, IProgress<Algosafe.Core.Text.WorkProgress>? progress = null, CancellationToken cancel = default)
    {
        NestedFolderRepair.Result r;
        lock (_syncLock)
        {
            var folder = _folder;
            if (folder is null || !folder.CanWrite) throw new UnauthorizedAccessException(T("Il faut le droit d'écrire dans ce dossier.", "You need the right to write in this folder."));
            r = NestedFolderRepair.Restore(folder, nested, progress, cancel);
            _log($"Remise en place de {Names.Of(nested.LogicalPath)} : {r.Restored} fichier(s), {r.Failed.Count} échec(s), copie à la corbeille : {r.Trashed}.");
            NestedFolders = NestedFolderRepair.Find(folder.List());
            _lastPlainCheck = DateTimeOffset.MinValue;
            Run();
        }
        return r;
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
        folder = CurrentFolder;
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
        folder = CurrentFolder;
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
    public int EmptyTrash(Action<int, int>? progress = null)
    {
        lock (_syncLock)
        {
            if (_folder is null) throw new IOException(T("Le partage est injoignable.", "The share is unreachable."));
            if (!IsAdmin || !_folder.CanWrite) throw new UnauthorizedAccessException(T("Seuls les administrateurs du dossier vident sa corbeille.", "Only the folder's administrators can empty its recycle bin."));
            var n = _folder.PurgeTrash(TimeSpan.Zero, progress: progress);
            _log($"Corbeille vidée par l'utilisateur : {n} élément(s) effacé(s) définitivement.");
            return n;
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

    /// <summary>
    /// Chiffre les fichiers en clair signalés et les retire du partage. Un fichier qui échoue (effacement refusé par le
    /// serveur, fichier ouvert…) reste en clair et figure dans <see cref="Algosafe.Core.Sync.FolderImport.Result.Failed"/> :
    /// les suivants sont quand même traités. Le verrou des passages est relâché entre deux fichiers, pour que l'agent
    /// continue de synchroniser et de répondre pendant un long chiffrement ; un arrêt prend effet entre deux fichiers.
    /// </summary>
    public Algosafe.Core.Sync.FolderImport.Result EncryptPlainFiles(IProgress<Algosafe.Core.Text.WorkProgress>? progress = null, CancellationToken cancel = default,
        IReadOnlySet<string>? skip = null)
    {
        SecureFolder? folder;
        List<SecureFolder.PlainFile> plain;
        List<(string Path, string Reason)> failed;
        int skipped;
        SecureFolder.PlainBatch batch;
        lock (_syncLock)
        {
            folder = _folder;
            if (folder is null || !folder.CanWrite) throw new UnauthorizedAccessException(T("Il faut le droit d'écrire dans ce dossier.", "You need the right to write in this folder."));
            (plain, failed, skipped) = Algosafe.Core.Sync.FolderImport.Sort(folder, skip);
            batch = folder.StartPlainBatch();
        }
        int n = 0, tried = 0;
        long bytes = 0;
        long Weight(SecureFolder.PlainFile p) => SecureFolder.EncryptPasses * p.Length + 256 * 1024;
        var counter = new Algosafe.Core.Text.ProgressCounter(progress, plain.Sum(Weight), plain.Count);
        for (int i = 0; i < plain.Count; i++)
        {
            if (cancel.IsCancellationRequested) break;
            var p = plain[i];
            counter.Begin(i, p.LogicalPath, p.Length, Weight(p));
            lock (_syncLock)
            {
                if (!ReferenceEquals(_folder, folder)) break; // dossier fermé ou rouvert entre-temps
                tried++;
                try
                {
                    folder.EncryptPlainFile(p, counter.Add, batch);
                    _log("Chiffré et retiré du partage : " + Names.Of(p.PhysicalPath));
                    n++;
                    bytes += p.Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
                {
                    // Le message cite le chemin en clair : seuls le type et le code de la cause vont au journal.
                    var cause = ex.InnerException ?? ex;
                    _log($"Resté en clair : {Names.Of(p.PhysicalPath)} — {cause.GetType().Name} (0x{cause.HResult:X8})");
                    failed.Add((p.LogicalPath, ex.Message));
                }
            }
            counter.End();
        }
        if (!cancel.IsCancellationRequested) counter.Finish(plain.Count);
        lock (_syncLock)
        {
            _lastPlainCheck = DateTimeOffset.MinValue;
            PlainFiles = [];
            Run();
        }
        return new Algosafe.Core.Sync.FolderImport.Result(n, bytes, failed, plain.Count - tried, skipped);
    }
}
