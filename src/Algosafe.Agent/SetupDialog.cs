using Algosafe.Core.Keys;

namespace Algosafe.Agent;

/// <summary>
/// Installation en un double-clic (et réglages ensuite, par le menu de l'icône) : dossier local des dossiers chiffrés,
/// mode sans domaine autorisé ou non, liste des services de l'organisation (facultatif). Aucun droit administrateur.
/// </summary>
internal sealed class SetupDialog : SimpleDialog
{
    private readonly AgentConfig _config;
    private readonly bool _install;
    private readonly TextBox _root = new() { Width = 360 };
    private readonly CheckBox _offDomain = new() { AutoSize = true, Text = "Autoriser les personnes sans domaine (identité Algosafe créée sur ce PC, code papier)" };
    private readonly TextBox _services = new() { Width = 360 };
    private readonly TextBox _fingerprint = new() { Width = 360 };

    public SetupDialog(AgentConfig config, bool install, Version? installed = null)
        : base(install ? (installed is null ? "Installer Algosafe" : $"Mettre à jour Algosafe ({installed} → {Program.Version})") : "Algosafe — réglages",
               install ? (installed is null ? "Installer" : "Mettre à jour") : "Enregistrer")
    {
        _config = config;
        _install = install;
        if (install)
            AddFull(new Label
            {
                AutoSize = true, MaximumSize = new Size(600, 0),
                Text = "Algosafe s'installe dans votre profil (sans droit administrateur) et démarre à chaque ouverture de session. " +
                       "Vos dossiers chiffrés apparaîtront dans le dossier local choisi ci-dessous, comme avec OneDrive.",
            });
        _root.Text = config.Root;
        AddRow("Dossier local :", _root, BrowseNew(_root));
        if (config.Folders.Count > 0)
        {
            _root.Enabled = false;
            AddFull(new Label { AutoSize = true, MaximumSize = new Size(600, 0), Text = "Le dossier local ne peut pas changer tant que des dossiers y sont reliés (retirez-les d'abord)." });
        }
        AddFull(_offDomain);
        if (PcIdentity.OffDomainForbiddenByPolicy)
        {
            _offDomain.Checked = false;
            _offDomain.Enabled = false;
            _offDomain.Text += " — désactivé par votre organisation";
        }
        else _offDomain.Checked = PcIdentity.OffDomainAllowed;
        if (install)
        {
            AddFull(new Label { AutoSize = true, MaximumSize = new Size(600, 0), Text = "Organisation (facultatif) : liste des services et son empreinte, donnée par le responsable des services." });
            AddRow("Liste des services :", _services, Browse(_services, "Dossier .algosafe-services du partage"));
            AddRow("Empreinte :", _fingerprint);
        }
    }

    /// <summary>Messages de l'installation, à afficher à la fin.</summary>
    public List<string> Report { get; } = [];

    private static Button BrowseNew(TextBox target)
    {
        var b = new Button { Text = "Parcourir…", AutoSize = true };
        b.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "Dossier local d'Algosafe", UseDescriptionForTitle = true, ShowNewFolderButton = true };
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
            throw new ArgumentException("Choisissez un dossier sur un disque de ce PC (par exemple C:\\Users\\vous\\Algosafe).");
        path = Path.GetFullPath(path).TrimEnd('\\');
        var drive = new DriveInfo(Path.GetPathRoot(path)!);
        if (drive.DriveType != DriveType.Fixed) throw new ArgumentException("Le dossier local doit être sur un disque interne de ce PC, pas sur un lecteur réseau ou amovible.");
        if (string.Equals(path, Path.GetPathRoot(path)?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Choisissez un dossier, pas la racine du disque.");
        // Un dossier déjà rempli est refusé (sauf l'emplacement par défaut, qui peut contenir un ancien essai).
        if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any()
            && !string.Equals(path, Path.GetFullPath(new AgentConfig().Root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Ce dossier contient déjà des fichiers : choisissez un dossier vide ou un nouveau dossier.");
        return path;
    }

    protected override bool Accept()
    {
        if (_root.Enabled)
        {
            var root = CheckRoot(_root.Text);
            var defaultRoot = Path.GetFullPath(new AgentConfig().Root).TrimEnd('\\');
            _config.LocalRoot = string.Equals(root, defaultRoot, StringComparison.OrdinalIgnoreCase) ? null : root;
        }
        if (!PcIdentity.OffDomainForbiddenByPolicy) PcIdentity.SetOffDomainAllowed(_offDomain.Checked);
        string? services = _services.Text.Trim() is { Length: > 0 } s ? s : null;
        string? fingerprint = _fingerprint.Text.Trim() is { Length: > 0 } f ? f : null;
        if (services is not null && fingerprint is null) throw new ArgumentException("Saisissez aussi l'empreinte de la liste des services.");
        _config.Save();
        Program.Log($"Réglages : dossier local {_config.Root}, sans domaine {(PcIdentity.OffDomainAllowed ? "autorisé" : "désactivé")}.");
        if (_install)
        {
            var rc = Installer.Install(force: false, Report.Add, services, fingerprint);
            if (rc != 0) throw new InvalidOperationException(string.Join("\n", Report));
        }
        return true;
    }
}
