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

// Retrait du chiffrement d'un dossier (déchiffrement complet).
internal sealed partial class FolderAgent
{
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
}
