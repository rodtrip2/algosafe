using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>Réglages imposés à une seule personne : tout « Libre » / « Comme le parc » les retire.</summary>
internal sealed class PersonSettingsDialog : SimpleDialog
{
    private readonly SettingsEditor _editor;

    public PersonSettingsDialog(string title, string help, SettingsEditor editor, FleetSettings current) : base(title, T("Enregistrer", "Save"))
    {
        _editor = editor;
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Text = help });
        AddFull(_editor);
        _editor.Value = current;
    }

    public FleetSettings Settings { get; private set; } = FleetSettings.None;

    protected override bool Accept()
    {
        Settings = _editor.Value;
        return true;
    }
}

/// <summary>Une exception : son nom, les personnes concernées, les réglages qui changent pour elles.</summary>
internal sealed class FleetExceptionDialog : SimpleDialog
{
    private readonly TextBox _label = new() { Width = 360 };
    private readonly TextBox _people = new() { Width = 360, Height = 110, Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly ComboBox _offDomainPeople = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly List<IdentityRecord> _known;
    private readonly SettingsEditor _settings = new(forException: true);

    public FleetExceptionDialog(IdentityStore store, FleetException? current) : base(T("Exception aux réglages du parc", "Exception to the fleet settings"), T("Enregistrer", "Save"))
    {
        _known = SafeList(store);
        foreach (var p in _known) _offDomainPeople.Items.Add($"{p.Name} ({p.Sid[..10]}…)");
        AddRow(T("Nom :", "Name:"), _label);
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Text = T("Personnes, une par ligne : compte du domaine (DOMAINE\\nom) ou identifiant K-… d'une personne sans domaine.", "People, one per line: domain account (DOMAIN\\name) or K-… identifier of a person without a domain.") });
        AddRow(T("Personnes :", "People:"), _people);
        var add = new Button { Text = T("Ajouter", "Add"), AutoSize = true, Enabled = _known.Count > 0 };
        add.Click += (_, _) =>
        {
            if (_offDomainPeople.SelectedIndex < 0) return;
            var p = _known[_offDomainPeople.SelectedIndex];
            _people.AppendText((_people.Text.Length == 0 || _people.Text.EndsWith('\n') ? "" : Environment.NewLine) + $"{p.Sid}  # {p.Name}" + Environment.NewLine);
        };
        AddRow(T("Sans domaine :", "Without a domain:"), _offDomainPeople, add);
        AddFull(_settings);
        if (current is not null)
        {
            _label.Text = current.Label;
            _people.Text = string.Join(Environment.NewLine, current.Sids.Select(s => OffDomainIdentity.IsKeyId(s) ? $"{s}  # {People.Name(s)}" : People.Name(s)));
            _settings.Value = current.Settings;
        }
    }

    private static List<IdentityRecord> SafeList(IdentityStore store)
    {
        try { var l = store.ListOffDomain().ToList(); People.Learn(l); return l; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public string ExceptionName => _label.Text.Trim();
    public List<string> Sids { get; } = [];
    public FleetSettings Settings => _settings.Value;

    protected override bool Accept()
    {
        if (ExceptionName.Length == 0) throw new ArgumentException(T("Donnez un nom à l'exception (par exemple « Équipe de nuit »).", "Give the exception a name (for example \"Night shift\")."));
        Sids.Clear();
        foreach (var raw in _people.Lines)
        {
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) continue;
            var sid = OffDomainIdentity.IsKeyId(line) ? line : ShareForm.SidOf(line) ?? throw new ArgumentException(T($"Compte introuvable : {line}", $"Account not found: {line}"));
            if (!Sids.Contains(sid)) Sids.Add(sid);
        }
        if (Sids.Count == 0) throw new ArgumentException(T("Indiquez au moins une personne.", "Enter at least one person."));
        if (Settings.IsEmpty) throw new ArgumentException(T("Choisissez au moins un réglage qui change pour ces personnes.", "Choose at least one setting that changes for these people."));
        return true;
    }
}

/// <summary>Nouvel installateur : compte ou personne sans domaine, et empreinte lue de vive voix.</summary>
internal sealed class FleetInstallerDialog : SimpleDialog
{
    private readonly IdentityStore _store;
    private readonly PersonPicker _who;
    private readonly TextBox _fingerprint = new() { Width = 320, CharacterCasing = CharacterCasing.Upper };

    public FleetInstallerDialog(IdentityStore store) : base(T("Ajouter un installateur", "Add an installer"), T("Ajouter", "Add"))
    {
        _store = store;
        _who = new PersonPicker(store, domain: !PcIdentity.HasOffDomainIdentity, offDomain: PcIdentity.OffDomainAllowed);
        AddFull(new Label { Text = T("Personne :", "Person:"), AutoSize = true });
        AddFull(_who);
        AddRow(T("Empreinte lue :", "Fingerprint read:"), _fingerprint);
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0),
            Text = T("Demandez à la personne d'ouvrir « Mon empreinte » dans son agent et de vous lire, de vive voix, au moins les 32 premiers caractères (8 groupes). " +
                   "Un installateur peut faire installer un programme sur tous les postes : choisissez quelqu'un de confiance.",
                   "Ask the person to open \"My fingerprint\" in their agent and to read you, aloud, at least the first 32 characters (8 groups). " +
                   "An installer can have a program installed on every PC: choose someone you trust."),
        });
    }

    public FleetInstaller? Installer { get; private set; }

    protected override bool Accept()
    {
        var sid = _who.ResolveSid() ?? throw new ArgumentException(_who.TypedText.Length == 0 ? T("Choisissez une personne dans la liste.", "Choose a person from the list.") : T("Compte introuvable dans le domaine.", "Account not found in the domain."));
        Installer = FleetRules.InstallerFromStore(_store, sid, People.Name(sid), _fingerprint.Text);
        return true;
    }
}

/// <summary>Parc cible d'un rattachement : emplacement et empreinte donnée par un de ses installateurs.</summary>
internal sealed class FleetMergeDialog : SimpleDialog
{
    private readonly TextBox _path = new() { Width = 360 };
    private readonly TextBox _fingerprint = new() { Width = 360, CharacterCasing = CharacterCasing.Upper };

    public FleetMergeDialog(string path) : base(T("Rattacher ce parc à un autre", "Merge this fleet into another"), T("Rattacher", "Merge"))
    {
        _path.Text = path;
        AddRow(T("Parc à rejoindre :", "Fleet to join:"), _path, Browse(_path, T("Dossier du partage de l'autre parc (qui contient .algosafe-parc)", "The other fleet's share folder (containing .algosafe-parc)"), FleetDirectory.DefaultName));
        AddRow(T("Son empreinte :", "Its fingerprint:"), _fingerprint);
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = T("Demandez l'empreinte à un installateur de l'autre parc (« Gérer le parc… ») et recopiez-en au moins 16 caractères. " +
                   "Ne vous fiez pas seulement au parc trouvé sur le partage : quelqu'un aurait pu le déposer.",
                   "Ask an installer of the other fleet for its fingerprint (\"Manage the fleet…\") and copy at least 16 characters of it. " +
                   "Do not rely only on the fleet found on the share: someone could have put it there."),
        });
    }

    public string TargetPath => _path.Text.Trim();
    public string Fingerprint => _fingerprint.Text;
    public FleetDirectory? Target { get; private set; }

    protected override bool Accept()
    {
        Target = FleetDirectory.Load(TargetPath);
        var expected = Fingerprint.Replace(" ", "").ToUpperInvariant();
        if (expected.Length < 16) throw new ArgumentException(T("Recopiez au moins 16 caractères de l'empreinte.", "Copy at least 16 characters of the fingerprint."));
        if (!Target.Fingerprint.StartsWith(expected, StringComparison.Ordinal)) throw new InvalidDataException(T("Ce parc ne correspond pas à l'empreinte donnée.", "This fleet does not match the given fingerprint."));
        return true;
    }
}

/// <summary>Empreinte des réglages du parc, à donner pour chaque installation.</summary>
internal sealed class FleetFingerprintDialog : Form
{
    public static string Format(string hex) => string.Join(" ", Enumerable.Range(0, hex.Length / 4).Select(i => hex.Substring(i * 4, 4)));

    public FleetFingerprintDialog(FleetDirectory fleet)
    {
        Text = T("Algosafe — réglages du parc créés", "Algosafe — fleet settings created");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = AppIcons.Main;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0),
            Text = T($"Vous êtes installateur du parc ({fleet.Path}).\n\nPour qu'un poste suive ces réglages et installe les versions que vous validez, " +
                   "saisissez cette empreinte à son installation (assistant, ou algosafe-agent installer --parc-empreinte), ou dans « Réglages… » " +
                   "pour un poste déjà installé. Gardez-la : elle est aussi affichée dans « Gérer le parc… ».",
                   $"You are the installer of the fleet ({fleet.Path}).\n\nFor a PC to follow these settings and install the versions you approve, " +
                   "enter this fingerprint when installing it (wizard, or algosafe-agent installer --parc-empreinte), or in \"Settings…\" " +
                   "for a PC already installed. Keep it: it is also shown in \"Manage the fleet…\"."),
        });
        layout.Controls.Add(new TextBox { ReadOnly = true, Width = 520, Text = Format(fleet.Fingerprint) });
        var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
        layout.Controls.Add(ok);
        AcceptButton = ok;
        Controls.Add(layout);
    }
}

/// <summary>Code de certification d'une personne déjà choisie : celui que son agent a affiché (32 caractères au moins).</summary>
internal sealed class CertifyCodeDialog : Form
{
    private readonly TextBox _code = new() { Width = 320, CharacterCasing = CharacterCasing.Upper };

    public CertifyCodeDialog(string person)
    {
        Text = T("Certifier une identité", "Certify an identity");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = AppIcons.Main;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        var ok = new Button { Text = T("Certifier", "Certify"), AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = T("Annuler", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(480, 0),
            Text = T($"Code de certification de {person}, tel que vous l'avez vu sur son poste (fin d'installation ou « Mon empreinte… ») ou qu'elle vous le lit de vive voix, au moins les 32 premiers caractères (8 groupes). Jamais par courriel.",
                     $"Certification code of {person}, as you saw it on their PC (end of setup or \"My fingerprint…\") or as they read it to you aloud, at least the first 32 characters (8 groups). Never by email."),
        });
        layout.Controls.Add(_code);
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([cancel, ok]);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    public string Code => _code.Text;
}
