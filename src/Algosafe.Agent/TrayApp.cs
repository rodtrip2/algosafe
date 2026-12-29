using System.Diagnostics;
using System.Runtime.InteropServices;
using Algosafe.Core.Keys;
using Microsoft.Win32;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>Icône de la zone de notification et ses menus.</summary>
internal sealed partial class TrayApp : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly List<FolderAgent> _agents = [];
    private readonly Action<string> _log;
    private readonly SynchronizationContext _ui;
    private readonly AgentConfig _config;
    private readonly UpdateService _updates;
    private readonly ReleaseWatcher _releases;
    private readonly BackupService _backup;
    private readonly System.Threading.Timer _fleetTimer;
    private Algosafe.Core.Fleet.FleetSettings _fleet = Algosafe.Core.Fleet.FleetSettings.None;
    private enum FleetRole { None, Installer, CanCreate }
    private FleetRole _fleetRole;
    private readonly IDisposable _explorer;
    private bool _explorerBusy;
    private string _iconVariant = FolderIcon.Variant;
    private bool _shareRedirect = ShareRedirect.Enabled;

    public TrayApp(AgentConfig config, Action<string> log)
    {
        _log = log;
        _config = config;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _icon = new NotifyIcon { Icon = AppIcons.TrayMain, Text = $"Algosafe {Program.ShortVersion}", Visible = true };
        _icon.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowDashboard(); };
        WatchAdministratorsOwnedRecords();
        _ui.Post(_ => NoticeIdentityProtection(), null);
        var failed = new List<string>();
        foreach (var link in config.Folders)
        {
            try { StartAgent(link); }
            catch (Exception ex)
            {
                log($"[{link.LocalName}] Ouverture impossible : {ex}");
                failed.Add($"{link.LocalName} : {ex.Message}");
            }
        }
        log($"Agent démarré, {_agents.Count} dossier(s) ouvert(s) sur {config.Folders.Count}.");
        // Dossier local partagé avec un autre compte du PC (choisi avant 0.32.0, ou changé à la main) : prévenir.
        var rootProblem = LocalRootGuard.Problem(config.Root);
        if (rootProblem is not null) log($"Dossier local {config.Root} : {rootProblem}");
        SaveConfig(); // identifiants des dossiers, pour démarrer plus tard sans le partage
        _updates = new UpdateService(config, log, m => _ui.Post(_ => Updated(m), null));
        UpdateService.CleanUpAfterStart(log); // copies des versions installées et anciens exécutables
        _releases = new ReleaseWatcher(config, log, (r, m, role) => _ui.Post(_ => AnnounceRelease(r, m, role), null));
        _backup = new BackupService(config, () => { lock (_agents) return _agents.ToList(); }, log,
            (title, text, icon) => _ui.Post(_ => _icon.ShowBalloonTip(10000, title, text, icon), null));
        Startup.EnsureStartMenuShortcut(_log);
        Installer.RefreshUninstallEntry(_log);
        ExplorerMenu.Refresh(_log, _config.Root);
        NavigationPane.Refresh(_config.Root, _log);
        _explorer = ExplorerMenu.Listen(p => _ui.Post(_ => AddFromExplorer(p), null), _log);
        ApplyFleet(refreshMenu: false);
        _fleetTimer = new System.Threading.Timer(_ => { ApplyFleet(); RetryCertificationCode(); PublishSoon(); RemindCodes(); }, null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Refresh();
        PublishSoon();
        CheckRoaming(dialog: config.Folders.Count == 0);
        _ui.Post(_ => OfferCertificationCode(), null);
        _serverNameTimer = new System.Threading.Timer(_ => OfferServerNames(), null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(1));
        // Une bulle peut passer inaperçue (mode Ne pas déranger) : un dossier qui ne s'ouvre pas mérite une fenêtre.
        if (failed.Count > 0)
            MessageBox.Show(T("Ces dossiers n'ont pas pu être ouverts :\n\n", "These folders could not be opened:\n\n") + string.Join("\n", failed) + T("\n\nDétail dans le journal (menu de l'icône).", "\n\nDetails in the log (icon menu)."),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        if (rootProblem is not null)
            MessageBox.Show(T($"Dossier local d'Algosafe ({config.Root}) :\n\n{rootProblem}\n\nChangez-le dans Réglages, Dossiers et Explorateur, après avoir détaché vos dossiers.",
                              $"Algosafe local folder ({config.Root}):\n\n{rootProblem}\n\nChange it in Settings, Folders and Explorer, after detaching your folders."),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private FolderAgent StartAgent(FolderLink link)
    {
        var agent = new FolderAgent(link, _config, null, _log);
        agent.StatusChanged += () => _ui.Post(_ => Refresh(), null);
        agent.Notify += (title, text) => _ui.Post(_ => _icon.ShowBalloonTip(10000, title, text, ToolTipIcon.Warning), null);
        agent.NoticeRaised += (a, fresh) => _ui.Post(_ => ShowNotices(a, fresh, isNew: true), null);
        agent.Decrypted += (a, mark) => _ui.Post(_ => OnDecrypted(a, mark), null);
        agent.RelocationNeeded += (a, r) => _ui.Post(_ => Relocate(a, r), null);
        link.LastName ??= Path.GetFileName(link.SharePath.TrimEnd('\\', '/'));
        lock (_agents) _agents.Add(agent);
        // Le partage peut être lent ou absent : l'icône est posée à côté, sans retenir l'ouverture.
        Task.Run(() =>
        {
            try { if (FolderIcon.EnsureIconFile()) FolderIcon.ApplyTo(agent.LocalPath, link.SharePath, _log); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Icône de dossier : " + ex.Message); }
            ShareRedirect.ApplyTo(link, agent.LocalPath, _log);
            RememberServices(agent);
        });
        return agent;
    }

    private SearchForm? _search;

    /// <summary>Recherche par nom dans les dossiers du poste (une seule fenêtre à la fois).</summary>
    private void ShowSearch()
    {
        if (_search is { IsDisposed: false }) { _search.Activate(); return; }
        List<FolderAgent> Agents() { lock (_agents) return _agents.ToList(); }
        _search = new SearchForm(
            () => Agents().Select(a => (Folder: a.Name, Root: a.LocalPath)).ToList(),
            q => Agents().SelectMany(a => a.SearchContent(q).Select(h =>
            {
                var rel = h.Name.Replace('/', Path.DirectorySeparatorChar);
                return new NameSearch.Hit(a.Name, Path.Combine(a.LocalPath, rel), rel, false, InContent: true);
            })).ToList(),
            () =>
            {
                var agents = Agents();
                int pending = agents.Where(a => !a.Paranoid).Sum(a => a.IndexPending);
                var parts = new List<string>();
                if (pending > 0) parts.Add(T($"Index du contenu en préparation : {pending} fichier(s) pas encore lu(s).", $"Content index being built: {pending} file(s) not read yet."));
                if (agents.Any(a => a.Paranoid)) parts.Add(T("Dossiers en mode parano : noms seulement.", "Paranoid folders: names only."));
                return string.Join("  ", parts);
            });
        _search.Show();
    }

    private readonly HashSet<string> _adminOwnedWarned = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Fiche d'identité adoptée alors qu'elle a été déposée par le groupe des administrateurs (revue du 12/12, F2) :
    /// un administrateur du poste ou du serveur a pu la fabriquer avant la première utilisation. Elle reste utilisée
    /// (copie par le service informatique), mais l'utilisateur est invité à vérifier son empreinte de vive voix.
    /// </summary>
    /// <summary>
    /// Revue du 12/12, F1 : passage automatique du TPM à l'ECDH (fait à l'ouverture de l'identité) noté dans le journal ;
    /// une clé de sécurité encore en RSA PKCS#1 v1.5 est signalée une fois, avec le menu pour la changer.
    /// </summary>
    private void NoticeIdentityProtection()
    {
        if (PcIdentity.ProtectionUpgraded is { } done) _log($"Protection de l'identité sans domaine modernisée : {done}.");
        var current = PcIdentity.CurrentProtection;
        if (current is null || !HardwareProtection.IsLegacy(current) || current == TpmKeyProtection.KindName || _config.LegacyProtectionNoticeShown == current) return;
        _config.LegacyProtectionNoticeShown = current;
        SaveConfig();
        _icon.ShowBalloonTip(20000, T("Algosafe — clé de sécurité", "Algosafe — security key"),
            T("Votre identité est protégée par un ancien chiffrement de votre clé de sécurité (RSA PKCS#1 v1.5). Ouvrez « Protection de mon identité… » et cliquez sur « Appliquer » pour la moderniser.",
              "Your identity is protected by an old encryption of your security key (RSA PKCS#1 v1.5). Open \"Protect my identity…\" and click \"Apply\" to modernize it."),
            ToolTipIcon.Info);
    }

    private void WatchAdministratorsOwnedRecords()
    {
        if (IdentityStore.Guard is not { } guard) return;
        guard.AdministratorsOwned += path => _ui.Post(_ => WarnAdministratorsOwned(path), null);
        foreach (var path in guard.AdministratorsOwnedRecords) WarnAdministratorsOwned(path);
    }

    private void WarnAdministratorsOwned(string path)
    {
        lock (_adminOwnedWarned) if (!_adminOwnedWarned.Add(path)) return;
        _log($"Fiche d'identité adoptée, déposée par le groupe Administrateurs : {path}");
        _icon.ShowBalloonTip(20000, T("Vérifiez votre empreinte", "Check your fingerprint"),
            T("Votre fiche d'identité dans l'annuaire a été déposée par un administrateur (copie par le service informatique ?). "
              + "Comparez « Mon empreinte… » avec celle que voit votre responsable de service : si elles diffèrent, prévenez-le.",
              "Your identity record in the directory was placed by an administrator (copied by IT?). "
              + "Compare \"My fingerprint…\" with the one your department manager sees: if they differ, tell them."), ToolTipIcon.Warning);
    }

    private void Refresh()
    {
        var menu = new ContextMenuStrip();
        Theme.Apply(menu);
        menu.Items.Add(new ToolStripMenuItem($"Algosafe {Program.ShortVersion}") { Enabled = false });
        menu.Items.Add(new ToolStripMenuItem(T("Ouvrir le tableau de bord", "Open the dashboard"), null, (_, _) => ShowDashboard()) { Font = Theme.Bold });
        menu.Items.Add(new ToolStripMenuItem(T("Rechercher dans Algosafe…", "Search in Algosafe…"), null, (_, _) => ShowSearch()));
        menu.Items.Add(new ToolStripSeparator());
        foreach (var a in _agents)
            menu.Items.Add(FolderMenu(a));
        if (_agents.Count == 0) menu.Items.Add(new ToolStripMenuItem(T("Aucun dossier", "No folder")) { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        AddGeneralItems(menu);
        var old = _icon.ContextMenuStrip;
        _icon.ContextMenuStrip = menu;
        old?.Dispose();
        // Icône d'alerte dès qu'un dossier a un problème (partage injoignable, fichier refusé…).
        _icon.Icon = _agents.Any(a => a.HasProblem) ? AppIcons.TrayWarning : AppIcons.TrayMain;
        var status = _agents.Count == 0 ? T("aucun dossier", "no folder") : string.Join(", ", _agents.Select(a => $"{a.Name} : {a.LastStatus}"));
        var tip = $"Algosafe {Program.ShortVersion} — {status}";
        _icon.Text = tip[..Math.Min(127, tip.Length)];
        RefreshDashboard();
    }

    /// <summary>Sous-menu d'un dossier : ouverture, hors ligne, parano, partage, conflits, réparations, emplacement, retrait.</summary>
    private ToolStripMenuItem FolderMenu(FolderAgent a)
    {
        var folder = new ToolStripMenuItem($"{a.Name} — {a.LastStatus}");
        folder.DropDownItems.Add(T("Ouvrir dans l'Explorateur", "Open in File Explorer"), null, (_, _) => Process.Start(new ProcessStartInfo(a.ExplorerPath) { UseShellExecute = true }));
        AddOfflineItems(folder, a);
        folder.DropDownItems.Add(a.IsAdmin ? T("Partager…", "Share…") : T("Membres du dossier…", "Folder members…"), null, (_, _) => ShowShare(a));
        if (a.Conflicts.Count > 0)
            folder.DropDownItems.Add(T($"Conflits à résoudre ({a.Conflicts.Count})…", $"Conflicts to resolve ({a.Conflicts.Count})…"), null, (_, _) => { using var f = new ConflictForm(a); f.ShowDialog(); });
        var elsewhere = a.OpenElsewhere();
        if (elsewhere.Count > 0)
            folder.DropDownItems.Add(T($"Ouverts sur d'autres postes ({elsewhere.Count})…", $"Open on other PCs ({elsewhere.Count})…"), null, (_, _) => MessageBox.Show(
                string.Join("\n", elsewhere.Select(x => T($"{x.Name} : {x.Who}, depuis {x.Since.ToLocalTime():HH:mm}", $"{x.Name}: {x.Who}, since {x.Since.ToLocalTime():HH:mm}"))),
                $"Algosafe — {a.Name}", MessageBoxButtons.OK, MessageBoxIcon.Information));
        folder.DropDownItems.Add(T("Corbeille du dossier…", "Folder recycle bin…"), null, (_, _) => { using var f = new TrashForm(a); f.ShowDialog(); });
        folder.DropDownItems.Add(T("Versions précédentes d'un fichier…", "Previous versions of a file…"), null, (_, _) => ShowVersions(a));
        AddWarningItems(folder, a);
        AddPlaceItems(folder, a);
        if (a.IsAdmin)
            folder.DropDownItems.Add(T($"Avis de récupération ({a.Notices.Count})…", $"Recovery notices ({a.Notices.Count})…"), null, (_, _) => ShowNotices(a, a.Notices, isNew: false));
        if (a.IsAdmin)
            folder.DropDownItems.Add(T("Activité du dossier…", "Folder activity…"), null, (_, _) => { using var f = new ActivityForm(a); f.ShowDialog(); });
        folder.DropDownItems.Add(T("Vérifier l'intégrité du dossier", "Check folder integrity"), null, (_, _) => VerifyFolder(a));
        if (a.CanWrite) folder.DropDownItems.Add(T("Remettre le dossier à une date…", "Put the folder back to a date…"), null, (_, _) => RollbackFolder(a));
        folder.DoubleClick += (_, _) => Process.Start(new ProcessStartInfo(a.ExplorerPath) { UseShellExecute = true });
        return folder;
    }

    /// <summary>Hors ligne, durée sans contact avec le partage et mode parano.</summary>
    private void AddOfflineItems(ToolStripMenuItem folder, FolderAgent a)
    {
        var offline = new ToolStripMenuItem(T($"Disponible hors ligne ({a.Link.OfflineLabel})", $"Available offline ({a.Link.OfflineLabel})") + (_fleet.OfflineAllowed == false ? Imposed : ""))
            { Checked = a.KeepOffline, CheckOnClick = true, Enabled = _fleet.OfflineAllowed != false };
        offline.Click += (_, _) => SetKeepOffline(a, offline.Checked);
        var duration = new ToolStripMenuItem(T("Durée sans contact avec le partage", "Time without contact with the share"));
        foreach (var (label, days) in new (string, int?)[] { (T("7 jours (par défaut)", "7 days (default)"), null), (T("14 jours", "14 days"), 14), (T("30 jours", "30 days"), 30), (T("Sans limite…", "No limit…"), 0) })
        {
            var item = new ToolStripMenuItem(label) { Checked = a.Link.OfflineDays == days || (days is null && a.Link.OfflineDays == 7) };
            if (_fleet.MaxOfflineDays is { } max && (days == 0 || (days ?? 7) > max)) { item.Enabled = false; item.Text += Imposed; }
            item.Click += (_, _) => SetOfflineDays(a, days);
            duration.DropDownItems.Add(item);
        }
        folder.DropDownItems.Add(duration);
        folder.DropDownItems.Add(offline);
        var paranoid = new ToolStripMenuItem(T("Mode parano (aucune copie en clair sur ce poste)", "Paranoid mode (no plaintext copy on this PC)") + ParanoidSuffix(a))
            { Checked = a.Paranoid, CheckOnClick = true, Enabled = _fleet.Paranoid is null && !a.ParanoidForced };
        paranoid.Click += (_, _) => SetParanoid(a, paranoid.Checked);
        folder.DropDownItems.Add(paranoid);
    }

    /// <summary>Points à régler : journal à réparer, suppressions suspectes, clés de récupération, anciennes versions, fichiers en clair.</summary>
    private void AddWarningItems(ToolStripMenuItem folder, FolderAgent a)
    {
        if (a.JournalRepairNeeded)
        {
            if (a.CanRepairJournal)
                folder.DropDownItems.Add(T("Réparer le journal de clés…", "Repair the key journal…"), null, (_, _) => RepairJournal(a));
            else
                folder.DropDownItems.Add(new ToolStripMenuItem(T("Journal de clés à réparer par un administrateur", "Key journal to be repaired by an administrator")) { Enabled = false });
        }
        if (a.HeldDeletions > 0)
            folder.DropDownItems.Add(T($"Suppressions suspectes ({a.HeldDeletions})…", $"Suspicious deletions ({a.HeldDeletions})…"), null, (_, _) => ConfirmHeld(a));
        if (a.HeldModifications > 0)
            folder.DropDownItems.Add(T($"Modifications en attente ({a.HeldModifications})…", $"Pending changes ({a.HeldModifications})…"), null, (_, _) => ConfirmModifications(a));
        if (a.HeldLocalDeletions > 0)
            folder.DropDownItems.Add(T($"Suppressions sur ce poste ({a.HeldLocalDeletions})…", $"Deletions on this PC ({a.HeldLocalDeletions})…"), null, (_, _) => ConfirmHeldLocal(a));
        if (a.PendingRecovery is not null && a.IsAdmin)
            folder.DropDownItems.Add(T("Clés de récupération à confirmer…", "Recovery keys to confirm…"), null, (_, _) => ConfirmRecovery(a));
        if (a.ReplayedFiles > 0)
            folder.DropDownItems.Add(T($"Versions plus anciennes refusées ({a.ReplayedFiles})…", $"Older versions refused ({a.ReplayedFiles})…"), null, (_, _) => ConfirmOlder(a));
        if (a.PlainFiles.Count > 0)
            folder.DropDownItems.Add(T($"Fichiers en clair sur le partage ({a.PlainFiles.Count})…", $"Unencrypted files on the share ({a.PlainFiles.Count})…"), null, (_, _) => ShowPlainFiles(a));
        foreach (var n in a.NestedFolders)
            folder.DropDownItems.Add(T($"Remettre en place « {n.LogicalPath} »…", $"Put back \"{n.LogicalPath}\"…"), null, (_, _) => PutBackNested(a, n));
    }

    /// <summary>Renommage, déplacement, emplacement réseau, retrait de ce poste et retrait du chiffrement.</summary>
    private void AddPlaceItems(ToolStripMenuItem folder, FolderAgent a)
    {
        if (a.CanMove)
        {
            folder.DropDownItems.Add(T("Renommer le dossier…", "Rename the folder…"), null, (_, _) => RenameFolder(a));
            folder.DropDownItems.Add(T("Déplacer le dossier…", "Move the folder…"), null, (_, _) => MoveFolder(a));
            if (a.PlaceRefused)
                folder.DropDownItems.Add(T("Confirmer son emplacement actuel…", "Confirm its current location…"), null, (_, _) => ConfirmPlace(a));
        }
        if (a.IsOwner)
            folder.DropDownItems.Add(T("Qui peut renommer ou déplacer…", "Who can rename or move…"), null, (_, _) => ChooseMovers(a));
        folder.DropDownItems.Add(T("Changer l'emplacement réseau…", "Change network location…"), null, (_, _) => ChangeShareLocation(a));
        if (Core.Sync.ServerName.AddressOf(ShareRedirect.ToUnc(a.Link.SharePath)) is not null)
            folder.DropDownItems.Add(T("Remplacer l'adresse IP par le nom du serveur…", "Replace the IP address with the server's name…"), null, (_, _) => ReplaceServerAddresses(null));
        folder.DropDownItems.Add(T("Retirer de cet ordinateur…", "Remove from this computer…"), null, (_, _) => RemoveLink(a));
        if (a.IsAdmin || a.Decryption is { Finished: false })
            folder.DropDownItems.Add(a.Decryption is { Finished: false } ? T("Reprendre le retrait du chiffrement…", "Resume removing the encryption…")
                : T("Retirer le chiffrement…", "Remove encryption…"), null, (_, _) => RemoveEncryption(a));
    }

    /// <summary>Partie générale du menu : ajout de dossiers, identité, services et parc, réglages, sauvegarde, mises à jour.</summary>
    private void AddGeneralItems(ContextMenuStrip menu)
    {
        menu.Items.Add(T("Ajouter un dossier existant…", "Add an existing folder…"), null, (_, _) => AddExisting());
        menu.Items.Add(T("Créer un dossier sécurisé…", "Create a secure folder…"), null, (_, _) => CreateNew());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(T("Mon empreinte…", "My fingerprint…"), null, (_, _) => ShowMyFingerprint());
        menu.Items.Add(T("Mes clés…", "My keys…"), null, (_, _) => ShowKeys());
        menu.Items.Add(T("Tester mes codes de récupération…", "Test my recovery codes…"), null, (_, _) => TestCodes());
        if (PcIdentity.OffDomainAllowed)
            menu.Items.Add(T("Ouvrir une invitation…", "Open an invitation…"), null, (_, _) => { using var dlg = new OpenInvitationDialog(); dlg.ShowDialog(); });
        if (PcIdentity.HasOffDomainIdentity)
            menu.Items.Add(T("Protection de mon identité…", "Protect my identity…"), null, (_, _) =>
            {
                using var dlg = new ProtectionDialog();
                if (dlg.ShowDialog() == DialogResult.OK && dlg.Applied is not null)
                    MessageBox.Show(T("Protection changée. Elle servira au prochain démarrage de l'agent.", "Protection changed. It will be used the next time the agent starts."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
        menu.Items.Add(T("Services et responsables…", "Departments and managers…"), null, (_, _) => ShowServices());
        if (_fleetRole == FleetRole.Installer) menu.Items.Add(T("Gérer le parc…", "Manage the fleet…"), null, (_, _) => ManageFleet());
        else if (_fleetRole == FleetRole.CanCreate) menu.Items.Add(T("Devenir installateur du parc…", "Become the fleet installer…"), null, (_, _) => CreateFleet());
        menu.Items.Add(T("Réglages…", "Settings…"), null, (_, _) => ShowSettings());
        menu.Items.Add(T("Retrouver mes dossiers et réglages…", "Recover my folders and settings…"), null, (_, _) => RecoverFolders());
        menu.Items.Add(T("Synchroniser maintenant", "Sync now"), null, (_, _) => Task.Run(() => _agents.ForEach(a => a.SyncNow())));
        var last = BackupService.LastSuccess;
        menu.Items.Add(_config.Backup is null ? T("Sauvegarder maintenant (aucun disque réglé)", "Back up now (no disk set)")
            : T($"Sauvegarder maintenant sur {_config.Backup}", $"Back up now to {_config.Backup}") + (last is null ? "" : T($" (dernière : {last.Value.ToLocalTime():dd/MM HH:mm})", $" (last: {last.Value.ToLocalTime():dd/MM HH:mm})")),
            null, (_, _) => BackupNow());
        if (_backup.Blocked)
            menu.Items.Add(T("Sauvegarder quand même (garde-fou rançongiciel)", "Back up anyway (ransomware safeguard)"), null, (_, _) =>
            {
                if (MessageBox.Show(T("Plus de 20 % des fichiers ont changé depuis la dernière sauvegarde. Si les fichiers s'ouvrent normalement, continuer ?", "More than 20% of the files changed since the last backup. If the files open normally, continue?"),
                        "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    BackupNow(force: true);
            });
        menu.Items.Add(T("Rechercher une mise à jour", "Check for updates"), null, (_, _) => CheckForUpdates());
        menu.Items.Add(T("Ouvrir le journal", "Open the log"), null, (_, _) => Program.OpenLog());
        menu.Items.Add(T("Créer un rapport de diagnostic", "Create a diagnostic report"), null, (_, _) => CreateReport());
        menu.Items.Add(T("Désinstaller Algosafe…", "Uninstall Algosafe…"), null, (_, _) =>
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "desinstaller --fenetre") { UseShellExecute = false }));
        menu.Items.Add(T("Quitter", "Quit"), null, (_, _) => { Dispose(); Application.Exit(); });
    }

    /// <summary>
    /// Une utilisation de clé de récupération mérite une fenêtre, pas seulement une bulle (qui peut passer inaperçue).
    /// </summary>
    private void ShowNotices(FolderAgent a, IReadOnlyList<Algosafe.Core.Recovery.NoticeReport> notices, bool isNew)
    {
        if (notices.Count == 0) { MessageBox.Show(T($"Aucune clé de récupération n'a été utilisée sur « {a.Name} ».", $"No recovery key has been used on \"{a.Name}\"."), "Algosafe"); return; }
        var lines = notices.TakeLast(15).Select(r => "• " + r.Describe());
        var header = isNew
            ? T($"Une clé de récupération a été utilisée sur le dossier « {a.Name} », dont vous êtes administrateur :", $"A recovery key was used on the folder \"{a.Name}\", which you administer:")
            : T($"Utilisations des clés de récupération sur « {a.Name} » :", $"Recovery key uses on \"{a.Name}\":");
        var footer = notices.Any(r => !r.Valid)
            ? T("\n\nUn avis non vérifiable peut signaler une tentative de falsification : prévenez le responsable de service.", "\n\nA notice that cannot be verified may indicate a forgery attempt: tell the service manager.")
            : T("\n\nSi cette utilisation n'était pas prévue, contactez le détenteur de la clé.", "\n\nIf this use was not planned, contact the key holder.");
        MessageBox.Show(header + "\n\n" + string.Join("\n", lines) + footer, T("Algosafe — clé de récupération", "Algosafe — recovery key"),
            MessageBoxButtons.OK, isNew ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        Refresh();
    }

    /// <summary>Mode parano : session verrouillée ou poste mis en veille, les copies en clair fermées sont effacées.</summary>
    private void PurgeParanoid(string why)
    {
        List<FolderAgent> agents;
        lock (_agents) agents = _agents.Where(x => x.Paranoid).ToList();
        if (agents.Count == 0) return;
        Task.Run(() =>
        {
            foreach (var a in agents)
                try { a.PurgePlainCopiesNow(why); } catch (Exception ex) { _log($"[{a.Name}] Effacement parano impossible : {ex.Message}"); }
        });
    }

    private void OnSessionSwitch(object? sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionLock or Microsoft.Win32.SessionSwitchReason.SessionLogoff
            or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect)
            PurgeParanoid("session verrouillée");
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Suspend) PurgeParanoid("mise en veille");
    }

    private bool _disposed;

    /// <summary>
    /// Arrête tout. Appelé par « Quitter » (ou après une mise à jour) puis encore à la sortie de <c>RunTray</c> :
    /// le second appel ne fait rien.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { SecureClipboard.ClearNow(); } catch (ThreadStateException) { } // code copié encore dans le presse-papiers
        Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _explorer.Dispose();
        _updates.Dispose();
        _releases.Dispose();
        _fleetTimer.Dispose();
        _roamingTimer?.Dispose();
        _serverNameTimer.Dispose();
        _backup.Dispose();
        foreach (var a in _agents) { try { a.Dispose(); } catch (Exception ex) { _log("Arrêt : " + ex.Message); } }
        _agents.Clear();
        _dashboard?.Close();
        _icon.Visible = false;
        _icon.Dispose();
    }
}
