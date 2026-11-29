using Algosafe.Core.Keys;
using Algosafe.Core.Services;
using Algosafe.Core.Sync;

namespace Algosafe.Agent;

/// <summary>Emplacements voisins d'un dossier du partage : annuaire des clés et liste des services.</summary>
internal static class ShareLayout
{
    public static string Parent(string share) => Path.GetDirectoryName(Path.GetFullPath(share).TrimEnd('\\', '/'))!;
    public static IdentityStore Identities(AgentConfig c, string share) => new(c.Directory ?? Path.Combine(Parent(share), ".algosafe-annuaire"));
    public static string ServicesPath(AgentConfig c, string share) => c.Services ?? Path.Combine(Parent(share), ServiceDirectory.DefaultName);

    public static ServiceDirectory? Services(AgentConfig c, string share)
    {
        var p = ServicesPath(c, share);
        return ServiceDirectory.Exists(p) ? ServiceDirectory.LoadPinned(p, PinStore.Default()) : null;
    }

    /// <summary>Vérifie que le compte courant ouvre le dossier ; renvoie son identifiant et s'il peut écrire.</summary>
    public static (Guid FolderId, bool CanWrite) Check(AgentConfig c, string share)
    {
        if (!FolderJournal.Exists(share)) throw new InvalidOperationException("Ce dossier n'est pas un dossier Algosafe.");
        var services = Services(c, share);
        var identities = Identities(c, share);
        using var test = SecureFolder.Open(share, PcIdentity.For(identities), identities, PinStore.Default(), services is null ? null : services.At);
        return (test.Journal.Current.FolderId, test.CanWrite);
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

    protected SimpleDialog(string title, string okText)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        Icon = SystemIcons.Shield;
        Controls.Add(Grid);
        Load += (_, _) =>
        {
            AddFull(Status);
            var ok = new Button { Text = okText, AutoSize = true };
            var cancel = new Button { Text = "Annuler", AutoSize = true, DialogResult = DialogResult.Cancel };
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

    protected void AddRow(string label, Control control, Control? extra = null)
    {
        Grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, _row);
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

    protected static Button Browse(TextBox target, string description)
    {
        var b = new Button { Text = "Parcourir…", AutoSize = true };
        b.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = description, UseDescriptionForTitle = true, ShowNewFolderButton = false };
            if (Directory.Exists(target.Text)) dlg.InitialDirectory = target.Text;
            if (dlg.ShowDialog() == DialogResult.OK) target.Text = dlg.SelectedPath;
        };
        return b;
    }
}

/// <summary>Relier à ce poste un dossier Algosafe existant du partage.</summary>
internal sealed class AddFolderDialog : SimpleDialog
{
    private readonly AgentConfig _config;
    private readonly TextBox _share = new() { Width = 340 };
    private readonly TextBox _name = new() { Width = 340 };
    private readonly CheckBox _offline = new() { Text = "Disponible hors ligne (7 jours)", AutoSize = true };

    public AddFolderDialog(AgentConfig config) : base("Ajouter un dossier Algosafe", "Ajouter")
    {
        _config = config;
        AddRow("Dossier du partage :", _share, Browse(_share, "Dossier Algosafe sur le partage"));
        AddRow("Nom sur ce poste :", _name);
        AddFull(_offline);
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(520, 0), Text = "Vous devez faire partie des membres du dossier : demandez à son administrateur de vous ajouter (menu Partager)." });
        _share.TextChanged += (_, _) => { if (_name.Text.Length == 0 || _name.Tag is true) { _name.Text = Path.GetFileName(_share.Text.TrimEnd('\\', '/')); _name.Tag = true; } };
        _name.KeyPress += (_, _) => _name.Tag = false;
    }

    public FolderLink? Link { get; private set; }

    protected override bool Accept()
    {
        var share = Path.GetFullPath(_share.Text.Trim());
        var (id, canWrite) = ShareLayout.Check(_config, share);
        if (_config.Folders.Any(f => f.FolderId == id)) throw new InvalidOperationException("Ce dossier est déjà relié à ce poste.");
        Link = new FolderLink(share, ShareLayout.UniqueLocalName(_config, _name.Text)) { FolderId = id, Offline = _offline.Checked };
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
    private readonly RadioButton _serviceKind = new() { Text = "Dossier de service", AutoSize = true, Checked = true };
    private readonly RadioButton _personalKind = new() { Text = "Dossier personnel (rattaché à aucun service, code papier personnel)", AutoSize = true };
    private readonly ComboBox _service = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340 };
    private ServiceDirectory? _services;

    public CreateFolderDialog(AgentConfig config) : base("Créer un dossier sécurisé", "Créer")
    {
        _config = config;
        var first = config.Folders.FirstOrDefault()?.SharePath;
        if (first is not null) _parent.Text = ShareLayout.Parent(first);
        AddRow("Emplacement sur le partage :", _parent, Browse(_parent, "Emplacement du nouveau dossier sur le partage"));
        AddRow("Nom du dossier :", _name);
        AddFull(_serviceKind);
        AddRow("Service :", _service);
        AddFull(_personalKind);
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0),
            Text = "Vous serez propriétaire du dossier. Un dossier de service est récupérable par son responsable de service et le responsable des services ; " +
                   "un dossier personnel, par vous seul grâce à un code papier (et par la clé de dernier recours, sur procédure écrite).",
        });
        _parent.Leave += (_, _) => LoadServices();
        _serviceKind.CheckedChanged += (_, _) => _service.Enabled = _serviceKind.Checked;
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
            if (_services is null) { Status.Text = "Pas de liste des services à cet emplacement : seul un dossier personnel peut être créé."; _personalKind.Checked = true; return; }
            foreach (var s in _services.Current.Services.OrderBy(s => s.Name)) _service.Items.Add(s.Name);
            var mine = FolderCreation.DefaultService(_services.Current, PcIdentity.Own()?.Id ?? DpapiNgProtector.Create().CurrentUserSid);
            _service.SelectedItem = mine ?? (_service.Items.Count > 0 ? _service.Items[0] : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Status.Text = "Liste des services illisible : " + ex.Message; }
    }

    protected override bool Accept()
    {
        var name = _name.Text.Trim();
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new ArgumentException("Nom de dossier invalide.");
        var folder = Path.Combine(Path.GetFullPath(_parent.Text.Trim()), name);
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) throw new InvalidOperationException("Un dossier non vide porte déjà ce nom.");
        var identities = ShareLayout.Identities(_config, folder);
        var protector = PcIdentity.For(identities);
        if (identities.Find(protector.CurrentUserSid) is null)
        {
            if (PcIdentity.HasOffDomainIdentity)
                throw new IOException("Votre fiche n'a pas pu être publiée dans l'annuaire du partage (droits d'écriture ?).");
            identities.Create(protector);
            Program.Log("Clé de signature créée dans " + identities.Directory);
        }
        bool personal = _personalKind.Checked;
        if (!personal && _service.SelectedItem is null) throw new ArgumentException("Choisissez le service du dossier.");
        var created = FolderCreation.Create(folder, protector, identities, PinStore.Default(), _services,
            personal ? null : (string)_service.SelectedItem!, personal, ownerName: PcIdentity.Own()?.Name ?? Environment.UserName);
        PersonalCode = created.PersonalCode;
        Link = new FolderLink(folder, ShareLayout.UniqueLocalName(_config, name)) { FolderId = created.FolderId };
        Program.Log($"Dossier créé depuis l'agent : {folder} ({(personal ? "personnel" : "service " + created.Service)}).");
        return true;
    }
}

/// <summary>Affiche le code personnel une seule fois ; on ne ferme qu'après avoir confirmé l'avoir recopié.</summary>
internal sealed class PersonalCodeDialog : Form
{
    public const string FolderCodeText = "Recopiez ce code sur papier et gardez-le chez vous. Lui seul vous rendra vos fichiers si votre compte est perdu. Il ne sera plus jamais affiché.";

    public PersonalCodeDialog(string code, string title = "Votre code personnel — Algosafe", string text = FolderCodeText)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false; ControlBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Text = text });
        layout.Controls.Add(new Label { AutoSize = true, Text = code, Font = new Font(FontFamily.GenericMonospace, 14, FontStyle.Bold), Padding = new Padding(0, 12, 0, 12) });
        var copied = new CheckBox { Text = "J'ai recopié le code sur papier", AutoSize = true };
        var ok = new Button { Text = "Fermer", AutoSize = true, Enabled = false, DialogResult = DialogResult.OK };
        copied.CheckedChanged += (_, _) => ok.Enabled = copied.Checked;
        layout.Controls.Add(copied);
        layout.Controls.Add(ok);
        Controls.Add(layout);
        AcceptButton = ok;
    }
}
