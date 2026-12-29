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

// Contrôles et alertes périodiques : clé personnelle, sauvegarde, avis, raccourcis, intranet, perte d'accès, ouvertures simultanées.
internal sealed partial class FolderAgent
{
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
                Notify?.Invoke(NoticeTarget.Fingerprint, T("Fausse identité certifiée à votre nom ?", "Fake identity certified in your name?"),
                    T($"Une clé qui n'est pas la vôtre a été certifiée à votre nom par {string.Join(", ", foreign.Select(People.Name))}. Prévenez l'installateur du parc tout de suite.",
                      $"A key that is not yours was certified in your name by {string.Join(", ", foreign.Select(People.Name))}. Tell the fleet installer right away."));
            }
            if (!access.OwnKeyMismatch(key.PublicKey)) return;
            _log("[Garde-fou] La clé de signature notée pour ce compte dans la liste d'accès n'est pas la sienne.");
            Notify?.Invoke(NoticeTarget.Members, T("Clé inattendue à votre nom", "Unexpected key in your name"),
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
        Notify?.Invoke(NoticeTarget.Backup, T("Dossier non sauvegardé", "Folder not backed up"), T($"« {Name} » n'a été sauvegardé par personne depuis {days} jours. Branchez votre disque de sauvegarde ou demandez à un membre.", $"\"{Name}\" has not been backed up by anyone for {days} days. Plug in your backup disk or ask a member."));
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
            Notify?.Invoke(NoticeTarget.Folder, T("Dossier du partage modifié", "Share folder changed"), $"{Name} : {found}");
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
            Notify?.Invoke(NoticeTarget.Folder, T("Ouverture du dossier sans avertissement de Windows", "Opening the folder without a Windows warning"), $"{Name} : {message}");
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
        Notify?.Invoke(NoticeTarget.Explorer, T("Accès au dossier terminé", "Folder access ended"), T($"{why} Les copies de « {Name} » sur ce poste ont été effacées."
            + (kept > 0 ? $" {kept} fichier(s) modifié(s) ou ouvert(s) restent dans le dossier : enregistrez-les ailleurs si besoin, ils ne seront plus synchronisés." : ""),
            $"{why} The copies of \"{Name}\" on this PC have been erased."
            + (kept > 0 ? $" {kept} modified or open file(s) remain in the folder: save them elsewhere if needed, they will no longer be synchronised." : "")));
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
                    Notify?.Invoke(NoticeTarget.OpenElsewhere, T("Fichier ouvert sur un autre poste", "File open on another PC"),
                        T($"« {name} » est aussi ouvert par {Who(m)} (depuis {m.At.ToLocalTime():HH:mm}). Si vous l'enregistrez tous les deux, "
                        + "votre version sera gardée en copie « (conflit …) » : rien n'est perdu, mais il faudra choisir.",
                        $"\"{name}\" is also open by {Who(m)} (since {m.At.ToLocalTime():HH:mm}). If you both save it, "
                        + "your version will be kept as a \"(conflit …)\" copy: nothing is lost, but you will have to choose."));
            }
        _togetherSeen = current;
    }
}
