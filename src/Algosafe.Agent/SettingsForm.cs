using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Licensing;
using Algosafe.Core.Updates;
using Algosafe.Core.Services;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>Ce que la fenêtre des réglages demande à l'agent en cours (icônes à reposer, sauvegarde, dossiers reliés).</summary>
internal sealed class SettingsActions
{
    public Action FolderIcons { get; init; } = () => { };
    public Action TrayIcon { get; init; } = () => { };
    public Action ShareRedirect { get; init; } = () => { };
    public Action Fleet { get; init; } = () => { };
    public Action BackupNow { get; init; } = () => { };
    /// <summary>Ouvre « Services et responsables… » (création de la liste des services, rôles, membres).</summary>
    public Action Services { get; init; } = () => { };
    /// <summary>Cherche le nom des serveurs désignés par leur adresse IP et propose le remplacement.</summary>
    public Action<IWin32Window?> ServerNames { get; init; } = _ => { };
    /// <summary>« Réinitialiser les réglages… » ; vrai si la réinitialisation a eu lieu (la fenêtre se ferme, l'agent redémarre).</summary>
    public Func<IWin32Window, bool> Reset { get; init; } = _ => false;
    /// <summary>Dossiers reliés : chemin local et dossier du partage.</summary>
    public Func<IReadOnlyList<(string Local, string Share)>> Folders { get; init; } = () => [];
    /// <summary>Identité de ce poste (sauvegardes des dossiers personnels), null si aucun dossier n'est relié.</summary>
    public Func<IMemberKeyProtector?> Protector { get; init; } = () => null;
}

/// <summary>
/// « Réglages… » : les réglages de ce poste rangés en cinq sections (général, dossiers et Explorateur, sauvegarde,
/// organisation, options pour les développeurs), comme les Paramètres de Windows. Chaque changement s'applique tout de suite ; ceux qui demandent de
/// relancer l'agent le disent. L'installation garde son assistant (<see cref="SetupDialog"/>).
/// </summary>
internal sealed partial class SettingsForm : SectionForm
{
    private readonly AgentConfig _config;
    private readonly SettingsActions _actions;
    private readonly bool _rootFixed;

    public SettingsForm(AgentConfig config, SettingsActions actions, string? section = null)
        : base(T($"Algosafe {Program.ShortVersion} — réglages", $"Algosafe {Program.ShortVersion} — settings"), new Size(860, 600))
    {
        _config = config;
        _actions = actions;
        _rootFixed = config.Folders.Count > 0;
        AddSection(new Section("general", Theme.Icon.Home, T("Général", "General"), T("Général", "General"), General)
            { Dynamic = true, Subtitle = T("Langue, démarrage et icône près de l'horloge.", "Language, start-up and the icon next to the clock.") });
        AddSection(new Section("folders", Theme.Icon.Folder, T("Dossiers et Explorateur", "Folders and Explorer"), T("Dossiers et Explorateur", "Folders and Explorer"), Folders)
            { Dynamic = true, Subtitle = T("Où sont vos dossiers sur ce poste, et comment ils apparaissent.", "Where your folders are on this PC, and how they look.") });
        AddSection(new Section("backup", Theme.Icon.Save, T("Sauvegarde", "Backup"), T("Sauvegarde", "Backup"), Backup)
            { Dynamic = true, Subtitle = T("Une copie chiffrée et datée de vos dossiers sur un disque à vous.", "An encrypted, dated copy of your folders on a disk of yours.") });
        AddSection(new Section("organisation", Theme.Icon.People, T("Organisation", "Organisation"), T("Organisation", "Organisation"), Organisation)
            { Dynamic = true, Subtitle = T("Liens avec votre organisation. Facultatif : ces réglages sont souvent donnés par l'installateur.", "Links with your organisation. Optional: these settings are often given by the installer.") });
        AddSection(new Section("developer", Theme.Icon.Developer, T("Options pour les développeurs", "Developer options"), T("Options pour les développeurs", "Developer options"), Developer)
            { Dynamic = true, Subtitle = T("Vérifier qu'Algosafe fonctionne bien sur ce poste.", "Check that Algosafe works properly on this PC.") });
        _selfTest.Changed += SelfTestChanged;
        NavFooter = $"Algosafe {Program.ShortVersion}";
        Select(section);
    }

    private int CardWidth => Math.Min(ContentWidth - S(12), S(640));
    private int TextWidth => CardWidth - S(28);

    private static FlowLayoutPanel Stack(params Control[] content)
    {
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Surface, Padding = new Padding(0, 6, 0, 0) };
        stack.Controls.AddRange(content);
        return stack;
    }

    private CheckBox Check(string text, bool value, string? imposedBy, Action<bool> changed)
    {
        var box = new CheckBox { Text = text + (imposedBy is null ? "" : T(" — réglé par ", " — set by ") + imposedBy), AutoSize = true, Checked = value, Enabled = imposedBy is null,
            MaximumSize = new Size(TextWidth, 0), Margin = new Padding(0, S(4), 0, S(4)) };
        box.CheckedChanged += (_, _) => changed(box.Checked);
        return box;
    }

    private Label Note(string text) => Theme.Label(text, Theme.Muted, Theme.Small, TextWidth);

    private static ComboBox Combo(IEnumerable<string> items, int selected, int width)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, FlatStyle = FlatStyle.System };
        c.Items.AddRange(items.Cast<object>().ToArray());
        c.SelectedIndex = Math.Max(0, Math.Min(selected, c.Items.Count - 1));
        return c;
    }

    private void Saved(string? what = null, bool restart = false)
    {
        try { _config.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus(T("Réglages non enregistrés : ", "Settings not saved: ") + ex.Message, error: true); return; }
        SetStatus((what ?? T("Enregistré.", "Saved.")) + (restart ? T(" S'applique au prochain démarrage d'Algosafe (Quitter, puis relancer).", " Applies the next time Algosafe starts (Quit, then start it again).") : ""));
    }

    private void Fail(string what, Exception ex)
    {
        Program.Log($"[Réglages] {what} : {ex}");
        SetStatus(what + " : " + ex.Message, error: true);
    }

    // ——— Général ———

    private Control General()
    {
        var language = Combo([T("Langue de Windows", "Windows language"), "Français", "English"], Choice switch { "fr" => 1, "en" => 2, _ => 0 }, S(240));
        language.SelectedIndexChanged += (_, _) =>
        {
            Choice = language.SelectedIndex switch { 1 => "fr", 2 => "en", _ => null };
            Saved(restart: true);
        };

        var autoStart = Check(T("Démarrer Algosafe à l'ouverture de session Windows", "Start Algosafe when I sign in to Windows"), Startup.AutoStartEnabled, Startup.AutoStartImposedBy, on =>
        {
            Startup.SetAutoStart(on);
            Saved();
        });
        var desktop = Check(T("Icône Algosafe sur le Bureau (elle est aussi dans le menu Démarrer)", "Algosafe icon on the Desktop (it is also in the Start menu)"), Startup.HasDesktopShortcut, null, on =>
        {
            try { Startup.SetDesktopShortcut(on); Saved(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { Fail(T("Icône du Bureau", "Desktop icon"), ex); }
        });

        var trayPreview = new PictureBox { Width = S(24), Height = S(24), SizeMode = PictureBoxSizeMode.CenterImage, Margin = new Padding(S(8), S(2), 0, 0) };
        var alertPreview = new PictureBox { Width = S(24), Height = S(24), SizeMode = PictureBoxSizeMode.CenterImage, Margin = new Padding(S(8), S(2), 0, 0) };
        var tray = Combo(AppIcons.Variants.Select(v => v.Name), AppIcons.Variants.ToList().FindIndex(v => v.Id == AppIcons.Variant), S(300));
        var alert = Combo(AppIcons.AlertStyles.Select(v => v.Name), AppIcons.AlertStyles.ToList().FindIndex(v => v.Id == AppIcons.AlertStyle), S(300));
        void Preview()
        {
            var variant = AppIcons.Variants[Math.Max(0, tray.SelectedIndex)].Id;
            SetPreview(trayPreview, AppIcons.Get(variant, ""));
            SetPreview(alertPreview, AppIcons.Get(variant, "-" + AppIcons.AlertStyles[Math.Max(0, alert.SelectedIndex)].Id));
        }
        tray.SelectedIndexChanged += (_, _) => { AppIcons.Variant = AppIcons.Variants[tray.SelectedIndex].Id; Preview(); _actions.TrayIcon(); Saved(); };
        alert.SelectedIndexChanged += (_, _) => { AppIcons.AlertStyle = AppIcons.AlertStyles[alert.SelectedIndex].Id; Preview(); _actions.TrayIcon(); Saved(); };
        Preview();

        // Recherche hors du fil de l'interface : un partage injoignable ne doit pas figer la fenêtre.
        // Largeur fixe : le texte arrive après coup (recherche en tâche de fond) et ne doit pas rester à la largeur du texte d'attente.
        var licenceText = Theme.Label(T("Recherche de la licence…", "Looking for the licence…"), maxWidth: TextWidth);
        // Taille calculée à la main : une étiquette « AutoSize » dont le texte change après l'affichage garde, dans cette
        // carte, la hauteur d'une seule ligne (0.35.0 n'affichait que « Enregistré »).
        licenceText.AutoSize = false;
        licenceText.MinimumSize = licenceText.MaximumSize = Size.Empty;
        void Fit() => licenceText.Size = new Size(TextWidth,
            TextRenderer.MeasureText(licenceText.Text, licenceText.Font, new Size(TextWidth, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height + S(4));
        Fit();
        _ = Task.Run(() =>
        {
            FleetDirectory? fleet = null;
            try { fleet = FleetService.Load(_config); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { }
            return LicenceService.Check(_config, fleet);
        }).ContinueWith(t =>
        {
            var (licence, seats) = t.Result;
            var text = string.Join("\n", licence.Details()) + (seats.Describe() is { Length: > 0 } s ? "\n" + s : "");
            void Show()
            {
                licenceText.Text = text;
                Fit();
                for (Control? c = licenceText.Parent; c is not null; c = c.Parent) c.PerformLayout();
            }
            if (licenceText.IsDisposed) return;
            if (licenceText.IsHandleCreated) licenceText.BeginInvoke(Show);
            else licenceText.HandleCreated += (_, _) => Show();
        }, TaskScheduler.Default);
        var addLicence = Theme.Button(T("Ajouter une licence…", "Add a licence…"), () =>
        {
            using var dialog = new OpenFileDialog { Title = T("Licence Algosafe", "Algosafe licence"), Filter = T("Licence Algosafe", "Algosafe licence") + $" (*{LicenceFile.Extension})|*{LicenceFile.Extension}" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var today = DateOnly.FromDateTime(DateTime.Today);
                Licences.Install(dialog.FileName, EditorKeys.Pinned, LicenceTerms.Windows, today);
                var said = T("Licence ajoutée sur ce poste.", "Licence added on this PC.");
                // Licence d'établissement : déposée sur le partage, tous les postes qui le suivent la trouvent seuls.
                if (LicenceService.SharedFolder(_config) is { } shared && MessageBox.Show(this,
                        T($"Rendre cette licence disponible pour tous les postes de l'établissement ?\n\nElle sera déposée dans {shared} : chaque poste qui suit ce partage la trouvera et la gardera, sans rien faire.",
                          $"Make this licence available to every PC of the organisation?\n\nIt will be put in {shared}: every PC that follows this share will find and keep it, with nothing to do."),
                        T("Licence de l'établissement", "Organisation licence"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    try
                    {
                        var put = Licences.Publish(dialog.FileName, shared, EditorKeys.Pinned, LicenceTerms.Windows, today);
                        said = T($"Licence ajoutée et déposée pour tout l'établissement : {put}.", $"Licence added and shared with the whole organisation: {put}.");
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        said = T($"Licence ajoutée sur ce poste seulement : impossible d'écrire dans {shared} ({ex.Message}). Demandez à votre installateur de l'y déposer.",
                                 $"Licence added on this PC only: cannot write to {shared} ({ex.Message}). Ask your installer to put it there.");
                    }
                }
                Render();
                SetStatus(said);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Fail(T("Licence", "Licence"), ex); }
        });

        var requestLicence = Theme.Button(T("Demander une licence…", "Request a licence…"), () =>
        {
            using var dialog = new LicenceRequestDialog();
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            SetStatus(dialog.MailOpened
                ? T("E-mail de demande préparé dans votre messagerie : envoyez-le. Il est aussi copié dans le presse-papiers.",
                    "Request email prepared in your mail app: send it. It is also copied to the clipboard.")
                : T($"Aucune messagerie ne s'est ouverte : la demande est copiée dans le presse-papiers, collez-la dans un e-mail à {LicenceRequest.Address}.",
                    $"No mail app opened: the request is copied to the clipboard, paste it into an email to {LicenceRequest.Address}."));
        });

        return Stack(
            Theme.Card(T("Licence", "Licence"), CardWidth,
                licenceText,
                addLicence,
                requestLicence,
                Note(T("Facultatif : Algosafe pour Windows reste complet et gratuit sans licence. Une licence d'établissement ajoutée ici peut être déposée sur le partage : tous les postes la trouvent alors seuls. Si la licence prévoit un nombre de postes, un nouveau poste au-delà passe en lecture seule.",
                       "Optional: Algosafe for Windows stays complete and free without a licence. An organisation licence added here can be put on the share: every PC then finds it with nothing to do. If the licence sets a number of seats, a new device beyond it becomes read-only."))),
            Theme.Card(T("Langue", "Language"), CardWidth, language),
            Theme.Card(T("Démarrage", "Start-up"), CardWidth, autoStart, desktop),
            Theme.Card(T("Icône près de l'horloge", "Icon next to the clock"), CardWidth,
                Labeled(T("Icône :", "Icon:"), tray, trayPreview),
                Labeled(T("En cas de problème :", "When there is a problem:"), alert, alertPreview),
                Note(T("Algosafe change d'icône quand un dossier demande votre attention (partage injoignable, conflit, fichier en clair…).", "Algosafe changes its icon when a folder needs your attention (share unreachable, conflict, unencrypted file…)."))));
    }

    private FlowLayoutPanel Labeled(string label, params Control[] content)
    {
        var l = Theme.Label(label);
        l.MinimumSize = new Size(S(140), 0);
        l.Margin = new Padding(0, S(6), S(8), 0);
        var row = Theme.Row([l, .. content]);
        row.WrapContents = false;
        return row;
    }

    private static void SetPreview(PictureBox box, Icon icon)
    {
        var old = box.Image;
        using (var small = new Icon(icon, SystemInformation.SmallIconSize)) box.Image = small.ToBitmap();
        old?.Dispose();
    }

    // ——— Dossiers et Explorateur ———

    private Control Folders()
    {
        var root = Theme.Card(T("Dossier local", "Local folder"), CardWidth,
            Theme.Label(_config.Root, font: Theme.Bold, maxWidth: TextWidth),
            Note(T("Vos dossiers chiffrés y apparaissent en clair, comme avec OneDrive.", "Your encrypted folders appear there in clear, as with OneDrive.")));
        if (_rootFixed)
            root.Controls.Add(Note(T("Il ne peut pas changer tant que des dossiers y sont reliés (retirez-les d'abord).", "It cannot change while folders are linked to it (remove them first).")));
        else
            root.Controls.Add(Theme.Row(Theme.Button(T("Changer…", "Change…"), ChangeRoot)));

        var preview = new PictureBox { Width = S(32), Height = S(32), SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(S(8), 0, 0, 0) };
        var icon = Combo(FolderIcon.Variants.Select(v => v.Name), FolderIcon.Variants.ToList().FindIndex(v => v.Id == FolderIcon.Variant), S(300));
        icon.Enabled = FolderIcon.ImposedVariant is null;
        void ShowIcon()
        {
            using var stream = FolderIcon.OpenVariant(FolderIcon.Variants[Math.Max(0, icon.SelectedIndex)].Id);
            var old = preview.Image;
            preview.Image = stream is null ? null : new Icon(stream, 32, 32).ToBitmap();
            old?.Dispose();
        }
        icon.SelectedIndexChanged += (_, _) =>
        {
            var chosen = FolderIcon.Variants[icon.SelectedIndex].Id;
            FolderIcon.UserVariant = chosen == FolderIcon.DefaultVariant ? null : chosen;
            ShowIcon();
            _actions.FolderIcons();
            Saved();
        };
        ShowIcon();
        var onShare = Check(T("Mettre aussi l'icône sur les dossiers du partage", "Also put the icon on the share folders"), FolderIcon.OnShare, null, on =>
        {
            FolderIcon.OnShare = on;
            var folders = _actions.Folders();
            Task.Run(() =>
            {
                if (on) foreach (var (local, share) in folders) FolderIcon.ApplyTo(local, share, Program.Log);
                else FolderIcon.RemoveFromShares(folders.Select(f => f.Share), Program.Log);
            });
            Saved(on ? T("Icône posée sur les dossiers du partage reliés à ce poste.", "Icon set on the share folders linked to this PC.")
                     : T("Icône retirée des dossiers du partage reliés à ce poste.", "Icon removed from the share folders linked to this PC."));
        });
        var iconCard = Theme.Card(T("Icône des dossiers", "Folder icon"), CardWidth, Labeled(T("Icône :", "Icon:"), icon, preview));
        if (FolderIcon.ImposedVariant is not null) iconCard.Controls.Add(Note(T("Icône réglée par l'installateur du parc.", "Icon set by the fleet installer.")));
        iconCard.Controls.Add(onShare);
        iconCard.Controls.Add(Note(T("Les personnes qui ouvrent le partage reconnaissent ainsi les dossiers Algosafe. Un petit fichier desktop.ini est écrit sur le serveur.",
                                     "People opening the share then recognise Algosafe folders. A small desktop.ini file is written on the server.")));

        var redirect = Check(T("Dossier du partage transparent", "Transparent share folder"), ShareRedirect.Enabled, ShareRedirect.Imposed is null ? null : T("l'installateur du parc", "the fleet installer"), on =>
        {
            ShareRedirect.UserChoice = on;
            _actions.ShareRedirect();
            Saved();
        });
        return Stack(root, iconCard,
            Theme.Card(T("Ouvrir depuis le partage", "Opening from the share"), CardWidth, redirect,
                Note(T("Ouvert dans l'Explorateur, le dossier du partage affiche vos fichiers en clair (il mène à la copie de ce poste), au lieu des fichiers chiffrés.",
                       "Opened in Explorer, the share folder shows your files in clear (it leads to this PC's copy), instead of the encrypted files."))),
            Theme.Card(T("Nom du serveur au lieu de son adresse IP", "Server name instead of its IP address"), CardWidth,
                Note(T("Un dossier réseau ouvert par une adresse IP (\\\\192.168.1.10\\…) déclenche souvent un avertissement de Windows, et ne s'ouvre plus si l'adresse du serveur change. "
                     + "Algosafe peut chercher le nom du serveur, vérifier qu'il mène aux mêmes dossiers, puis vous proposer le remplacement dans vos dossiers Algosafe et dans l'Accès rapide de l'Explorateur. Rien ne change sans votre accord.",
                       "A network folder opened by an IP address (\\\\192.168.1.10\\…) often triggers a Windows warning, and stops opening if the server's address changes. "
                     + "Algosafe can look for the server's name, check that it leads to the same folders, then offer the replacement in your Algosafe folders and in Explorer's Quick access. Nothing changes without your consent.")),
                Theme.Row(Theme.Button(T("Chercher et vérifier…", "Look up and check…"), () => { _actions.ServerNames(this); Render(); }))));
    }

    private void ChangeRoot()
    {
        using var dlg = new FolderBrowserDialog { Description = T("Dossier local d'Algosafe", "Algosafe local folder"), UseDescriptionForTitle = true, ShowNewFolderButton = true };
        if (Directory.Exists(_config.Root)) dlg.InitialDirectory = _config.Root;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var root = SetupDialog.CheckRoot(dlg.SelectedPath);
            var defaultRoot = Path.GetFullPath(new AgentConfig().Root).TrimEnd('\\');
            _config.LocalRoot = string.Equals(root, defaultRoot, StringComparison.OrdinalIgnoreCase) ? null : root;
            Saved(T($"Dossier local : {root}.", $"Local folder: {root}."), restart: true);
            Render();
        }
        catch (ArgumentException ex) { SetStatus(ex.Message, error: true); }
    }

    // ——— Sauvegarde ———

    private Control Backup()
    {
        var disk = _config.Backup;
        bool plugged = disk is not null && Directory.Exists(disk);
        var last = BackupService.LastSuccess;
        var state = Theme.Card(T("Disque de sauvegarde", "Backup disk"), CardWidth,
            Theme.Label(disk is null ? T("Aucun disque choisi : vos dossiers ne sont pas sauvegardés par ce poste.", "No disk chosen: your folders are not backed up by this PC.")
                                     : plugged ? T($"{disk} (branché)", $"{disk} (plugged in)") : T($"{disk} (pas branché en ce moment)", $"{disk} (not plugged in right now)"),
                disk is null ? Theme.Warning : Theme.Text, Theme.Bold, TextWidth),
            Theme.Label(last is null ? T("Pas encore de sauvegarde.", "No backup yet.") : T($"Dernière sauvegarde : {last.Value.ToLocalTime():dddd d MMMM à HH:mm}.", $"Last backup: {last.Value.ToLocalTime():dddd, MMMM d 'at' HH:mm}."), Theme.Muted, maxWidth: TextWidth),
            Note(T("Chaque jour où le disque est branché, Algosafe y copie vos dossiers, toujours chiffrés, en gardant les 14 derniers jours et 8 semaines. " +
                   "Si trop de fichiers changent d'un coup (rançongiciel ?), il s'arrête et vous demande.",
                   "Every day the disk is plugged in, Algosafe copies your folders to it, still encrypted, keeping the last 14 days and 8 weeks. " +
                   "If too many files change at once (ransomware?), it stops and asks you.")));
        var buttons = new List<Control> { Theme.Button(disk is null ? T("Choisir un disque…", "Choose a disk…") : T("Changer de disque…", "Change disk…"), ChooseDisk, primary: disk is null) };
        if (disk is not null)
        {
            var now = Theme.Button(T("Sauvegarder maintenant", "Back up now"), () => { _actions.BackupNow(); SetStatus(T("Sauvegarde lancée : une notification dira quand elle est finie.", "Backup started: a notification will say when it is done.")); }, primary: true);
            now.Enabled = plugged;
            buttons.Insert(0, now);
            buttons.Add(Theme.Button(T("Ne plus sauvegarder", "Stop backing up"), () =>
            {
                if (MessageBox.Show(this, T("Ne plus sauvegarder vos dossiers sur ce disque ? Les sauvegardes déjà faites y restent.", "Stop backing up your folders to this disk? The backups already made stay on it."),
                        "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                _config.Backup = null;
                Saved(T("Sauvegarde automatique désactivée.", "Automatic backup disabled."));
                Render();
            }, danger: true));
        }
        state.Controls.Add(Theme.Row([.. buttons]));

        var restore = Theme.Card(T("Retrouver des dossiers", "Getting folders back"), CardWidth,
            Theme.Label(T("Dossier effacé, abîmé ou chiffré par un rançongiciel ? Reprenez-le depuis un ou plusieurs disques de sauvegarde, à la date voulue.",
                          "Folder erased, damaged or encrypted by ransomware? Take it back from one or more backup disks, at the date you want."), maxWidth: TextWidth),
            Note(T("Pour un seul fichier, la corbeille et les versions précédentes du dossier suffisent souvent (tableau de bord, page du dossier).",
                   "For a single file, the folder's recycle bin and previous versions are often enough (dashboard, folder page).")),
            Theme.Row(Theme.Button(T("Restaurer depuis une sauvegarde…", "Restore from a backup…"), () => RestoreBackupDialog.Run(this, _config, _actions.Protector))));
        return Stack(state, restore);
    }

    private void ChooseDisk()
    {
        using var dlg = new FolderBrowserDialog { Description = T("Disque de sauvegarde (un disque USB à vous, de préférence)", "Backup disk (a USB disk of yours, preferably)"), UseDescriptionForTitle = true, ShowNewFolderButton = true };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var chosen = Path.GetFullPath(dlg.SelectedPath);
        // Le dossier « Algosafe-sauvegardes » lui-même choisi : on garde le disque qui le contient.
        if (string.Equals(Path.GetFileName(chosen.TrimEnd('\\')), Core.Backup.BackupStore.RootName, StringComparison.OrdinalIgnoreCase)) chosen = Path.GetDirectoryName(chosen.TrimEnd('\\'))!;
        bool sameDisk = string.Equals(Path.GetPathRoot(chosen), Path.GetPathRoot(Path.GetFullPath(_config.Root)), StringComparison.OrdinalIgnoreCase);
        if (sameDisk && MessageBox.Show(this, T("Ce dossier est sur le même disque que vos dossiers Algosafe : en cas de panne ou de vol du PC, la sauvegarde serait perdue avec eux. Le choisir quand même ?",
                                                "This folder is on the same disk as your Algosafe folders: if the PC fails or is stolen, the backup would be lost with them. Choose it anyway?"),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        _config.Backup = chosen;
        Saved(T($"Sauvegarde quotidienne sur {chosen} dès que le disque est branché.", $"Daily backup to {chosen} whenever the disk is plugged in."));
        Render();
    }

    // ——— Organisation ———

    private Control Organisation()
    {
        var offDomain = Check(T("Autoriser les personnes sans domaine (identité Algosafe créée sur ce PC, code papier)", "Allow people without a domain (Algosafe identity created on this PC, paper code)"),
            PcIdentity.OffDomainAllowed, PcIdentity.OffDomainImposedBy, on =>
            {
                PcIdentity.SetOffDomainAllowed(on);
                Saved(restart: true);
            });
        bool inFleet;
        try { inFleet = FleetService.Load(_config) is not null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { inFleet = true; }
        var postQuantum = Check(T("Protection post-quantique (clés hybrides recommandées par l'ANSSI, code papier à garder)", "Post-quantum protection (hybrid keys recommended by ANSSI, paper code to keep)"),
            FleetCache.Read().PostQuantum == true, inFleet ? T("l'installateur du parc", "the fleet installer") : null, on =>
            {
                _config.PostQuantumOff = !on;
                Saved();
                _actions.Fleet();
            });
        return Stack(
            ServicesCard(),
            FleetCard(),
            Theme.Card(T("Protection post-quantique", "Post-quantum protection"), CardWidth, postQuantum,
                Note(inFleet
                    ? T("Dans un parc, l'installateur active ou coupe cette protection pour tous (« Gérer le parc… »).", "In a fleet, the installer turns this protection on or off for everyone (\"Manage the fleet…\").")
                    : T("Activée par défaut. Les clés déjà créées le restent si vous la coupez. Les personnes avec qui vous partagez des dossiers doivent avoir Algosafe 0.31.0 ou plus.",
                        "On by default. Keys already created stay if you turn it off. People you share folders with need Algosafe 0.31.0 or later."))),
            Theme.Card(T("Repartir de zéro", "Start from scratch"), CardWidth,
                Note(T("Oublie sur ce poste la liste des services, les réglages du parc et leurs empreintes ; au choix, met de côté ceux du partage et efface votre clé de signature. " +
                       "Les dossiers chiffrés restent reliés.",
                       "Forgets on this PC the department list, the fleet settings and their fingerprints; optionally, sets aside the share's ones and erases your signing key. " +
                       "Encrypted folders stay linked.")),
                Theme.Row(Theme.Button(T("Réinitialiser les réglages…", "Reset the settings…"), () => { if (_actions.Reset(this)) Close(); }, danger: true))),
            Theme.Card(T("Personnes sans domaine", "People without a domain"), CardWidth, offDomain,
                Note(T("Pour les postes et les personnes hors d'un domaine Active Directory (particuliers, associations, petites structures).",
                       "For PCs and people outside an Active Directory domain (individuals, associations, small organisations)."))));
    }

    /// <summary>Partage du premier dossier relié : la liste des services et les réglages du parc sont à côté.</summary>
    private string? FirstShare => _config.Folders.FirstOrDefault()?.SharePath;

    private Control ServicesCard()
    {
        var card = Theme.Card(T("Liste des services", "Department list"), CardWidth);
        if (FirstShare is not { } share)
        {
            card.Controls.Add(Note(ShareLayout.RememberedServices(_config) is { } known
                ? T($"Aucun dossier relié. Dernière liste des services vérifiée sur ce poste : {known}.", $"No linked folder. Last department list verified on this PC: {known}.")
                : T("Aucun dossier relié : choisissez le dossier du partage qui contient la liste des services, ou celui où la créer (de préférence la racine du partage).",
                    "No linked folder: choose the share folder that contains the department list, or the one where to create it (preferably the root of the share).")));
            card.Controls.Add(Theme.Row(Theme.Button(T("Services et responsables…", "Departments and managers…"), OpenServices, primary: true)));
            return card;
        }
        var path = ShareLayout.ServicesPath(_config, share);
        if (!ShareLayout.ServicesPathChosen(_config, share, path) && ServiceDirectory.Exists(path) && !ServiceDirectory.IsPinned(path, PinStore.Default()))
        {
            // Trouvée plus haut dans le partage : jamais suivie sans son empreinte (n'importe qui peut en déposer une).
            card.Controls.Add(Theme.Label(T($"Une liste des services se trouve plus haut sur le partage ({path}) : elle n'est pas encore vérifiée sur ce poste.",
                                            $"A department list is higher up on the share ({path}): it is not yet checked on this PC."), maxWidth: TextWidth));
            card.Controls.Add(Theme.Row(Theme.Button(T("Vérifier son empreinte…", "Check its fingerprint…"), () => { if (ServicesFingerprintDialog.Ask(path)) Render(); }, primary: true)));
            return card;
        }
        ServiceDirectory? list = null;
        try { list = ServiceDirectory.Exists(path) ? ServiceDirectory.LoadPinned(path, PinStore.Default()) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            card.Controls.Add(Theme.Label(ex.Message, Theme.Danger, maxWidth: TextWidth));
            return card;
        }
        if (list is null)
        {
            card.Controls.Add(Note(T("Aucune liste des services sur ce partage : chaque dossier y est personnel, ou ses clés de récupération sont données à sa création.",
                                     "No department list on this share: each folder there is personal, or its recovery keys are given when it is created.")));
            card.Controls.Add(Theme.Label(T("Premier utilisateur de l'organisation ? Créez la liste : vous deviendrez responsable des services, puis vous ajouterez les services et leurs responsables.",
                                            "First user in your organisation? Create the list: you will become the departments manager, then add the departments and their managers."), maxWidth: TextWidth));
            card.Controls.Add(Theme.Row(Theme.Button(T("Créer la liste des services…", "Create the department list…"), OpenServices, primary: true)));
            return card;
        }
        var fingerprint = Convert.ToHexString(list.Versions[0].Hash());
        if (list.Current.Organisation is { } org) card.Controls.Add(Theme.Label(org, font: Theme.Bold, maxWidth: TextWidth));
        card.Controls.Add(Theme.Label(T($"Version {list.Current.Sequence}, {list.Current.Services.Count} service(s), responsable des services : {People.Name(list.Current.PoleSid)}.",
                                        $"Version {list.Current.Sequence}, {list.Current.Services.Count} department(s), departments manager: {People.Name(list.Current.PoleSid)}."), maxWidth: TextWidth));
        card.Controls.Add(Note(T($"Empreinte retenue par ce poste : {FleetFingerprintDialog.Format(fingerprint)[..19]}…", $"Fingerprint kept by this PC: {FleetFingerprintDialog.Format(fingerprint)[..19]}…")));
        card.Controls.Add(Theme.Label(T("Vérifiez qu'il s'agit bien de la liste de votre organisation : saisissez l'empreinte donnée par le responsable des services.",
                                        "Check that it is really your organisation's list: enter the fingerprint given by the departments manager."), maxWidth: TextWidth));
        var typed = new TextBox { Width = Math.Min(S(360), TextWidth - S(110)) };
        var check = Theme.Button(T("Vérifier", "Check"), () =>
        {
            try
            {
                ServiceDirectory.PinExplicit(path, PinStore.Default(), typed.Text);
                SetStatus(T("Empreinte conforme : c'est bien la liste de votre organisation.", "Fingerprint matches: this is your organisation's list."));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException or IOException) { SetStatus(ex.Message, error: true); }
        });
        card.Controls.Add(Theme.Row(typed, check));
        card.Controls.Add(Theme.Row(Theme.Button(T("Services et responsables…", "Departments and managers…"), OpenServices)));
        return card;
    }

    /// <summary>Ouvre « Services et responsables… » puis relit la carte (liste créée ou modifiée).</summary>
    private void OpenServices()
    {
        _actions.Services();
        Render();
    }

    private Control FleetCard()
    {
        var card = Theme.Card(T("Réglages du parc", "Fleet settings"), CardWidth);
        var path = FleetService.PathFor(_config);
        try
        {
            if (FleetService.Load(_config) is { } fleet)
            {
                card.Controls.Add(Theme.Label(T($"Ce poste suit les réglages du parc (version {fleet.Current.Sequence}) : {fleet.Current.For(FleetService.CurrentSid(_config)).Describe()}.",
                                                $"This PC follows the fleet settings (version {fleet.Current.Sequence}): {fleet.Current.For(FleetService.CurrentSid(_config)).Describe()}."), maxWidth: TextWidth));
                card.Controls.Add(Note(T("Les réglages fixés par l'installateur apparaissent grisés dans cette fenêtre.", "Settings fixed by the installer appear greyed out in this window.")));
                return card;
            }
            if (path is null || !Core.Fleet.FleetDirectory.Exists(path))
            {
                card.Controls.Add(Note(T("Aucun réglage du parc sur ce partage : vous choisissez tout vous-même.", "No fleet settings on this share: you choose everything yourself.")));
                return card;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            card.Controls.Add(Theme.Label(ex.Message, Theme.Danger, maxWidth: TextWidth));
            return card;
        }
        card.Controls.Add(Theme.Label(T("Des réglages du parc existent sur le partage. Pour que ce poste les suive (et installe les versions validées par l'installateur), saisissez l'empreinte donnée par l'installateur.",
                                        "Fleet settings exist on the share. For this PC to follow them (and install the versions approved by the installer), enter the fingerprint given by the installer."), maxWidth: TextWidth));
        var typed = new TextBox { Width = Math.Min(S(360), TextWidth - S(150)) };
        var follow = Theme.Button(T("Suivre ces réglages", "Follow these settings"), () =>
        {
            try
            {
                var said = new List<string>();
                FleetService.Pin(_config, null, typed.Text.Trim(), said.Add);
                _actions.Fleet();
                SetStatus(string.Join(" ", said));
                Render();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException) { SetStatus(ex.Message, error: true); }
        }, primary: true);
        card.Controls.Add(Theme.Row(typed, follow));
        return card;
    }
}
