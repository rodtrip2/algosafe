using System.Diagnostics;
using Algosafe.Core.Keys;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Tableau de bord (double-clic sur l'icône, ou « Ouvrir le tableau de bord ») : la vue d'ensemble et chaque dossier dans
/// une colonne à gauche, le détail à droite. Il reprend les actions du menu de l'icône, sans sous-menus.
/// </summary>
internal sealed partial class TrayApp
{
    private DashboardForm? _dashboard;

    private void ShowDashboard(string? section = null)
    {
        if (_dashboard is { IsDisposed: false })
        {
            if (_dashboard.WindowState == FormWindowState.Minimized) _dashboard.WindowState = FormWindowState.Normal;
            if (section is not null) _dashboard.Show(section);
            _dashboard.Activate();
            return;
        }
        _dashboard = new DashboardForm(this);
        _dashboard.FormClosed += (_, _) => _dashboard = null; // fenêtre non modale : libérée à sa fermeture
        _dashboard.Show();
        if (section is not null) _dashboard.Show(section);
        _dashboard.Activate();
    }

    /// <summary>Appelé après chaque mise à jour du menu : le tableau de bord ouvert suit l'état des dossiers.</summary>
    private void RefreshDashboard() => _dashboard?.Reload();

    /// <summary>Lance une entrée du menu de l'icône (même code, sans le recopier).</summary>
    private void PerformMenu(string text)
    {
        var item = _icon.ContextMenuStrip?.Items.OfType<ToolStripMenuItem>().FirstOrDefault(i => i.Text == text);
        item?.PerformClick();
    }

    private void SetKeepOffline(FolderAgent a, bool on)
    {
        if (!on && _offlineWindows.TryGetValue(a, out var downloading)) downloading.RequestStop(); // décoché pendant le téléchargement
        a.KeepOffline = on;
        SaveConfig();
        _log($"[{a.Name}] Disponible hors ligne : {(on ? "oui" : "non")}{(a.ParanoidForced ? " (mode parano imposé : disque sans BitLocker)" : "")}");
        if (on && a.ParanoidForced) WarnNoBitLocker(a);
        if (on && !a.Paranoid) ShowOfflineDownload(a);
        else Task.Run(a.SyncNow);
        Refresh();
    }

    private readonly Dictionary<FolderAgent, WorkProgressForm> _offlineWindows = [];

    /// <summary>
    /// Dossier rendu disponible hors ligne : tout son contenu est téléchargé et déchiffré, ce qui peut être long. Une barre
    /// de progression le montre (demande de Roddy, 18/12) ; on peut la masquer, ou arrêter, ce qui décoche le hors ligne
    /// (les fichiers déjà téléchargés sont effacés plus tard, comme pour un dossier en ligne).
    /// </summary>
    private void ShowOfflineDownload(FolderAgent a)
    {
        if (_offlineWindows.TryGetValue(a, out var open)) { open.Show(); open.Activate(); return; }
        int downloaded = 0;
        bool stopped = false;
        var form = WorkProgressForm.Start(T($"Mise hors ligne de « {a.Name} »", $"Making \"{a.Name}\" available offline"),
            T("Les fichiers du dossier sont téléchargés et déchiffrés sur ce poste. Vous pouvez masquer cette fenêtre : le téléchargement continue.",
              "The folder's files are downloaded and decrypted on this PC. You can hide this window: the download goes on."), f =>
            {
                f.Display.Step(T("Recherche des fichiers à télécharger…", "Looking for files to download…"));
                downloaded = a.MakeAvailableOffline(new StepThenProgress(f.Display), f.Token);
                stopped = f.Stopped;
            }, error =>
            {
                _offlineWindows.Remove(a);
                if (error is not null) _log($"[{a.Name}] Mise hors ligne : {error}");
                if (stopped)
                {
                    if (a.KeepOffline) SetKeepOffline(a, false);
                    Announce(T("Disponible hors ligne", "Available offline"), T($"Mise hors ligne de « {a.Name} » arrêtée : le dossier reste en ligne.", $"Making \"{a.Name}\" available offline stopped: the folder stays online."), ToolTipIcon.Info, () => OpenTarget(a, NoticeTarget.Folder));
                }
                else if (a.KeepOffline)
                    Announce(T("Disponible hors ligne", "Available offline"), a.HasProblem
                        ? T($"« {a.Name} » : téléchargement pour le hors ligne incomplet ({a.LastStatus}). Il sera repris au prochain passage.", $"\"{a.Name}\": offline download incomplete ({a.LastStatus}). It will be resumed on the next pass.")
                        : T($"« {a.Name} » est disponible hors ligne ({downloaded} fichier(s) téléchargé(s)).", $"\"{a.Name}\" is available offline ({downloaded} file(s) downloaded)."),
                        a.HasProblem ? ToolTipIcon.Warning : ToolTipIcon.Info, () => OpenTarget(a, NoticeTarget.Folder));
                Refresh();
            }, canStop: true);
        _offlineWindows[a] = form;
    }

    /// <summary>Retire l'étape « Recherche des fichiers… » dès que le décompte est connu, puis transmet l'avancement.</summary>
    private sealed class StepThenProgress(ProgressDisplay display) : IProgress<Algosafe.Core.Text.WorkProgress>
    {
        private bool _cleared;
        public void Report(Algosafe.Core.Text.WorkProgress value)
        {
            if (!_cleared) { display.ClearStep(); _cleared = true; }
            display.Report(value);
        }
    }

    /// <summary>Mode parano imposé par l'absence de BitLocker (dossier hors ligne), ou par l'installateur.</summary>
    private string ParanoidSuffix(FolderAgent a) =>
        a.ParanoidForced ? T(" — imposé : disque sans BitLocker", " — required: disk without BitLocker") : _fleet.Paranoid is null ? "" : Imposed;

    private static void WarnNoBitLocker(FolderAgent a) => MessageBox.Show(
        T($"Le disque de « {a.Name} » n'est pas protégé par BitLocker (ou son état n'a pas pu être lu).\n\n"
        + "En cas de vol du poste, des fichiers en clair gardés hors ligne seraient lisibles. Ce dossier reste donc disponible hors ligne "
        + "en mode parano : Algosafe garde une copie chiffrée, et un fichier n'est en clair que pendant son ouverture.\n\n"
        + "Pour garder des copies en clair, activez BitLocker (ou le chiffrement de l'appareil) puis redémarrez l'agent.",
        $"The disk of \"{a.Name}\" is not protected by BitLocker (or its state could not be read).\n\n"
        + "If the PC is stolen, plaintext files kept offline would be readable. This folder therefore stays available offline "
        + "in paranoid mode: Algosafe keeps an encrypted copy, and a file is in plaintext only while it is open.\n\n"
        + "To keep plaintext copies, turn on BitLocker (or device encryption) then restart the agent."),
        "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);

    private void ChangeProtection()
    {
        using var dlg = new ProtectionDialog();
        if (dlg.ShowDialog() == DialogResult.OK && dlg.Applied is not null)
            MessageBox.Show(T("Protection changée. Elle servira au prochain démarrage de l'agent.", "Protection changed. It will be used the next time the agent starts."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static void OpenInExplorer(FolderAgent a) => Process.Start(new ProcessStartInfo(a.ExplorerPath) { UseShellExecute = true });

    private void ShowOpenElsewhere(FolderAgent a, List<(string Name, string Who, DateTimeOffset Since)> elsewhere) =>
        MessageBox.Show(string.Join("\n", elsewhere.Select(x => T($"{x.Name} : {x.Who}, depuis {x.Since.ToLocalTime():HH:mm}", $"{x.Name}: {x.Who}, since {x.Since.ToLocalTime():HH:mm}"))),
            $"Algosafe — {a.Name}", MessageBoxButtons.OK, MessageBoxIcon.Information);

    private sealed class DashboardForm : SectionForm
    {
        private readonly TrayApp _app;
        private bool _reloadPending;
        private string _shape = "";
        private string _contentKey = "";

        public DashboardForm(TrayApp app) : base("Algosafe", new Size(980, 640))
        {
            _app = app;
            Build();
            Select("overview");
        }

        /// <summary>Affiche une section (« folder:Compta »), ou la vue d'ensemble si elle n'existe plus.</summary>
        public void Show(string section) => Select(section);

        /// <summary>Regroupe les mises à jour rapprochées (synchronisation en cours) en une seule, après le clic en cours.</summary>
        public void Reload()
        {
            if (_reloadPending || IsDisposed || !IsHandleCreated) return;
            _reloadPending = true;
            BeginInvoke((Action)(() =>
            {
                _reloadPending = false;
                if (IsDisposed) return;
                var key = Current?.Key;
                var shape = Shape();
                if (shape != _shape) { Build(); Select(key); return; } // dossier ajouté ou retiré, rôle changé
                UpdateSections();
                RefreshNav();
                // Le contenu n'est reconstruit que si ce qu'il montre a changé (pas à chaque fichier envoyé) : liste déroulante ouverte préservée.
                if (ContentKey(Current) != _contentKey) Render(); else RefreshHeader();
            }));
        }

        private List<FolderAgent> Agents { get { lock (_app._agents) return _app._agents.ToList(); } }

        private string Shape() => string.Join("|", Agents.Select(a => a.Name)) + $"|{_app._fleetRole}|{PcIdentity.HasOffDomainIdentity}";

        private void Build()
        {
            _shape = Shape();
            ClearSections(bottomToo: true);
            AddSection(new Section("overview", Theme.Icon.Home, T("Vue d'ensemble", "Overview"), "Algosafe", Overview) { Dynamic = true });
            AddNavCaption(T("Dossiers", "Folders"));
            foreach (var a in Agents)
                AddSection(new Section("folder:" + a.Name, "", a.Name, a.Name, () => FolderPage(a)) { Dynamic = true, Actions = () => FolderActions(a) });
            AddNavAction(Theme.Icon.Add, T("Ajouter un dossier…", "Add a folder…"), _app.AddExisting);
            AddNavAction(Theme.Icon.Folder, T("Créer un dossier sécurisé…", "Create a secure folder…"), _app.CreateNew);
            AddNavAction(Theme.Icon.Shield, T("Chiffrer un dossier existant…", "Encrypt an existing folder…"), PickAndEncrypt);
            AddNavAction(Theme.Icon.Folder, T("Retrouver mes dossiers et réglages…", "Recover my folders and settings…"), _app.RecoverFolders);
            AddNavAction(Theme.Icon.Settings, T("Réglages…", "Settings…"), () => _app.ShowSettings(), bottom: true);
            AddNavAction(Theme.Icon.Fingerprint, T("Mon empreinte…", "My fingerprint…"), _app.ShowMyFingerprint, bottom: true);
            AddNavAction(Theme.Icon.Key, T("Mes clés…", "My keys…"), _app.ShowKeys, bottom: true);
            if (PcIdentity.HasOffDomainIdentity)
                AddNavAction(Theme.Icon.Shield, T("Protection de mon identité…", "Protect my identity…"), _app.ChangeProtection, bottom: true);
            AddNavAction(Theme.Icon.People, T("Services et responsables…", "Departments and managers…"), _app.ShowServices, bottom: true);
            if (_app._fleetRole == FleetRole.Installer)
                AddNavAction(Theme.Icon.Fleet, T("Gérer le parc…", "Manage the fleet…"), _app.ManageFleet, bottom: true);
            else if (_app._fleetRole == FleetRole.CanCreate)
                AddNavAction(Theme.Icon.Fleet, T("Devenir installateur du parc…", "Become the fleet installer…"), _app.CreateFleet, bottom: true);
            UpdateSections();
        }

        /// <summary>Pastilles, petits textes et sous-titres d'après l'état actuel des dossiers.</summary>
        private void UpdateSections()
        {
            var agents = Agents;
            foreach (var s in Sections)
            {
                if (s.Key == "overview")
                {
                    int attention = agents.Count(NeedsAttention);
                    s.Subtitle = agents.Count == 0 ? T("Aucun dossier relié à ce poste.", "No folder linked to this PC.")
                        : attention == 0 ? T("Vos dossiers sont protégés et à jour.", "Your folders are protected and up to date.")
                        : T($"{attention} dossier(s) demandent votre attention.", $"{attention} folder(s) need your attention.");
                    s.Badge = attention > 0 ? attention.ToString() : null;
                    continue;
                }
                var a = agents.FirstOrDefault(x => "folder:" + x.Name == s.Key);
                if (a is null) continue;
                s.Dot = StateColor(a);
                s.Badge = a.LastStatus == FolderAgent.UpToDate ? null : Short(a.LastStatus);
                s.Subtitle = $"{Capitalize(a.LastStatus)}{(a.LastSync is { } t ? T($" (dernier contact {t.ToLocalTime():dd/MM HH:mm})", $" (last contact {t.ToLocalTime():dd/MM HH:mm})") : "")} · {Role(a)}";
            }
            NavFooter = $"Algosafe {Program.ShortVersion}" + (BackupService.LastSuccess is { } last ? T($" · sauvegardé le {last.ToLocalTime():dd/MM HH:mm}", $" · backed up {last.ToLocalTime():dd/MM HH:mm}") : "");
        }

        protected override void OnSectionShown(Section s) => _contentKey = ContentKey(s);

        /// <summary>Ce que montre le contenu d'une section, sans l'état passager de la synchronisation.</summary>
        private string ContentKey(Section? s)
        {
            if (s is null) return "";
            if (s.Key == "overview")
                return string.Join("|", Agents.Select(a => $"{a.Name}:{a.HasProblem}:{a.LastStatus == FolderAgent.UpToDate}:{Alerts(a).Count}"))
                       + $"|{BackupService.LastSuccess}|{_app._backup.Blocked}|{_app._config.Backup}";
            var f = Agents.FirstOrDefault(x => "folder:" + x.Name == s.Key);
            return f is null ? "" : $"{f.KeepOffline}:{f.Paranoid}:{f.Link.OfflineDays}:{f.IsAdmin}:{f.CanWrite}:{f.Conflicts.Count}:{f.HeldDeletions}:{f.HeldLocalDeletions}:{f.HeldModifications}:{f.PlainFiles.Count}:{f.NestedFolders.Count}:{f.Notices.Count}:{_app._fleet}";
        }

        private static bool NeedsAttention(FolderAgent a) => a.HasProblem || a.Conflicts.Count > 0 || a.HeldDeletions > 0 || a.HeldLocalDeletions > 0 || a.HeldModifications > 0 || a.PlainFiles.Count > 0 || a.NestedFolders.Count > 0;

        private static Color StateColor(FolderAgent a) =>
            NeedsAttention(a) ? Theme.Warning : a.LastStatus == FolderAgent.UpToDate ? Theme.Ok : Theme.Accent;

        private static string Short(string status) => status.Length <= 14 ? status : status[..13] + "…";

        private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0]) + s[1..];

        private static string Role(FolderAgent a) => !a.IsOpen ? T("dossier non ouvert", "folder not open") : a.IsAdmin ? T("vous êtes administrateur", "you are an administrator")
            : a.CanWrite ? T("vous êtes rédacteur", "you are an editor") : T("vous êtes lecteur", "you are a reader");

        // ——— Vue d'ensemble ———

        private Control Overview()
        {
            var agents = Agents;
            int width = ContentWidth;
            var page = Stack();
            int tile = Math.Max(S(150), width / 4 - S(12));

            int busy = agents.Count(a => a.LastStatus != FolderAgent.UpToDate);
            var last = BackupService.LastSuccess;
            var tiles = Wrap(width,
                Theme.Card(T("Synchronisation", "Sync"), tile,
                    Theme.Label(agents.Count == 0 ? T("Aucun dossier", "No folder") : busy == 0 ? T("À jour", "Up to date") : T($"{busy} en cours", $"{busy} in progress"),
                        busy == 0 && agents.Count > 0 ? Theme.Ok : Theme.Text, Theme.Bold),
                    Theme.Link(T("Synchroniser maintenant", "Sync now"), () => Task.Run(() => Agents.ForEach(a => a.SyncNow())))),
                Theme.Card(T("Sauvegarde", "Backup"), tile,
                    Theme.Label(_app._config.Backup is null ? T("Aucun disque réglé", "No disk set") : last is null ? T("Pas encore faite", "Not done yet") : $"{last.Value.ToLocalTime():dd/MM HH:mm}", font: Theme.Bold),
                    _app._config.Backup is null ? Theme.Link(T("Choisir un disque…", "Choose a disk…"), () => _app.ShowSettings("backup"))
                        : Theme.Link(T("Sauvegarder maintenant", "Back up now"), () => _app.BackupNow()),
                    Theme.Link(T("Restaurer…", "Restore…"), () => RestoreBackupDialog.Run(this, _app._config, () => Agents.FirstOrDefault()?.Protector))),
                Theme.Card(T("Version", "Version"), tile,
                    Theme.Label(Program.ShortVersion, font: Theme.Bold),
                    Theme.Link(T("Rechercher une mise à jour", "Check for updates"), _app.CheckForUpdates)),
                Theme.Card(T("Mon identité", "My identity"), tile,
                    Theme.Label(PcIdentity.HasOffDomainIdentity ? T("Sans domaine", "Without a domain") : T("Compte du domaine", "Domain account"), font: Theme.Bold),
                    Theme.Link(T("Voir mon empreinte", "Show my fingerprint"), _app.ShowMyFingerprint)));
            page.Controls.Add(tiles);

            if (_app._backup.Blocked)
                page.Controls.Add(Alert(width, T("La sauvegarde est suspendue : plus de 20 % des fichiers ont changé depuis la dernière (garde-fou rançongiciel).",
                        "Backup is paused: more than 20% of the files changed since the last one (ransomware safeguard)."),
                    Theme.Button(T("Sauvegarder quand même…", "Back up anyway…"), () => _app.PerformMenu(T("Sauvegarder quand même (garde-fou rançongiciel)", "Back up anyway (ransomware safeguard)")))));
            foreach (var a in agents)
                foreach (var (text, action, label) in Alerts(a))
                    page.Controls.Add(Alert(width, $"{a.Name} : {text}", Theme.Button(label, action)));

            if (agents.Count > 0)
            {
                page.Controls.Add(Theme.Label(T("Dossiers sécurisés", "Secure folders"), font: Theme.Section));
                int card = Math.Max(S(200), width / 3 - S(12));
                var cards = agents.Select(a => (Control)Theme.Card(a.Name, card,
                    Theme.Label($"{Capitalize(a.LastStatus)} · {Role(a)}", StateColor(a) == Theme.Ok ? Theme.Muted : StateColor(a), maxWidth: card - S(28)),
                    Theme.Row(Theme.Link(T("Ouvrir", "Open"), () => OpenInExplorer(a)), Theme.Link(T("Détails", "Details"), () => Select("folder:" + a.Name))))).ToArray();
                page.Controls.Add(Wrap(width, cards));
            }
            else
                page.Controls.Add(Theme.Card(T("Commencer", "Get started"), width - S(12),
                    Theme.Label(T("Reliez un dossier Algosafe existant du partage, ou créez-en un.", "Link an existing Algosafe folder from the share, or create one."), Theme.Muted, maxWidth: width - S(40)),
                    Theme.Row(Theme.Button(T("Ajouter un dossier…", "Add a folder…"), _app.AddExisting, primary: true), Theme.Button(T("Créer un dossier sécurisé…", "Create a secure folder…"), _app.CreateNew))));

            page.Controls.Add(Theme.Label(T("Aide et diagnostic", "Help and diagnostics"), font: Theme.Section));
            page.Controls.Add(Theme.Row(
                Theme.Link(T("Ouvrir le journal", "Open the log"), Program.OpenLog),
                Theme.Link(T("Récupérer des fichiers avec un code…", "Recover files with a code…"), () => _app.RecoverFiles(this)),
                Theme.Link(T("Créer un rapport de diagnostic", "Create a diagnostic report"), _app.CreateReport),
                Theme.Link(T("Désinstaller Algosafe…", "Uninstall Algosafe…"), () => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "desinstaller --fenetre") { UseShellExecute = false }))));
            return page;
        }

        /// <summary>Ce qui demande une action dans un dossier : texte, action, libellé du bouton.</summary>
        private List<(string Text, Action Action, string Label)> Alerts(FolderAgent a)
        {
            var list = new List<(string, Action, string)>();
            foreach (var n in a.NestedFolders)
                list.Add((T($"Le dossier Algosafe « {n.LogicalPath} » a été chiffré par erreur dans celui-ci : rien n'est perdu.", $"The Algosafe folder \"{n.LogicalPath}\" was encrypted by mistake inside this one: nothing is lost."), () => _app.PutBackNested(a, n), T("Remettre en place…", "Put back…")));
            if (a.PlainFiles.Count > 0) list.Add((T($"{a.PlainFiles.Count} fichier(s) en clair déposés sur le partage.", $"{a.PlainFiles.Count} unencrypted file(s) put on the share."), () => _app.ShowPlainFiles(a), T("Les chiffrer…", "Encrypt them…")));
            if (a.HeldModifications > 0) list.Add((T($"{a.HeldModifications} fichier(s) modifiés d'un coup sur ce poste (rançongiciel ?) : pas encore envoyés.", $"{a.HeldModifications} file(s) changed at once on this PC (ransomware?): not sent yet."), () => _app.ConfirmModifications(a), T("Décider…", "Decide…")));
            if (a.HeldLocalDeletions > 0) list.Add((T($"{a.HeldLocalDeletions} élément(s) ont disparu de ce poste d'un coup : pas encore supprimés du partage.", $"{a.HeldLocalDeletions} item(s) disappeared from this PC at once: not yet deleted from the share."), () => _app.ConfirmHeldLocal(a), T("Décider…", "Decide…")));
            if (a.HeldDeletions > 0) list.Add((T($"{a.HeldDeletions} élément(s) ont disparu du partage sans passer par la corbeille.", $"{a.HeldDeletions} item(s) disappeared from the share without going through the recycle bin."), () => _app.ConfirmHeld(a), T("Examiner…", "Review…")));
            if (a.Conflicts.Count > 0) list.Add((T($"{a.Conflicts.Count} conflit(s) à résoudre.", $"{a.Conflicts.Count} conflict(s) to resolve."), () => { using var f = new ConflictForm(a); f.ShowDialog(); }, T("Résoudre…", "Resolve…")));
            if (a.HasProblem && list.Count == 0) list.Add((Capitalize(a.LastStatus), () => Program.OpenLog(), T("Voir le journal", "Show the log")));
            return list;
        }

        private FlowLayoutPanel Alert(int width, string text, Control action)
        {
            var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, BackColor = Theme.WarningBack,
                Padding = new Padding(S(12), S(8), S(12), S(8)), Margin = new Padding(0, 0, 0, S(10)), MinimumSize = new Size(width - S(12), 0), MaximumSize = new Size(width - S(12), 0) };
            var label = Theme.Label(text, Theme.Warning, maxWidth: width - S(220));
            label.Anchor = AnchorStyles.Left;
            label.Margin = new Padding(0, S(6), S(12), 0);
            row.Controls.Add(label);
            row.Controls.Add(action);
            return row;
        }

        // ——— Un dossier ———

        private Control FolderPage(FolderAgent a)
        {
            int width = ContentWidth;
            var fleet = _app._fleet;
            var page = Stack();
            int half = Math.Max(S(240), width / 2 - S(12));

            var offline = new CheckBox { Text = T("Disponible hors ligne", "Available offline") + (fleet.OfflineAllowed == false ? Imposed : ""), AutoSize = true,
                Checked = a.KeepOffline, Enabled = fleet.OfflineAllowed != false, Margin = new Padding(0, S(4), 0, S(4)) };
            offline.CheckedChanged += (_, _) => _app.SetKeepOffline(a, offline.Checked);
            var paranoid = new CheckBox { Text = T("Mode parano (aucune copie en clair sur ce poste)", "Paranoid mode (no plaintext copy on this PC)") + _app.ParanoidSuffix(a), AutoSize = true,
                Checked = a.Paranoid, Enabled = fleet.Paranoid is null && !a.ParanoidForced, Margin = new Padding(0, S(4), 0, S(4)), MaximumSize = new Size(half - S(28), 0) };
            paranoid.CheckedChanged += (_, _) =>
            {
                _app.SetParanoid(a, paranoid.Checked);
                if (a.Paranoid != paranoid.Checked) BeginInvoke((Action)Render); // refusé : la case revient à l'état réel
            };
            var choices = new (string Label, int? Days)[] { (T("7 jours (par défaut)", "7 days (default)"), null), (T("14 jours", "14 days"), 14), (T("30 jours", "30 days"), 30), (T("Sans limite…", "No limit…"), 0) }
                .Where(c => fleet.MaxOfflineDays is not { } max || (c.Days != 0 && (c.Days ?? 7) <= max)).ToArray();
            var duration = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(190), FlatStyle = FlatStyle.System };
            duration.Items.AddRange(choices.Select(c => (object)c.Label).ToArray());
            int current = Array.FindIndex(choices, c => c.Days == a.Link.OfflineDays || (c.Days is null && a.Link.OfflineDays == 7));
            duration.SelectedIndex = current < 0 ? 0 : current;
            duration.SelectedIndexChanged += (_, _) =>
            {
                var days = choices[duration.SelectedIndex].Days;
                if (days != a.Link.OfflineDays) _app.SetOfflineDays(a, days);
                if (ContentKey(Current) == _contentKey) BeginInvoke((Action)Render); // refus de « sans limite » : la liste revient à la valeur réelle
            };
            var durationRow = Theme.Row(Theme.Label(T("Sans contact avec le partage :", "Without contact with the share:")), duration);
            durationRow.Controls[0].Margin = new Padding(0, S(5), S(8), 0);

            var here = Theme.Card(T("Sur ce poste", "On this PC"), half, offline, durationRow, paranoid);
            if (fleet.MaxOfflineDays is not null || fleet.OfflineAllowed == false || fleet.Paranoid is not null)
                here.Controls.Add(Theme.Label(T("Certains réglages sont fixés par l'installateur du parc ou votre responsable.", "Some settings are set by the fleet installer or your manager."), Theme.Muted, Theme.Small, half - S(28)));

            var people = Theme.Card(T("Membres", "Members"), half,
                Theme.Label(a.IsAdmin ? T("Ajoutez ou retirez des personnes, changez leurs droits.", "Add or remove people, change their rights.")
                                      : T("Voyez qui a accès à ce dossier.", "See who has access to this folder."), Theme.Muted, maxWidth: half - S(28)),
                Theme.Row(Theme.Button(a.IsAdmin ? T("Partager…", "Share…") : T("Membres du dossier…", "Folder members…"), () => _app.ShowShare(a), primary: a.IsAdmin)));
            var elsewhere = a.OpenElsewhere();
            if (elsewhere.Count > 0)
                people.Controls.Add(Theme.Link(T($"Ouverts sur d'autres postes ({elsewhere.Count})…", $"Open on other PCs ({elsewhere.Count})…"), () => _app.ShowOpenElsewhere(a, elsewhere)));
            page.Controls.Add(Wrap(width, here, people));

            foreach (var (text, action, label) in Alerts(a)) page.Controls.Add(Alert(width, text, Theme.Button(label, action)));

            var tools = new List<Control>
            {
                Theme.Button(T("Corbeille…", "Recycle bin…"), () => { using var f = new TrashForm(a); f.ShowDialog(); }),
                Theme.Button(T("Versions précédentes…", "Previous versions…"), () => _app.ShowVersions(a)),
                Theme.Button(T("Vérifier l'intégrité", "Check integrity"), () => _app.VerifyFolder(a)),
            };
            if (a.IsAdmin)
            {
                tools.Add(Theme.Button(T("Activité…", "Activity…"), () => { using var f = new ActivityForm(a); f.ShowDialog(); }));
                tools.Add(Theme.Button(T($"Avis de récupération ({a.Notices.Count})…", $"Recovery notices ({a.Notices.Count})…"), () => _app.ShowNotices(a, a.Notices, isNew: false)));
            }
            foreach (Control t in tools) t.Margin = new Padding(0, 0, S(8), S(8));
            var toolCard = Theme.Card(T("Outils du dossier", "Folder tools"), width - S(12), Wrap(width - S(40), tools.ToArray()));
            page.Controls.Add(toolCard);
            if (a.IsAdmin && a.Recovery() is { } recovery) page.Controls.Add(RecoveryCard(a, recovery, width - S(12)));
            return page;
        }

        /// <summary>
        /// Administrateurs : qui peut récupérer le dossier si un compte est perdu ; le propriétaire change le service
        /// (dossier de service) ou le code personnel (dossier personnel).
        /// </summary>
        private Control RecoveryCard(FolderAgent a, FolderAgent.RecoveryInfo r, int width)
        {
            int text = width - S(28);
            var who = string.Join(", ", r.Labels);
            var card = Theme.Card(T("Récupération en cas de compte perdu", "Recovery if an account is lost"), width,
                Theme.Label(r.Service is null
                    ? T($"Dossier personnel, rattaché à aucun service. Il s'ouvre avec le code papier personnel de son propriétaire : {who}.", $"Personal folder, attached to no department. It opens with its owner's personal paper code: {who}.")
                    : T($"Service « {r.Service} ». Peuvent le récupérer : {who}.", $"Department \"{r.Service}\". Can recover it: {who}."), maxWidth: text));
            if (!r.IsOwner)
            {
                card.Controls.Add(Theme.Label(T("Seul le propriétaire du dossier peut changer ces réglages.", "Only the folder's owner can change these settings."), Theme.Muted, Theme.Small, text));
                return card;
            }
            if (r.Service is null)
            {
                card.Controls.Add(Theme.Label(T("Code perdu, ou vu par quelqu'un d'autre ? Créez-en un nouveau : l'ancien n'ouvrira plus les fichiers écrits ensuite.",
                                                "Code lost, or seen by someone else? Create a new one: the old one will no longer open files written afterwards."), Theme.Muted, maxWidth: text));
                card.Controls.Add(Theme.Row(Theme.Button(T("Nouveau code personnel…", "New personal code…"), () => NewPersonalCode(a))));
            }
            else
            {
                if (r.ServicesProblem is { } problem) card.Controls.Add(Theme.Label(problem, Theme.Muted, Theme.Small, text));
                var change = Theme.Button(T("Changer de service…", "Change department…"), () => ChangeService(a, r));
                change.Enabled = r.ServicesProblem is null && r.OtherServices.Count > 0;
                card.Controls.Add(Theme.Row(change));
            }
            return card;
        }

        private void NewPersonalCode(FolderAgent a)
        {
            if (MessageBox.Show(this, T($"Créer un nouveau code personnel pour « {a.Name} » ?\n\nLe nouveau code s'affichera une seule fois : préparez de quoi le recopier. " +
                                        "L'ancien code n'ouvrira plus les fichiers écrits à partir de maintenant ; gardez-le quand même pour les fichiers plus anciens et vos sauvegardes déjà faites.",
                                        $"Create a new personal code for \"{a.Name}\"?\n\nThe new code will be shown only once: get ready to copy it. " +
                                        "The old code will no longer open files written from now on; keep it anyway for older files and the backups already made."),
                    "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            string code;
            try { code = a.NewPersonalCode(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                           or System.Security.Cryptography.CryptographicException)
            {
                Program.Log($"[{a.Name}] Nouveau code personnel : {ex}");
                MessageBox.Show(this, T("Impossible : ", "Failed: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            using (var d = new PersonalCodeDialog(code)) d.ShowDialog(this);
            Render();
        }

        private void ChangeService(FolderAgent a, FolderAgent.RecoveryInfo r)
        {
            using var dlg = new ChangeServiceDialog(a, r);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            SetStatus(T($"« {a.Name} » est rattaché au service {dlg.Chosen} : récupération par {dlg.Who}.", $"\"{a.Name}\" is attached to the {dlg.Chosen} department: recovery by {dlg.Who}."));
            Render();
        }

        /// <summary>Même chemin que le clic droit « Ajouter à Algosafe… » de l'Explorateur : relier, chiffrer sur place ou créer dedans.</summary>
        private void PickAndEncrypt()
        {
            using var pick = new FolderBrowserDialog
            {
                Description = T("Dossier à protéger avec Algosafe (sur le partage ou sur ce poste)", "Folder to protect with Algosafe (on the share or on this PC)"),
                UseDescriptionForTitle = true, ShowNewFolderButton = false,
            };
            if (pick.ShowDialog(this) == DialogResult.OK) _app.AddFromExplorer(pick.SelectedPath);
        }

        private Control[] FolderActions(FolderAgent a)
        {
            var actions = new List<Control>
            {
                Theme.Button(T("Ouvrir dans l'Explorateur", "Open in File Explorer"), () => OpenInExplorer(a), primary: true),
                Theme.Button(T("Retirer de cet ordinateur…", "Remove from this computer…"), () => _app.RemoveLink(a), danger: true),
            };
            // Dossier introuvable sur le partage (déplacé ?) : le choix de son nouvel emplacement vient juste après « Ouvrir ».
            actions.Insert(a.ShareMissing || a.MovedCopies.Count > 1 ? 1 : actions.Count - 1,
                Theme.Button(T("Changer l'emplacement réseau…", "Change network location…"), () => { _app.ChangeShareLocation(a); Render(); }));
            if (a.CanMove)
            {
                actions.Insert(1, Theme.Button(T("Renommer…", "Rename…"), () => { _app.RenameFolder(a); Render(); }));
                actions.Insert(2, Theme.Button(T("Déplacer…", "Move…"), () => { _app.MoveFolder(a); Render(); }));
            }
            if (a.IsAdmin || a.Decryption is { Finished: false })
                actions.Add(Theme.Button(a.Decryption is { Finished: false } ? T("Reprendre le retrait du chiffrement…", "Resume removing the encryption…")
                    : T("Retirer le chiffrement…", "Remove encryption…"), () => _app.RemoveEncryption(a), danger: true));
            return [.. actions];
        }

        private static FlowLayoutPanel Stack() => new()
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Surface, Padding = new Padding(0, 6, 0, 0),
        };

        /// <summary>Rangée de cartes qui passe à la ligne quand la fenêtre est étroite.</summary>
        private static FlowLayoutPanel Wrap(int width, params Control[] content)
        {
            var row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MaximumSize = new Size(width, 0), BackColor = Theme.Surface, Margin = new Padding(0) };
            row.Controls.AddRange(content);
            return row;
        }
    }
}
