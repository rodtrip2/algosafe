using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Programme d'installation des postes : copie l'agent en cours (et algosafe.exe de même version) dans un dossier, avec
/// installer-algosafe.cmd qui l'installe sur le poste et épingle les réglages du parc (et la liste des services si ce poste
/// en suit une). Aucune clé ni aucun secret dans le dossier : seulement des emplacements et des empreintes publiques.
/// </summary>
internal sealed class InstallKitDialog : SimpleDialog
{
    public const string ScriptName = "installer-algosafe.cmd";
    private readonly FleetDirectory _fleet;
    private readonly TextBox _target = new() { Width = 420 };
    private readonly CheckBox _includeServices = new() { AutoSize = true, Text = T("Inclure la liste des services : chaque poste l'épinglera sans demander son empreinte", "Include the department list: each PC will pin it without asking for its fingerprint") };
    private readonly TextBox _servicesPath = new() { Width = 420 };
    private readonly TextBox _servicesFingerprint = new() { Width = 420, CharacterCasing = CharacterCasing.Upper };
    private readonly Label _servicesHelp = new() { AutoSize = true, MaximumSize = new Size(560, 0) };
    private bool _servicesPinned;
    /// <summary>Liste retenue à la création, vérifiée sur ce poste (null : non incluse).</summary>
    private Core.Services.ServiceDirectory? _services;
    private readonly CheckBox _desktop = new() { AutoSize = true, Text = T("Icône Algosafe sur le Bureau des postes", "Algosafe icon on the PCs' Desktop") };

    public InstallKitDialog(AgentConfig config, FleetDirectory fleet, string target)
        : base(T("Programme d'installation des postes", "Installation program for the PCs"), T("Créer", "Create"))
    {
        _fleet = fleet;
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = T($"L'agent {Program.Version} et « {ScriptName} » sont enregistrés à l'emplacement choisi. Sur chaque poste, un double-clic sur ce script installe Algosafe " +
                     "(sans droit administrateur) et le relie à ce parc : il suivra vos réglages et les versions que vous validez. " +
                     "Sur le partage, ce dossier ne doit être modifiable que par les installateurs : quiconque peut y écrire pourrait remplacer le programme installé sur les postes. " +
                     "Une clé USB doit rester sous votre contrôle, pour la même raison.",
                     $"Agent {Program.Version} and \"{ScriptName}\" are saved in the chosen location. On each PC, double-clicking this script installs Algosafe " +
                     "(no administrator rights) and links it to this fleet: it will follow your settings and the versions you approve. " +
                     "On the share, only installers must be able to modify this folder: anyone who can write there could replace the program installed on the PCs. " +
                     "A USB drive must stay under your control, for the same reason."),
        });
        _target.Text = target;
        var browse = new Button { Text = T("Parcourir…", "Browse…"), AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var f = new FolderBrowserDialog { Description = T("Dossier du programme d'installation", "Installation program folder"), UseDescriptionForTitle = true, ShowNewFolderButton = true };
            if (Directory.Exists(_target.Text)) f.InitialDirectory = _target.Text;
            if (f.ShowDialog() == DialogResult.OK) _target.Text = f.SelectedPath;
        };
        AddRow(T("Dossier :", "Folder:"), _target, browse);
        AddFull(_desktop);
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Text = T("Réglages du parc : ", "Fleet settings: ") + UncPath(fleet.Path) });

        // Liste des services : son empreinte vient de CE poste (liste déjà épinglée, ou empreinte saisie et vérifiée ici),
        // jamais de ce que les postes trouveront sur le partage.
        AddFull(_includeServices);
        var browseServices = new Button { Text = T("Parcourir…", "Browse…"), AutoSize = true };
        browseServices.Click += (_, _) =>
        {
            using var f = new FolderBrowserDialog { Description = T("Dossier .algosafe-services de la liste des services", "Department list .algosafe-services folder"), UseDescriptionForTitle = true };
            if (Directory.Exists(_servicesPath.Text)) f.InitialDirectory = _servicesPath.Text;
            if (f.ShowDialog() == DialogResult.OK) { _servicesPath.Text = f.SelectedPath; RefreshServices(); }
        };
        AddRow(T("Liste :", "List:"), _servicesPath, browseServices);
        AddRow(T("Empreinte :", "Fingerprint:"), _servicesFingerprint);
        AddFull(_servicesHelp);
        _servicesPath.Text = DefaultServicesPath(config, fleet.Path) ?? "";
        _servicesPath.Leave += (_, _) => RefreshServices();
        RefreshServices(initial: true);
        _includeServices.CheckedChanged += (_, _) => UpdateServicesControls();
    }

    /// <summary>Emplacement proposé : celui réglé sur ce poste, sinon à côté du premier dossier, sinon à côté des réglages du parc.</summary>
    internal static string? DefaultServicesPath(AgentConfig config, string fleetPath)
    {
        if (config.Services is { Length: > 0 } configured) return configured;
        var candidates = new List<string>();
        if (config.Folders.FirstOrDefault()?.SharePath is { } share) candidates.Add(ShareLayout.ServicesPath(config, share));
        if (config.LastServices is { Length: > 0 } last) candidates.Add(last);
        if (Path.GetDirectoryName(Path.GetFullPath(fleetPath).TrimEnd('\\', '/')) is { } parent) candidates.Add(Path.Combine(parent, Core.Services.ServiceDirectory.DefaultName));
        try { return candidates.FirstOrDefault(Core.Services.ServiceDirectory.Exists) ?? candidates.FirstOrDefault(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return candidates.FirstOrDefault(); }
    }

    /// <summary>Relit l'emplacement : empreinte affichée si la liste est déjà épinglée ici, sinon à saisir.</summary>
    private void RefreshServices(bool initial = false)
    {
        var path = _servicesPath.Text.Trim();
        _servicesPinned = false;
        bool exists = false;
        try
        {
            exists = path.Length > 0 && Path.IsPathFullyQualified(path) && Core.Services.ServiceDirectory.Exists(path);
            if (exists && Core.Services.ServiceDirectory.IsPinned(path, PinStore.Default()))
            {
                var d = Core.Services.ServiceDirectory.LoadPinned(path, PinStore.Default());
                _servicesFingerprint.Text = FleetFingerprintDialog.Format(Convert.ToHexString(d.Versions[0].Hash()));
                _servicesPinned = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            Program.Log($"[Programme d'installation] Liste des services illisible : {ex.Message}");
            _servicesHelp.Text = T("Liste des services illisible ou différente de celle épinglée sur ce poste : ", "Department list unreadable or different from the one pinned on this PC: ") + ex.Message;
            _servicesHelp.ForeColor = Color.DarkRed;
            if (initial) _includeServices.Checked = false;
            UpdateServicesControls(keepHelp: true);
            return;
        }
        if (!_servicesPinned && _servicesFingerprint.ReadOnly) _servicesFingerprint.Text = "";
        if (initial) _includeServices.Checked = exists;
        _servicesHelp.ForeColor = SystemColors.ControlText;
        _servicesHelp.Text = !exists
            ? T("Aucune liste des services à cet emplacement. Sans elle, les postes ne connaîtront pas les responsables de récupération tant qu'on ne la leur aura pas donnée (« Réglages… »).",
                "No department list at this location. Without it, the PCs will not know the recovery managers until it is given to them (\"Settings…\").")
            : _servicesPinned
                ? T("Empreinte de la liste déjà vérifiée sur ce poste. Vérifiez qu'elle commence comme celle donnée par le responsable des services.",
                    "Fingerprint of the list already checked on this PC. Check that it starts like the one given by the departments manager.")
                : T("Cette liste n'est pas encore vérifiée sur ce poste : saisissez l'empreinte donnée par le responsable des services (au moins 16 caractères). Elle est comparée à la liste avant d'être incluse.",
                    "This list is not yet checked on this PC: enter the fingerprint given by the departments manager (at least 16 characters). It is compared with the list before being included.");
        UpdateServicesControls(keepHelp: true);
    }

    private void UpdateServicesControls(bool keepHelp = false)
    {
        var on = _includeServices.Checked;
        _servicesPath.Enabled = on;
        _servicesFingerprint.Enabled = on;
        _servicesFingerprint.ReadOnly = _servicesPinned;
        _servicesHelp.Visible = on;
        if (!keepHelp && on) RefreshServices();
    }

    /// <summary>Liste à inclure, vérifiée sur ce poste : déjà épinglée, ou épinglée ici avec l'empreinte saisie.</summary>
    private Core.Services.ServiceDirectory? VerifiedServices()
    {
        if (!_includeServices.Checked) return null;
        var path = _servicesPath.Text.Trim();
        if (path.Length == 0 || !Path.IsPathFullyQualified(path) || !Core.Services.ServiceDirectory.Exists(path))
            throw new ArgumentException(T("Aucune liste des services à cet emplacement : choisissez son dossier .algosafe-services, ou décochez « Inclure la liste des services ».",
                "No department list at this location: choose its .algosafe-services folder, or untick \"Include the department list\"."));
        if (Core.Services.ServiceDirectory.IsPinned(path, PinStore.Default())) return Core.Services.ServiceDirectory.LoadPinned(path, PinStore.Default());
        var d = Core.Services.ServiceDirectory.PinExplicit(path, PinStore.Default(), _servicesFingerprint.Text);
        Program.Log("Liste des services épinglée sur ce poste (empreinte saisie à la création du programme d'installation).");
        return d;
    }

    /// <summary>Résumé à afficher dans la fenêtre du parc.</summary>
    public string? Done { get; private set; }

    protected override bool Accept()
    {
        var target = _target.Text.Trim();
        if (target.Length == 0 || !Path.IsPathFullyQualified(target)) throw new ArgumentException(T("Choisissez un dossier.", "Choose a folder."));
        _services = VerifiedServices();
        if (File.Exists(Path.Combine(target, ScriptName))
            && MessageBox.Show(this, T("Ce dossier contient déjà un programme d'installation. Le remplacer ?", "This folder already contains an installation program. Replace it?"),
                               "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
        Directory.CreateDirectory(target);
        var cli = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath!)!, Installer.CliExe);
        var withCli = File.Exists(cli) && Installer.FileVersion(cli) == new Version(Program.Version);
        // Copie avec barre de progression sur un fil à part : vers une clé USB, elle peut prendre une minute ou plus.
        var copies = new List<(string From, string To)> { (Environment.ProcessPath!, Path.Combine(target, Installer.AgentExe)) };
        if (withCli) copies.Add((cli, Path.Combine(target, Installer.CliExe)));
        WorkProgressForm.Run(this, T("Création du programme d'installation", "Creating the installation program"),
            T($"Copie du programme dans {target}…", $"Copying the program to {target}…"), f =>
            {
                var sizes = copies.Select(c => new FileInfo(c.From).Length).ToList();
                var counter = new Core.Text.ProgressCounter(f.Display, sizes.Sum(), items: 0);
                for (int i = 0; i < copies.Count; i++)
                {
                    counter.Begin(0, Path.GetFileName(copies[i].To), sizes[i], sizes[i]);
                    Core.Text.ProgressCopy.CopyFile(copies[i].From, copies[i].To, counter.Add);
                    counter.End();
                }
                counter.Finish(0);
                return true;
            });
        if (!withCli) File.Delete(Path.Combine(target, Installer.CliExe)); // une ancienne version ne doit pas rester à côté
        File.WriteAllText(Path.Combine(target, ScriptName), Script(), new System.Text.UTF8Encoding(false));
        Program.Log($"Programme d'installation des postes créé : {target} (agent {Program.Version}, parc {_fleet.Fingerprint[..16]}…, " +
                    (_services is null ? "sans liste des services)." : $"liste des services {Convert.ToHexString(_services.Versions[0].Hash())[..16]}…)."));
        Done = T($"Programme d'installation créé : {Path.Combine(target, ScriptName)}", $"Installation program created: {Path.Combine(target, ScriptName)}");
        MessageBox.Show(this, T($"Programme d'installation créé dans {target}.\n\nSur chaque poste, double-cliquez sur « {ScriptName} » (une seule fois par personne). " +
                                "Pour une nouvelle version, inutile de le refaire : les postes suivent les versions que vous validez.",
                                $"Installation program created in {target}.\n\nOn each PC, double-click \"{ScriptName}\" (once per person). " +
                                "For a new version there is no need to do it again: the PCs follow the versions you approve."),
            "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return true;
    }

    internal string Script() => BuildScript(UncPath(_fleet.Path), _fleet.Fingerprint,
        _services is null ? null : UncPath(_services.Path), _services is null ? null : Convert.ToHexString(_services.Versions[0].Hash()),
        _desktop.Checked, Program.Version, DateTime.Now, Environment.UserName);

    /// <summary>Script cmd (ASCII hors emplacements, lu en UTF-8) : installe, puis affiche le détail seulement en cas d'échec.</summary>
    internal static string BuildScript(string fleetPath, string fleetFingerprint, string? servicesPath, string? servicesFingerprint,
                                       bool desktop, string version, DateTime when, string author)
    {
        string Q(string path) => "\"" + path.Replace("\"", "").Replace("%", "%%") + "\""; // « % » : début d'une variable dans un script cmd
        var args = $"installer --parc {Q(fleetPath)} --parc-empreinte {fleetFingerprint}";
        if (servicesPath is not null && servicesFingerprint is not null) args += $" --services {Q(servicesPath)} --empreinte {servicesFingerprint}";
        if (desktop) args += " --bureau oui";
        var lines = new List<string>
        {
            "@echo off",
            "chcp 65001 >nul",
            T("rem Algosafe : installe l'agent sur ce poste, relie aux reglages du parc.", "rem Algosafe: installs the agent on this PC, linked to the fleet settings."),
            T($"rem Genere le {when:dd/MM/yyyy HH:mm} par {author}, agent {version}. Aucun secret dans ce dossier.", $"rem Generated on {when:yyyy-MM-dd HH:mm} by {author}, agent {version}. No secret in this folder."),
            // Empreintes complètes dans le script lui-même : l'installation réussit même si ce poste n'atteint pas encore le
            // partage ; les réglages (et la liste) seront vérifiés contre elles dès qu'il l'atteindra (0.41.0).
            T($"rem Empreinte du parc : {fleetFingerprint}", $"rem Fleet fingerprint: {fleetFingerprint}"),
            "setlocal",
            "set \"LOG=%TEMP%\\algosafe-installation.txt\"",
            // Sans ce message, la fenêtre noire reste vide pendant la copie du programme et l'installation semble plantée.
            T("echo Installation d'Algosafe en cours, merci de patienter : cela peut prendre une minute...", "echo Installing Algosafe, please wait: this can take a minute..."),
            $"\"%~dp0{Installer.AgentExe}\" {args} > \"%LOG%\" 2>&1",
            "if errorlevel 1 goto echec",
            T("echo Algosafe est installe : son icone est pres de l'horloge.", "echo Algosafe is installed: its icon is next to the clock."),
            "timeout /t 5 >nul",
            "exit /b 0",
            ":echec",
            "type \"%LOG%\"",
            "echo.",
            T("echo Installation d'Algosafe impossible : detail ci-dessus, aussi dans %LOG%", "echo Algosafe could not be installed: details above, also in %LOG%"),
            "pause",
            "exit /b 1",
            "",
        };
        if (servicesFingerprint is not null)
            lines.Insert(lines.IndexOf("setlocal"), T($"rem Empreinte de la liste des services : {servicesFingerprint}", $"rem Department list fingerprint: {servicesFingerprint}"));
        return string.Join("\r\n", lines);
    }

    /// <summary>Lecteur réseau (P:\…) remplacé par son chemin \\serveur\partage : les autres postes n'ont pas forcément la même lettre.</summary>
    internal static string UncPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (root is not { Length: >= 2 } || root[1] != ':') return full;
        try
        {
            if (new DriveInfo(root).DriveType != DriveType.Network) return full;
            var sb = new System.Text.StringBuilder(1024);
            int len = sb.Capacity;
            if (WNetGetConnection(root[..2], sb, ref len) != 0) return full;
            return Path.Combine(sb.ToString(), full[root.Length..]);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return full; }
    }

    [System.Runtime.InteropServices.DllImport("mpr.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int WNetGetConnection(string localName, System.Text.StringBuilder remoteName, ref int length);
}
