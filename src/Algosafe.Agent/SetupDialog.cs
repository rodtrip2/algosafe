using Algosafe.Core.Keys;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Installation en un double-clic (et réglages ensuite, par le menu de l'icône) : dossier local des dossiers chiffrés,
/// mode sans domaine autorisé ou non, liste des services et réglages du parc de l'organisation (facultatifs). Aucun droit administrateur.
/// </summary>
internal sealed class SetupDialog : SimpleDialog
{
    private readonly AgentConfig _config;
    private readonly bool _install;
    private readonly TextBox _root = new() { Width = 360 };
    private readonly CheckBox _offDomain = new() { AutoSize = true, Text = T("Autoriser les personnes sans domaine (identité Algosafe créée sur ce PC, code papier)", "Allow people without a domain (Algosafe identity created on this PC, paper code)") };
    private readonly CheckBox _autoStart = new() { AutoSize = true, Text = T("Démarrer Algosafe à l'ouverture de session Windows", "Start Algosafe when I sign in to Windows") };
    private readonly CheckBox _desktop = new() { AutoSize = true, Text = T("Icône Algosafe sur le Bureau (elle est aussi dans le menu Démarrer)", "Algosafe icon on the Desktop (it is also in the Start menu)") };
    private readonly CheckBox _shareRedirect = new() { AutoSize = true, Text = T("Dossier du partage transparent : ouvert dans l'Explorateur, il affiche vos fichiers en clair, avec l'icône Algosafe", "Transparent share folder: opened in Explorer, it shows your files in clear, with the Algosafe icon") };
    private readonly TextBox _services = new() { Width = 360 };
    private readonly TextBox _fingerprint = new() { Width = 360 };
    private readonly TextBox _fleet = new() { Width = 360 };
    private readonly TextBox _fleetFingerprint = new() { Width = 360 };
    private readonly ComboBox _language = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
    private readonly ComboBox _folderIcon = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340 };
    private readonly PictureBox _folderIconPreview = new() { Width = 32, Height = 32, SizeMode = PictureBoxSizeMode.Zoom };
    private readonly ComboBox _trayIcon = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340 };
    private readonly ComboBox _alertStyle = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340 };
    private readonly PictureBox _trayIconPreview = new() { Width = 24, Height = 24, SizeMode = PictureBoxSizeMode.CenterImage };
    private readonly PictureBox _alertPreview = new() { Width = 24, Height = 24, SizeMode = PictureBoxSizeMode.CenterImage };
    private bool _askFleet;

    public SetupDialog(AgentConfig config, bool install, Version? installed = null)
        : base(install ? (installed is null ? T("Installer Algosafe", "Install Algosafe") : T($"Mettre à jour Algosafe ({installed} → {Program.Version})", $"Update Algosafe ({installed} → {Program.Version})")) : T($"Algosafe {Program.ShortVersion} — réglages", $"Algosafe {Program.ShortVersion} — settings"),
               install ? (installed is null ? T("Installer", "Install") : T("Mettre à jour", "Update")) : T("Enregistrer", "Save"))
    {
        _config = config;
        _install = install;
        if (install)
            AddFull(new Label
            {
                AutoSize = true, MaximumSize = new Size(600, 0),
                Text = T("Algosafe s'installe dans votre profil (sans droit administrateur) et s'ajoute au menu Démarrer. " +
                       "Vos dossiers chiffrés apparaîtront dans le dossier local choisi ci-dessous, comme avec OneDrive.",
                       "Algosafe installs in your profile (no administrator rights) and is added to the Start menu. " +
                       "Your encrypted folders will appear in the local folder chosen below, as with OneDrive."),
            });
        _root.Text = config.Root;
        AddRow(T("Dossier local :", "Local folder:"), _root, BrowseNew(_root));
        if (config.Folders.Count > 0)
        {
            _root.Enabled = false;
            AddFull(new Label { AutoSize = true, MaximumSize = new Size(600, 0), Text = T("Le dossier local ne peut pas changer tant que des dossiers y sont reliés (retirez-les d'abord).", "The local folder cannot change while folders are linked to it (remove them first).") });
        }
        _language.Items.AddRange([T("Langue de Windows", "Windows language"), "Français", "English"]);
        _language.SelectedIndex = Choice switch { "fr" => 1, "en" => 2, _ => 0 };
        AddRow(T("Langue :", "Language:"), _language);
        // Icône des dossiers Algosafe dans l'Explorateur : A par défaut, ou celle imposée par l'installateur du parc.
        foreach (var (_, name) in FolderIcon.Variants) _folderIcon.Items.Add(name);
        _folderIcon.SelectedIndex = Math.Max(0, FolderIcon.Variants.ToList().FindIndex(v => v.Id == FolderIcon.Variant));
        _folderIcon.SelectedIndexChanged += (_, _) => ShowFolderIcon();
        AddRow(T("Icône des dossiers :", "Folder icon:"), _folderIcon, _folderIconPreview);
        if (FolderIcon.ImposedVariant is not null)
        {
            _folderIcon.Enabled = false;
            AddFull(new Label { AutoSize = true, Text = T("Icône des dossiers réglée par l'installateur du parc.", "Folder icon set by the fleet installer.") });
        }
        ShowFolderIcon();
        // Icône de la zone de notification (et des fenêtres), et sa forme quand un dossier a un problème.
        foreach (var (_, name) in AppIcons.Variants) _trayIcon.Items.Add(name);
        _trayIcon.SelectedIndex = Math.Max(0, AppIcons.Variants.ToList().FindIndex(v => v.Id == AppIcons.Variant));
        foreach (var (_, name) in AppIcons.AlertStyles) _alertStyle.Items.Add(name);
        _alertStyle.SelectedIndex = Math.Max(0, AppIcons.AlertStyles.ToList().FindIndex(v => v.Id == AppIcons.AlertStyle));
        _trayIcon.SelectedIndexChanged += (_, _) => ShowTrayIcon();
        _alertStyle.SelectedIndexChanged += (_, _) => ShowTrayIcon();
        AddRow(T("Icône de la barre des tâches :", "Taskbar icon:"), _trayIcon, _trayIconPreview);
        AddRow(T("En cas de problème :", "When there is a problem:"), _alertStyle, _alertPreview);
        ShowTrayIcon();
        AddFull(_shareRedirect);
        _shareRedirect.Checked = ShareRedirect.Enabled;
        if (ShareRedirect.Imposed is not null)
        {
            _shareRedirect.Enabled = false;
            _shareRedirect.Text += T(" — réglé par l'installateur du parc", " — set by the fleet installer");
        }
        AddFull(_autoStart);
        _autoStart.Checked = Startup.AutoStartEnabled;
        if (Startup.AutoStartImposedBy is { } startBy)
        {
            _autoStart.Enabled = false;
            _autoStart.Text += T(" — réglé par ", " — set by ") + startBy;
        }
        AddFull(_desktop);
        _desktop.Checked = install ? installed is null || Startup.HasDesktopShortcut : Startup.HasDesktopShortcut;
        AddFull(_offDomain);
        _offDomain.Checked = PcIdentity.OffDomainAllowed;
        if (PcIdentity.OffDomainImposedBy is { } by)
        {
            _offDomain.Enabled = false;
            _offDomain.Text += T(" — réglé par ", " — set by ") + by;
        }
        if (install)
        {
            AddFull(new Label { AutoSize = true, MaximumSize = new Size(600, 0), Text = T("Organisation (facultatif) : liste des services et son empreinte, donnée par le responsable des services.", "Organisation (optional): service list and its fingerprint, given by the services manager.") });
            AddRow(T("Liste des services :", "Service list:"), _services, Browse(_services, T("Dossier du partage (qui contient .algosafe-services)", "Share folder (containing .algosafe-services)"), Algosafe.Core.Services.ServiceDirectory.DefaultName));
            AddRow(T("Empreinte :", "Fingerprint:"), _fingerprint);
            AddFull(new Label { AutoSize = true, MaximumSize = new Size(600, 0), Text = T("Réglages du parc (facultatif) : dossier .algosafe-parc et son empreinte, donnés par l'installateur. Il réglera ce poste et validera ses mises à jour.", "Fleet settings (optional): .algosafe-parc folder and its fingerprint, given by the installer. They will configure this PC and approve its updates.") });
            AddRow(T("Réglages du parc :", "Fleet settings:"), _fleet, Browse(_fleet, T("Dossier du partage (qui contient .algosafe-parc)", "Share folder (containing .algosafe-parc)"), Algosafe.Core.Fleet.FleetDirectory.DefaultName));
            AddRow(T("Empreinte :", "Fingerprint:"), _fleetFingerprint);
            _askFleet = true;
        }
        else FleetStatus(config);
    }

    /// <summary>Réglages : état des réglages du parc, ou champ pour les épingler s'ils existent sans l'être.</summary>
    private void FleetStatus(AgentConfig config)
    {
        var path = FleetService.PathFor(config);
        if (path is null) return;
        try
        {
            if (FleetService.Load(config) is { } fleet)
            {
                AddFull(new Label { AutoSize = true, MaximumSize = new Size(600, 0),
                    Text = T($"Réglages du parc épinglés (version {fleet.Current.Sequence}) : {fleet.Current.For(FleetService.CurrentSid(config)).Describe()}.", $"Fleet settings pinned (version {fleet.Current.Sequence}): {fleet.Current.For(FleetService.CurrentSid(config)).Describe()}.") });
                return;
            }
            if (!Core.Fleet.FleetDirectory.Exists(path)) return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AddFull(new Label { AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Color.DarkRed, Text = T("Réglages du parc : ", "Fleet settings: ") + ex.Message });
            return;
        }
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(600, 0),
            Text = T("Des réglages du parc existent sur le partage. Pour que ce poste les suive (et installe les versions validées par l'installateur), saisissez l'empreinte donnée par l'installateur.", "Fleet settings exist on the share. For this PC to follow them (and install the versions approved by the installer), enter the fingerprint given by the installer.") });
        AddRow(T("Empreinte du parc :", "Fleet fingerprint:"), _fleetFingerprint);
        _askFleet = true;
    }

    /// <summary>Messages de l'installation, à afficher à la fin.</summary>
    public List<string> Report { get; } = [];

    private static Button BrowseNew(TextBox target)
    {
        var b = new Button { Text = T("Parcourir…", "Browse…"), AutoSize = true };
        b.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = T("Dossier local d'Algosafe", "Algosafe local folder"), UseDescriptionForTitle = true, ShowNewFolderButton = true };
            var parent = Path.GetDirectoryName(target.Text);
            if (Directory.Exists(target.Text)) dlg.InitialDirectory = target.Text;
            else if (parent is not null && Directory.Exists(parent)) dlg.InitialDirectory = parent;
            if (dlg.ShowDialog() == DialogResult.OK) target.Text = dlg.SelectedPath;
        };
        return b;
    }

    /// <summary>Dossier local valable : disque local du poste (Cloud Files ne fonctionne pas sur un lecteur réseau ou amovible).</summary>
    internal static string CheckRoot(string path)
    {
        path = path.Trim();
        if (path.Length == 0 || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException(T("Choisissez un dossier sur un disque de ce PC (par exemple C:\\Users\\vous\\Algosafe).", "Choose a folder on a disk of this PC (for example C:\\Users\\you\\Algosafe)."));
        path = Path.GetFullPath(path).TrimEnd('\\');
        var drive = new DriveInfo(Path.GetPathRoot(path)!);
        if (drive.DriveType != DriveType.Fixed) throw new ArgumentException(T("Le dossier local doit être sur un disque interne de ce PC, pas sur un lecteur réseau ou amovible.", "The local folder must be on an internal disk of this PC, not on a network or removable drive."));
        if (string.Equals(path, Path.GetPathRoot(path)?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) throw new ArgumentException(T("Choisissez un dossier, pas la racine du disque.", "Choose a folder, not the root of the disk."));
        // Un dossier déjà rempli est refusé (sauf l'emplacement par défaut, qui peut contenir un ancien essai).
        if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any()
            && !string.Equals(path, Path.GetFullPath(new AgentConfig().Root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(T("Ce dossier contient déjà des fichiers : choisissez un dossier vide ou un nouveau dossier.", "This folder already contains files: choose an empty or new folder."));
        if (LocalRootGuard.Problem(path) is { } problem) throw new ArgumentException(problem);
        // Créé tout de suite à son nom : un autre compte du PC ne pourra plus le choisir.
        try { Directory.CreateDirectory(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new ArgumentException(T($"Impossible de créer ce dossier : {e.Message}", $"Cannot create this folder: {e.Message}")); }
        return path;
    }

    private void ShowFolderIcon()
    {
        using var stream = FolderIcon.OpenVariant(FolderIcon.Variants[Math.Max(0, _folderIcon.SelectedIndex)].Id);
        var old = _folderIconPreview.Image;
        _folderIconPreview.Image = stream is null ? null : new Icon(stream, 32, 32).ToBitmap();
        old?.Dispose();
    }

    private void ShowTrayIcon()
    {
        var variant = AppIcons.Variants[Math.Max(0, _trayIcon.SelectedIndex)].Id;
        var alert = AppIcons.AlertStyles[Math.Max(0, _alertStyle.SelectedIndex)].Id;
        Preview(_trayIconPreview, AppIcons.Get(variant, ""));
        Preview(_alertPreview, AppIcons.Get(variant, "-" + alert));
    }

    /// <summary>Aperçu à la taille réelle de la zone de notification (16 px à 100 %).</summary>
    private static void Preview(PictureBox box, Icon icon)
    {
        var old = box.Image;
        using (var small = new Icon(icon, SystemInformation.SmallIconSize)) box.Image = small.ToBitmap();
        old?.Dispose();
    }

    /// <summary>La langue a changé : elle s'applique au prochain démarrage de l'agent.</summary>
    public bool LanguageChanged { get; private set; }

    protected override bool Accept()
    {
        if (_root.Enabled)
        {
            var root = CheckRoot(_root.Text);
            var defaultRoot = Path.GetFullPath(new AgentConfig().Root).TrimEnd('\\');
            _config.LocalRoot = string.Equals(root, defaultRoot, StringComparison.OrdinalIgnoreCase) ? null : root;
        }
        if (_askFleet && _fleetFingerprint.Text.Trim() is { Length: > 0 } ff)
            FleetService.Pin(_config, _fleet.Text.Trim() is { Length: > 0 } fp ? fp : null, ff, Report.Add);
        else if (_fleet.Text.Trim().Length > 0) throw new ArgumentException(T("Saisissez aussi l'empreinte des réglages du parc.", "Also enter the fingerprint of the fleet settings."));
        if (PcIdentity.OffDomainImposedBy is null) PcIdentity.SetOffDomainAllowed(_offDomain.Checked);
        if (Startup.AutoStartImposedBy is null) Startup.SetAutoStart(_autoStart.Checked);
        if (!_install && _desktop.Checked != Startup.HasDesktopShortcut)
            try { Startup.SetDesktopShortcut(_desktop.Checked); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            { Report.Add(T("Icône du Bureau : ", "Desktop icon: ") + ex.Message); }
        string? services = _services.Text.Trim() is { Length: > 0 } s ? s : null;
        string? fingerprint = _fingerprint.Text.Trim() is { Length: > 0 } f ? f : null;
        if (services is not null && fingerprint is null) throw new ArgumentException(T("Saisissez aussi l'empreinte de la liste des services.", "Also enter the fingerprint of the service list."));
        if (FolderIcon.ImposedVariant is null && _folderIcon.SelectedIndex >= 0)
        {
            var chosen = FolderIcon.Variants[_folderIcon.SelectedIndex].Id;
            FolderIcon.UserVariant = chosen == FolderIcon.DefaultVariant ? null : chosen;
        }
        if (_trayIcon.SelectedIndex >= 0) AppIcons.Variant = AppIcons.Variants[_trayIcon.SelectedIndex].Id;
        if (_alertStyle.SelectedIndex >= 0) AppIcons.AlertStyle = AppIcons.AlertStyles[_alertStyle.SelectedIndex].Id;
        if (ShareRedirect.Imposed is null) ShareRedirect.UserChoice = _shareRedirect.Checked;
        var language = _language.SelectedIndex switch { 1 => "fr", 2 => "en", _ => null };
        if (language != Choice) { Choice = language; LanguageChanged = true; }
        _config.Save();
        Program.Log($"Réglages : dossier local {_config.Root}, sans domaine {(PcIdentity.OffDomainAllowed ? "autorisé" : "désactivé")}, "
                    + $"démarrage automatique {(Startup.AutoStartEnabled ? "oui" : "non")}.");
        if (_install)
        {
            // Copie du programme sur un fil à part, avec une barre de progression : sans elle, la fenêtre figée pendant la
            // copie (plus de 100 Mo, parfois depuis une clé USB) faisait croire à un plantage (Roddy, 04/12).
            var desktop = _desktop.Checked;
            var rc = WorkProgressForm.Run(this, T("Installation d'Algosafe", "Installing Algosafe"), null,
                f => Installer.Install(force: false, line => { lock (Report) Report.Add(line); }, services, fingerprint, desktopShortcut: desktop,
                                       progress: f.Display, step: f.Display.Step),
                sta: true); // raccourcis créés par COM : fil STA
            if (rc != 0) throw new InvalidOperationException(string.Join("\n", Report));
        }
        return true;
    }
}
