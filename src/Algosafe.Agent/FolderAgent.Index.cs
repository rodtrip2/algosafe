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

// Index de recherche du contenu et copie chiffrée hors ligne (mode parano).
internal sealed partial class FolderAgent
{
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
        lock (_syncLock)
        {
            if (_folder != folder) return; // dossier rouvert ou fermé entre-temps
            files = folder.List().Select(e => new Algosafe.Core.Search.ContentIndex.Source(e.FileId, e.Name, e.VersionTag, e.Length)).ToList();
        }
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
}
