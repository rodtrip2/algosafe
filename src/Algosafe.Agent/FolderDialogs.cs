using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Services;
using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>Emplacements voisins d'un dossier du partage : annuaire des clés et liste des services.</summary>
internal static class ShareLayout
{
    public static string Parent(string share) => Path.GetDirectoryName(Path.GetFullPath(share).TrimEnd('\\', '/'))!;
    public static IdentityStore Identities(AgentConfig c, string share) => new(IdentitiesPath(c, share));

    /// <summary>
    /// Annuaire du dossier : celui retenu à l'ajout du dossier, le réglage de l'agent, sinon celui qui est à côté de la liste
    /// des services, d'un dossier parent ou d'un autre dossier relié (<see cref="ShareLocator"/>), sinon à côté du dossier.
    /// </summary>
    public static string IdentitiesPath(AgentConfig c, string share) =>
        LinkFor(c, share)?.Directory ?? c.Directory
        ?? ShareLocator.Directory(share, ServicesPath(c, share), c.Folders.Where(f => !Same(f.SharePath, share)).Select(f => f.Directory ?? Path.Combine(Parent(f.SharePath), TechnicalFolders.Directory))
                                                                  .Concat(c.LastDirectory is { } last ? [last] : []))
        ?? Path.Combine(Parent(share), TechnicalFolders.Directory);

    /// <summary>
    /// Liste des services du dossier : celle retenue à l'ajout du dossier, le réglage de l'agent, sinon la plus proche
    /// dans les dossiers parents ou celle, déjà épinglée, d'un autre dossier relié (<see cref="ShareLocator"/>) ; à défaut,
    /// l'emplacement à côté du dossier (là où « Créer la liste des services » la crée).
    /// </summary>
    public static string ServicesPath(AgentConfig c, string share) =>
        LinkFor(c, share)?.Services ?? c.Services
        ?? ShareLocator.Services(share, KnownServices(c, share), PinStore.Default())
        ?? DefaultServicesPath(share);

    /// <summary>Emplacement d'avant la 0.19.3 : juste à côté du dossier (liste suivie sans empreinte à la première ouverture).</summary>
    public static string DefaultServicesPath(string share) => Path.Combine(Parent(share), ServiceDirectory.DefaultName);

    /// <summary>La liste vient-elle d'un emplacement sûr (choisi, réglé, ou à côté du dossier comme avant), et non d'une recherche ?</summary>
    public static bool ServicesPathChosen(AgentConfig c, string share, string path) =>
        LinkFor(c, share)?.Services is not null || c.Services is not null || Same(path, DefaultServicesPath(share));

    private static IEnumerable<string> KnownServices(AgentConfig c, string share) =>
        c.Folders.Where(f => !Same(f.SharePath, share))
                 .Select(f => f.Services ?? ShareLocator.Up(f.SharePath, ServiceDirectory.DefaultName, ServiceDirectory.Exists).FirstOrDefault() ?? DefaultServicesPath(f.SharePath))
                 .Concat(c.LastServices is { } last ? [last] : []);

    /// <summary>
    /// Retient la liste des services vérifiée et son annuaire (0.20.0), pour les retrouver quand plus aucun dossier n'est relié.
    /// Renvoie vrai si la mémoire a changé (à enregistrer).
    /// </summary>
    public static bool Remember(AgentConfig c, string servicesPath, string? directory)
    {
        bool changed = false;
        if (directory is not null && System.IO.Directory.Exists(directory) && !string.Equals(c.LastDirectory, directory, StringComparison.OrdinalIgnoreCase))
        {
            c.LastDirectory = directory;
            changed = true;
        }
        try
        {
            if (!ServiceDirectory.Exists(servicesPath) || !ServiceDirectory.IsPinned(servicesPath, PinStore.Default())) return changed;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return changed; }
        if (!string.Equals(c.LastServices, servicesPath, StringComparison.OrdinalIgnoreCase)) { c.LastServices = servicesPath; changed = true; }
        return changed;
    }

    /// <summary>Liste des services à ouvrir sans dossier relié : le réglage de l'agent, sinon la dernière vérifiée sur ce poste.</summary>
    public static string? RememberedServices(AgentConfig c) => c.Services ?? c.LastServices;

    /// <summary>Annuaire qui va avec une liste des services : le réglage, la mémoire du poste, sinon celui qui est à côté d'elle.</summary>
    public static string DirectoryBeside(AgentConfig c, string servicesPath)
    {
        var beside = Path.Combine(Parent(servicesPath), TechnicalFolders.Directory);
        return c.Directory ?? (System.IO.Directory.Exists(beside) ? beside : null)
            ?? (c.LastDirectory is { } last && System.IO.Directory.Exists(last) ? last : null) ?? beside;
    }

    private static FolderLink? LinkFor(AgentConfig c, string share) => c.Folders.FirstOrDefault(f => Same(f.SharePath, share));

    private static bool Same(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    public static ServiceDirectory? Services(AgentConfig c, string share)
    {
        var p = ServicesPath(c, share);
        if (!ServiceDirectory.Exists(p)) return null;
        // Audit du 30/11, M3 : la première liste trouvée n'est plus crue sur parole (n'importe qui peut en déposer une à
        // côté des dossiers) : depuis les fenêtres de l'agent, son empreinte est demandée avant de l'épingler.
        if (!ServiceDirectory.IsPinned(p, PinStore.Default()) && !ServicesFingerprintDialog.Ask(p))
            throw new InvalidDataException(T("Liste des services pas encore vérifiée sur ce poste : saisissez l'empreinte donnée par le responsable des services (ici, ou dans « Réglages… »).",
                "Department list not yet checked on this PC: enter the fingerprint given by the departments manager (here, or in \"Settings…\")."));
        return ServiceDirectory.LoadPinned(p, PinStore.Default());
    }

    /// <summary>Vérifie que le compte courant ouvre le dossier ; renvoie son identifiant et s'il peut écrire.</summary>
    public static (Guid FolderId, bool CanWrite) Check(AgentConfig c, string share)
    {
        using var test = Open(c, share);
        return (test.Journal.Current.FolderId, test.CanWrite);
    }

    /// <summary>Ouvre le dossier du partage avec l'identité de ce poste.</summary>
    public static SecureFolder Open(AgentConfig c, string share)
    {
        if (!FolderJournal.Exists(share)) throw new InvalidOperationException(T("Ce dossier n'est pas un dossier Algosafe.", "This is not an Algosafe folder."));
        var services = Services(c, share);
        var identities = Identities(c, share);
        return SecureFolder.Open(share, PcIdentity.For(identities), identities, PinStore.Default(), services is null ? null : services.At);
    }

    public static string UniqueLocalName(AgentConfig c, string wanted)
    {
        var name = string.Concat(wanted.Split(Path.GetInvalidFileNameChars())).Trim();
        if (name.Length == 0) name = "Dossier";
        var candidate = name;
        for (int i = 2; c.Folders.Any(f => string.Equals(f.LocalName, candidate, StringComparison.OrdinalIgnoreCase)); i++) candidate = $"{name} ({i})";
        return candidate;
    }
}

/// <summary>Petite base commune : boîte de dialogue en colonnes, boutons OK / Annuler, message d'erreur en bas.</summary>
internal abstract class SimpleDialog : Form
{
    protected readonly TableLayoutPanel Grid = new() { ColumnCount = 3, AutoSize = true, Dock = DockStyle.Fill };
    protected readonly Label Status = new() { AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Color.DarkRed };
    private int _row;

    protected SimpleDialog(string title, string okText, string? cancelText = null)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        Icon = AppIcons.Main;
        Controls.Add(Grid);
        Load += (_, _) =>
        {
            AddFull(Status);
            var ok = new Button { Text = okText, AutoSize = true };
            var cancel = new Button { Text = cancelText ?? T("Annuler", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
            buttons.Controls.AddRange([cancel, ok]);
            AddFull(buttons);
            AcceptButton = ok; CancelButton = cancel;
            ok.Click += (_, _) =>
            {
                Status.Text = "";
                try { if (Accept()) DialogResult = DialogResult.OK; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                               or ArgumentException or System.Security.Cryptography.CryptographicException)
                {
                    Program.Log($"[{Text}] {ex}");
                    Status.Text = ex.Message;
                }
            };
        };
    }

    protected abstract bool Accept();

    protected void AddRow(string label, Control control, Control? extra = null) =>
        AddRow(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, control, extra);

    /// <summary>Ligne dont le libellé peut changer (case à cocher qui modifie le texte).</summary>
    protected void AddRow(Label label, Control control, Control? extra = null)
    {
        Grid.Controls.Add(label, 0, _row);
        Grid.Controls.Add(control, 1, _row);
        if (extra is not null) Grid.Controls.Add(extra, 2, _row);
        _row++;
    }

    protected void AddFull(Control control)
    {
        Grid.Controls.Add(control, 0, _row);
        Grid.SetColumnSpan(control, 3);
        _row++;
    }

    /// <summary>
    /// « Parcourir… » et « Stockage en ligne… » (0.26.0) : le second propose les dossiers synchronisés par les applications
    /// des fournisseurs (kDrive, Google Drive, OneDrive, iCloud Drive, Proton Drive, Nextcloud, Dropbox) trouvés sur ce poste.
    /// </summary>
    protected static Control BrowseOrCloud(TextBox target, string description)
    {
        var cloud = new Button { Text = T("Stockage en ligne…", "Online storage…"), AutoSize = true };
        cloud.Click += (_, _) =>
        {
            var menu = new ContextMenuStrip();
            var roots = Core.Files.CloudStorage.Roots();
            if (roots.Count == 0 && RemoteShares.All().Count == 0)
                menu.Items.Add(new ToolStripMenuItem(T("Aucun stockage en ligne trouvé : installez d'abord l'application du fournisseur (kDrive, Google Drive, OneDrive, iCloud, Proton Drive…).",
                    "No online storage found: first install the provider's app (kDrive, Google Drive, OneDrive, iCloud, Proton Drive…).")) { Enabled = false });
            foreach (var r in roots) menu.Items.Add($"{r.Provider} — {r.Path}", null, (_, _) => target.Text = r.Path);
            foreach (var e in RemoteShares.All())
                menu.Items.Add($"WebDAV — {e.User} @ {new Uri(e.Url).Host}", null, (_, _) => target.Text = RemoteShares.MirrorOf(e));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(T("WebDAV sans application (kDrive, Nextcloud, ownCloud…)…", "WebDAV without an app (kDrive, Nextcloud, ownCloud…)…"), null, (_, _) =>
            {
                using var dlg = new WebDavDialog();
                if (dlg.ShowDialog() == DialogResult.OK && dlg.MirrorPath is { } mirror) target.Text = mirror;
            });
            menu.Show(cloud, new Point(0, cloud.Height));
        };
        var row = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
        row.Controls.AddRange([Browse(target, description), cloud]);
        return row;
    }

    /// <param name="technical">Dossier technique attendu (.algosafe-parc…) : il est caché, donc invisible dans le choix de
    /// dossier ; choisir le dossier du partage qui le contient suffit.</param>
    protected static Button Browse(TextBox target, string description, string? technical = null)
    {
        var b = new Button { Text = T("Parcourir…", "Browse…"), AutoSize = true };
        b.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = description, UseDescriptionForTitle = true, ShowNewFolderButton = false };
            if (Directory.Exists(target.Text)) dlg.InitialDirectory = target.Text;
            if (dlg.ShowDialog() != DialogResult.OK) return;
            var chosen = dlg.SelectedPath;
            if (technical is not null && !string.Equals(Path.GetFileName(chosen.TrimEnd('\\', '/')), technical, StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(Path.Combine(chosen, technical)))
                chosen = Path.Combine(chosen, technical);
            target.Text = chosen;
        };
        return b;
    }
}

/// <summary>Empreinte d'une liste des services trouvée sur le partage et pas encore épinglée sur ce poste.</summary>
internal sealed class ServicesFingerprintDialog : SimpleDialog
{
    private readonly string _path;
    private readonly TextBox _fingerprint = new() { Width = 360 };

    private ServicesFingerprintDialog(string path) : base(T("Algosafe — liste des services", "Algosafe — department list"), T("Vérifier", "Check"))
    {
        _path = path;
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(520, 0), Text = T(
            $"Une liste des services se trouve sur le partage ({path}). Elle désigne les responsables qui pourront récupérer les dossiers : "
            + "avant de la suivre, ce poste vérifie qu'il s'agit bien de celle de votre organisation.\n\nSaisissez l'empreinte donnée par le responsable des services (au moins 16 caractères).",
            $"A department list is on the share ({path}). It names the managers who will be able to recover the folders: "
            + "before following it, this PC checks that it is really your organisation's list.\n\nEnter the fingerprint given by the departments manager (at least 16 characters).") });
        AddRow(T("Empreinte :", "Fingerprint:"), _fingerprint);
    }

    protected override bool Accept()
    {
        ServiceDirectory.PinExplicit(_path, PinStore.Default(), _fingerprint.Text);
        Program.Log("Liste des services épinglée après vérification de son empreinte.");
        return true;
    }

    /// <summary>Demande l'empreinte (fil de l'interface seulement) ; vrai si la liste est maintenant épinglée.</summary>
    public static bool Ask(string path)
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA) return false;
        using var dlg = new ServicesFingerprintDialog(path);
        return dlg.ShowDialog() == DialogResult.OK;
    }
}

/// <summary>Relier à ce poste un dossier Algosafe existant du partage.</summary>
internal sealed class AddFolderDialog : SimpleDialog
{
    private readonly AgentConfig _config;
    private readonly TextBox _share = new() { Width = 340 };
    private readonly TextBox _name = new() { Width = 340 };
    private readonly CheckBox _offline = new() { Text = T("Disponible hors ligne (7 jours)", "Available offline (7 days)"), AutoSize = true };

    /// <param name="share">Dossier choisi d'avance (clic droit de l'Explorateur).</param>
    public AddFolderDialog(AgentConfig config, string? share = null) : base(T("Ajouter un dossier Algosafe", "Add an Algosafe folder"), T("Ajouter", "Add"))
    {
        _config = config;
        AddRow(T("Dossier du partage :", "Share folder:"), _share, BrowseOrCloud(_share, T("Dossier Algosafe sur le partage", "Algosafe folder on the share")));
        AddRow(T("Nom sur ce poste :", "Name on this PC:"), _name);
        AddFull(_offline);
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(520, 0), Text = T("Vous devez faire partie des membres du dossier : demandez à son administrateur de vous ajouter (menu Partager).", "You must be a member of the folder: ask its administrator to add you (Share menu).") });
        _share.TextChanged += (_, _) => { if (_name.Text.Length == 0 || _name.Tag is true) { _name.Text = Path.GetFileName(_share.Text.TrimEnd('\\', '/')); _name.Tag = true; } };
        _name.KeyPress += (_, _) => _name.Tag = false;
        if (share is not null) _share.Text = share;
    }

    public FolderLink? Link { get; private set; }

    protected override bool Accept()
    {
        var share = Path.GetFullPath(_share.Text.Trim());
        var (id, canWrite) = ShareLayout.Check(_config, share);
        if (_config.Folders.Any(f => f.FolderId == id)) throw new InvalidOperationException(T("Ce dossier est déjà relié à ce poste.", "This folder is already linked to this PC."));
        var services = ShareLayout.ServicesPath(_config, share);
        Link = new FolderLink(share, ShareLayout.UniqueLocalName(_config, _name.Text))
        {
            FolderId = id, Offline = _offline.Checked,
            Services = ServiceDirectory.Exists(services) && ServiceDirectory.IsPinned(services, PinStore.Default()) ? services : null,
            Directory = ShareLayout.IdentitiesPath(_config, share),
        };
        Program.Log($"Dossier ajouté depuis l'agent : {share} ({(canWrite ? "lecture et écriture" : "lecture seule")}).");
        return true;
    }
}

/// <summary>Créer un dossier sécurisé sur le partage : dossier de service (cadres de la liste des services) ou dossier personnel.</summary>
internal sealed class CreateFolderDialog : SimpleDialog
{
    private readonly AgentConfig _config;
    private readonly TextBox _parent = new() { Width = 340 };
    private readonly TextBox _name = new() { Width = 340 };
    private readonly RadioButton _serviceKind = new() { Text = T("Dossier de service", "Service folder"), AutoSize = true, Checked = true };
    private readonly RadioButton _personalKind = new() { Text = T("Dossier personnel (rattaché à aucun service, code papier personnel)", "Personal folder (no service, personal paper code)"), AutoSize = true };
    private readonly ComboBox _service = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340 };
    private ServiceDirectory? _services;

    private readonly string? _existing;

    /// <param name="parent">Emplacement choisi d'avance (clic droit de l'Explorateur).</param>
    /// <param name="existing">Dossier ordinaire à chiffrer sur place : il devient le dossier Algosafe (son contenu est chiffré ensuite).</param>
    public CreateFolderDialog(AgentConfig config, string? parent = null, string? existing = null)
        : base(existing is null ? T("Créer un dossier sécurisé", "Create a secure folder") : T("Chiffrer un dossier existant", "Encrypt an existing folder"),
               existing is null ? T("Créer", "Create") : T("Chiffrer", "Encrypt"))
    {
        _config = config;
        _existing = existing is null ? null : Path.GetFullPath(existing).TrimEnd('\\', '/');
        var first = config.Folders.FirstOrDefault()?.SharePath;
        if (_existing is not null) { _parent.Text = ShareLayout.Parent(_existing); _name.Text = Path.GetFileName(_existing); _parent.ReadOnly = _name.ReadOnly = true; }
        else if (parent is not null) _parent.Text = parent;
        else if (first is not null) _parent.Text = ShareLayout.Parent(first);
        if (_existing is not null) AddRow(T("Emplacement sur le partage :", "Location on the share:"), _parent);
        else AddRow(T("Emplacement sur le partage :", "Location on the share:"), _parent, BrowseOrCloud(_parent, T("Emplacement du nouveau dossier sur le partage", "Location of the new folder on the share")));
        AddRow(T("Nom du dossier :", "Folder name:"), _name);
        AddFull(_serviceKind);
        AddRow(T("Service :", "Service:"), _service);
        AddFull(_personalKind);
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0),
            Text = T("Vous serez propriétaire du dossier. Un dossier de service est récupérable par son responsable de service et le responsable des services ; " +
                   "un dossier personnel, par vous seul grâce à un code papier (et par la clé de dernier recours, sur procédure écrite).",
                   "You will own the folder. A service folder can be recovered by its service manager and the services manager; " +
                   "a personal folder, by you alone with a paper code (and by the last-resort key, under a written procedure)."),
        });
        _parent.Leave += (_, _) => LoadServices();
        _serviceKind.CheckedChanged += (_, _) => _service.Enabled = _serviceKind.Checked;
        var fleet = Core.Fleet.FleetCache.Read();
        if (!fleet.PersonalFolderAllowed)
        {
            _personalKind.Enabled = false;
            _personalKind.Text += fleet.SharedAccount == true ? T(" — interdit pour un compte partagé (réglé par l'installateur)", " — forbidden for a shared account (set by the installer)")
                                                              : T(" — interdit (par l'installateur ou votre responsable)", " — forbidden (by the installer or your manager)");
        }
        Load += (_, _) => LoadServices();
    }

    public FolderLink? Link { get; private set; }
    public string? PersonalCode { get; private set; }

    private void LoadServices()
    {
        _service.Items.Clear();
        try
        {
            if (_parent.Text.Length == 0) return;
            _services = ShareLayout.Services(_config, Path.Combine(_parent.Text, "x"));
            if (_services is null)
            {
                Status.Text = _personalKind.Enabled ? T("Aucune liste des services trouvée (ni dans cet emplacement ou ses dossiers parents, ni à côté de vos dossiers Algosafe) : seul un dossier personnel peut être créé.", "No department list found (neither at this location or its parent folders, nor next to your Algosafe folders): only a personal folder can be created.")
                                                    : T("Aucune liste des services trouvée (ni dans cet emplacement ou ses dossiers parents, ni à côté de vos dossiers Algosafe), et les dossiers personnels sont interdits sur ce poste : aucun dossier ne peut être créé ici.", "No department list found (neither at this location or its parent folders, nor next to your Algosafe folders), and personal folders are forbidden on this PC: no folder can be created here.");
                if (_personalKind.Enabled) _personalKind.Checked = true;
                return;
            }
            foreach (var s in _services.Current.Services.OrderBy(s => s.Name)) _service.Items.Add(s.Name);
            var me = PcIdentity.Own()?.Id ?? DpapiNgProtector.Create().CurrentUserSid;
            if (_services.Current.IsSharedAccount(me) && _personalKind.Enabled)
            {
                _personalKind.Enabled = false;
                if (_personalKind.Checked) _serviceKind.Checked = true;
                Status.Text = T("Ce compte est un identifiant partagé du service : il ne peut pas avoir de dossier personnel.", "This account is a shared account of the department: it cannot have a personal folder.");
            }
            var mine = FolderCreation.DefaultService(_services.Current, me);
            _service.SelectedItem = mine ?? (_service.Items.Count > 0 ? _service.Items[0] : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Status.Text = T("Liste des services illisible : ", "Service list unreadable: ") + ex.Message; }
    }

    protected override bool Accept()
    {
        var name = _name.Text.Trim();
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new ArgumentException(T("Nom de dossier invalide.", "Invalid folder name."));
        var folder = Path.Combine(Path.GetFullPath(_parent.Text.Trim()), name);
        if (_existing is not null)
        {
            var survey = WorkProgressForm.Run(this, T("Dernière vérification du dossier", "Last check of the folder"), null,
                f => Core.Sync.FolderImport.Inspect(_existing, f.Display), quick: true);
            if (survey.Blockers.Count > 0) throw new InvalidOperationException(string.Join("\n", survey.Blockers));
        }
        else if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) throw new InvalidOperationException(T("Un dossier non vide porte déjà ce nom.", "A non-empty folder already has this name."));
        var identities = ShareLayout.Identities(_config, folder);
        var protector = PcIdentity.For(identities);
        if (identities.Find(protector.CurrentUserSid) is null)
        {
            if (PcIdentity.HasOffDomainIdentity)
                throw new IOException(T("Votre fiche n'a pas pu être publiée dans l'annuaire du partage (droits d'écriture ?).", "Your record could not be published in the share directory (write rights?)."));
            var (_, restored) = identities.CreateOrRestore(protector);
            Program.Log((restored ? "Clé de signature de ce compte remise (copie du poste) dans " : "Clé de signature créée dans ") + identities.Directory);
        }
        bool personal = _personalKind.Checked;
        if (personal && _services?.Current.IsSharedAccount(protector.CurrentUserSid) == true)
            throw new InvalidOperationException(T("Ce compte est un identifiant partagé du service : il ne peut pas avoir de dossier personnel.", "This account is a shared account of the department: it cannot have a personal folder."));
        if (personal && !Core.Fleet.FleetCache.Read().PersonalFolderAllowed) throw new InvalidOperationException(T("Les dossiers personnels vous sont interdits par l'installateur ou votre responsable.", "Personal folders are forbidden for you by the installer or your manager."));
        if (!personal && _service.SelectedItem is null) throw new ArgumentException(T("Choisissez le service du dossier.", "Choose the folder's service."));
        var created = FolderCreation.Create(folder, protector, identities, PinStore.Default(), _services,
            personal ? null : (string)_service.SelectedItem!, personal, ownerName: PcIdentity.Own()?.Name ?? Environment.UserName);
        PersonalCode = created.PersonalCode;
        Link = new FolderLink(folder, ShareLayout.UniqueLocalName(_config, name))
        {
            FolderId = created.FolderId,
            // Retenus pour ce dossier : la liste et l'annuaire trouvés plus haut dans le partage restent les siens même si
            // l'autre dossier qui les a fait trouver est retiré de ce poste.
            Services = _services?.Path, Directory = identities.Directory,
        };
        Program.Log($"Dossier créé depuis l'agent : {folder} ({(personal ? "personnel" : "service " + created.Service)}).");
        return true;
    }
}

/// <summary>Affiche le code personnel une seule fois ; on ne ferme qu'après avoir confirmé l'avoir recopié.</summary>
internal sealed class PersonalCodeDialog : Form
{
    public static string FolderCodeText => T("Recopiez ce code sur papier et gardez-le chez vous. Lui seul vous rendra vos fichiers si votre compte est perdu. Il ne sera plus jamais affiché.",
        "Copy this code on paper and keep it at home. Only this code will give you back your files if your account is lost. It will never be shown again.");

    public PersonalCodeDialog(string code, string? title = null, string? text = null)
    {
        Text = title ?? T("Votre code personnel — Algosafe", "Your personal code — Algosafe");
        text ??= FolderCodeText;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = AppIcons.Main;
        MaximizeBox = MinimizeBox = false; ControlBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Text = text });
        layout.Controls.Add(new Label { AutoSize = true, Text = code, Font = new Font(FontFamily.GenericMonospace, 14, FontStyle.Bold), Padding = new Padding(0, 12, 0, 12) });
        var copied = new CheckBox { Text = T("J'ai recopié le code sur papier ou l'ai enregistré sur une clé USB", "I have copied the code on paper or saved it to a USB drive"), AutoSize = true };
        var usb = new Button { Text = T("Enregistrer sur une clé USB…", "Save to a USB drive…"), AutoSize = true };
        usb.Click += (_, _) => { if (SaveToUsb(this, code, Text, text)) copied.Checked = true; };
        var ok = new Button { Text = T("Fermer", "Close"), AutoSize = true, Enabled = false, DialogResult = DialogResult.OK };
        copied.CheckedChanged += (_, _) => ok.Enabled = copied.Checked;
        layout.Controls.Add(CopyRow(code));
        layout.Controls.Add(usb);
        layout.Controls.Add(copied);
        layout.Controls.Add(ok);
        Controls.Add(layout);
        AcceptButton = ok;
    }

    /// <summary>
    /// Bouton « Copier le code » (gestionnaire de mots de passe…) : presse-papiers protégé, vidé après quelques secondes.
    /// La case « J'ai recopié le code » reste à cocher : une copie dans le presse-papiers n'est pas une sauvegarde.
    /// </summary>
    internal static Control CopyRow(string code)
    {
        var row = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
        var button = new Button { Text = T("Copier le code", "Copy the code"), AutoSize = true };
        var note = new Label { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = SystemColors.GrayText };
        button.Click += (_, _) => note.Text = SecureClipboard.Copy(code) ? SecureClipboard.CopiedText : SecureClipboard.FailedText;
        row.Controls.Add(button);
        row.Controls.Add(note);
        return row;
    }

    /// <summary>
    /// Enregistre le code dans un fichier texte sur une clé USB (jamais sur un disque de ce PC : le code y serait à côté
    /// de ce qu'il protège), puis le relit pour vérifier. Le code n'est jamais écrit dans le journal.
    /// </summary>
    internal static bool SaveToUsb(IWin32Window owner, string code, string title, string explanation)
    {
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Removable && d.IsReady).ToList();
        if (drives.Count == 0)
        {
            MessageBox.Show(owner, T("Aucune clé USB n'est branchée. Branchez-en une, puis cliquez de nouveau sur « Enregistrer sur une clé USB… ».", "No USB drive is plugged in. Plug one in, then click \"Save to a USB drive…\" again."),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        using var dlg = new SaveFileDialog
        {
            Title = T("Enregistrer le code sur une clé USB", "Save the code to a USB drive"),
            InitialDirectory = drives[0].RootDirectory.FullName,
            FileName = T("Algosafe - code papier.txt", "Algosafe - paper code.txt"),
            Filter = T("Fichier texte (*.txt)|*.txt", "Text file (*.txt)|*.txt"),
            OverwritePrompt = true,
        };
        if (dlg.ShowDialog(owner) != DialogResult.OK) return false;
        var root = Path.GetPathRoot(Path.GetFullPath(dlg.FileName));
        if (root is null || root.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(root).DriveType != DriveType.Removable)
        {
            MessageBox.Show(owner, T("Choisissez une clé USB, pas un disque de ce PC ni un dossier du réseau : le code doit être rangé loin du PC.", "Choose a USB drive, not a disk of this PC or a network folder: the code must be kept away from the PC."),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        var content = string.Join("\r\n",
            title,
            "",
            "    " + code,
            "",
            explanation,
            "",
            T("Rangez cette clé USB sous clé, loin du PC, comme un code papier : toute personne qui a ce code peut s'en servir à votre place.",
              "Lock this USB drive away, far from the PC, like a paper code: anyone who has this code can use it in your place."),
            T($"Enregistré le {DateTime.Now:dd/MM/yyyy HH:mm} par {Environment.UserName}.", $"Saved on {DateTime.Now:yyyy-MM-dd HH:mm} by {Environment.UserName}."),
            "");
        try
        {
            File.WriteAllText(dlg.FileName, content, new System.Text.UTF8Encoding(true));
            if (!File.ReadAllText(dlg.FileName).Contains(code, StringComparison.Ordinal)) throw new IOException(T("relecture différente", "read-back mismatch"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(owner, T("Le code n'a pas pu être enregistré : ", "The code could not be saved: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        Program.Log("Code papier enregistré sur une clé USB (le code n'est pas journalisé).");
        MessageBox.Show(owner, T($"Code enregistré dans {dlg.FileName}.\n\nRetirez la clé USB et rangez-la sous clé, loin du PC.", $"Code saved to {dlg.FileName}.\n\nRemove the USB drive and lock it away, far from the PC."),
            "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return true;
    }
}

/// <summary>Rattacher un dossier de service à un autre service (propriétaire) : ses clés de récupération suivent ce service.</summary>
internal sealed class ChangeServiceDialog : SimpleDialog
{
    private readonly FolderAgent _agent;
    private readonly ComboBox _service = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };

    public ChangeServiceDialog(FolderAgent agent, FolderAgent.RecoveryInfo info)
        : base(T($"Changer le service de « {agent.Name} »", $"Change the department of \"{agent.Name}\""), T("Changer", "Change"))
    {
        _agent = agent;
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0),
            Text = T($"Aujourd'hui : service « {info.Service} ». Le responsable du nouveau service et le responsable des services pourront récupérer ce dossier ; " +
                     "l'ancien service n'ouvrira plus les fichiers écrits ensuite. Les membres du dossier ne changent pas.",
                     $"Today: \"{info.Service}\" department. The new department's manager and the departments manager will be able to recover this folder; " +
                     "the old department will no longer open files written afterwards. The folder's members do not change."),
        });
        _service.Items.AddRange(info.OtherServices.Cast<object>().ToArray());
        if (_service.Items.Count > 0) _service.SelectedIndex = 0;
        AddRow(T("Nouveau service :", "New department:"), _service);
    }

    public string? Chosen { get; private set; }
    public string? Who { get; private set; }

    protected override bool Accept()
    {
        if (_service.SelectedItem is not string service) throw new ArgumentException(T("Choisissez un service.", "Choose a department."));
        WorkProgressForm.Wait(this, T("Changement de service", "Changing department"), () => Who = _agent.ChangeService(service));
        Chosen = service;
        return true;
    }
}
