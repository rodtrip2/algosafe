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

// Journal de clés : accès, versions connues, réparation d'un journal raccourci ou divergent.
internal sealed partial class FolderAgent
{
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
}
