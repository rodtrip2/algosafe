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

// Service du dossier, liste des services, clés de récupération et droits NTFS.
internal sealed partial class FolderAgent
{
    /// <summary>Ce qui permet de récupérer le dossier si son propriétaire ou ses membres perdent leur compte.</summary>
    public sealed record RecoveryInfo(string? Service, IReadOnlyList<string> Labels, bool IsOwner, IReadOnlyList<string> OtherServices, string? ServicesProblem);

    /// <summary>Service du dossier, clés de récupération et services proposés pour un changement (null si le partage est injoignable).</summary>
    public RecoveryInfo? Recovery()
    {
        SecureFolder? folder;
        folder = CurrentFolder;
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
            Notify?.Invoke(NoticeTarget.Services, T("Nouveau responsable des services", "New head of departments"),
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
                Notify?.Invoke(NoticeTarget.Recovery, T("Clés de récupération à confirmer", "Recovery keys to confirm"),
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
            Notify?.Invoke(NoticeTarget.Folder, T("Clés de récupération mises à jour", "Recovery keys updated"),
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
}
