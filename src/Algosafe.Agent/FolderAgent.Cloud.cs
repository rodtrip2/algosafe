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

// Dossier placé dans un service de stockage en ligne : copies écartées, remplacements, branches perdues du journal.
internal sealed partial class FolderAgent
{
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
            Notify?.Invoke(NoticeTarget.Members, T("Modification simultanée de la liste d'accès", "Simultaneous change to the access list"),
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
            Notify?.Invoke(NoticeTarget.Members, T("Modification simultanée de la liste d'accès", "Simultaneous change to the access list"),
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
                Notify?.Invoke(NoticeTarget.Members, T("Modifications simultanées réunies", "Simultaneous changes merged"),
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
                Notify?.Invoke(NoticeTarget.Members, T("Modifications simultanées : à refaire", "Simultaneous changes: to redo"),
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
            Notify?.Invoke(NoticeTarget.Versions, T("Modification simultanée", "Simultaneous change"),
                T($"{Name} : {string.Join(", ", names.Take(3))}{(names.Count > 3 ? "…" : "")} modifié(s) en même temps sur deux postes. L'autre version est dans « Versions précédentes ».",
                  $"{Name}: {string.Join(", ", names.Take(3))}{(names.Count > 3 ? "…" : "")} changed at the same time on two PCs. The other version is under \"Previous versions\"."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Copies en conflit : " + ex.Message); }
    }
}
