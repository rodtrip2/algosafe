using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;

namespace Algosafe.Agent;

/// <summary>
/// « Gérer le parc… » (installateurs seulement) : réglages imposés à tous les agents, exceptions par personne,
/// installateurs. Chaque modification est une nouvelle version signée de la clé de l'installateur.
/// </summary>
internal sealed class FleetForm : Form
{
    private readonly FleetDirectory _fleet;
    private readonly IdentityStore _store;
    private readonly SettingsEditor _settings = new(forException: false);
    private readonly ListBox _exceptions = new() { Width = 520, Height = 110 };
    private readonly ListBox _installers = new() { Width = 520, Height = 80 };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(560, 0) };
    private readonly Label _version = new() { AutoSize = true };

    public FleetForm(FleetDirectory fleet, IdentityStore store)
    {
        _fleet = fleet;
        _store = store;
        People.Learn(store);
        Text = "Algosafe — gérer le parc";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        Icon = SystemIcons.Shield;

        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        layout.Controls.Add(_version);
        var fp = new TextBox { ReadOnly = true, Width = 520, Text = FleetFingerprintDialog.Format(fleet.Fingerprint) };
        layout.Controls.Add(new Label { AutoSize = true, Text = "Empreinte à saisir sur chaque poste (installation, « Réglages… » ou --parc-empreinte) :" });
        layout.Controls.Add(fp);

        layout.Controls.Add(Title("Réglages pour tout le parc (« Libre » : chaque personne choisit)"));
        layout.Controls.Add(_settings);
        var save = new Button { Text = "Enregistrer les réglages du parc", AutoSize = true };
        save.Click += (_, _) => Sign("Réglages enregistrés.", (r, k, sid) => FleetRules.SetSettings(r, _settings.Value, k, sid));
        layout.Controls.Add(save);

        layout.Controls.Add(Title("Exceptions par personne (remplacent les réglages du parc pour ces personnes)"));
        layout.Controls.Add(_exceptions);
        layout.Controls.Add(Buttons(("Ajouter…", () => EditException(null)), ("Modifier…", () => EditException(SelectedException)), ("Retirer", RemoveException)));

        layout.Controls.Add(Title("Installateurs (règlent le parc et valident les mises à jour ; aucun accès aux dossiers)"));
        layout.Controls.Add(_installers);
        layout.Controls.Add(Buttons(("Ajouter…", AddInstaller), ("Retirer", RemoveInstaller)));

        layout.Controls.Add(_status);
        var close = new Button { Text = "Fermer", AutoSize = true, DialogResult = DialogResult.Cancel };
        layout.Controls.Add(close);
        CancelButton = close;
        Controls.Add(layout);
        Show(fleet.Current);
    }

    private static Label Title(string text) => new() { AutoSize = true, Text = text, Font = new Font(SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont, FontStyle.Bold), Margin = new Padding(0, 12, 0, 4) };

    private static FlowLayoutPanel Buttons(params (string Text, Action Click)[] buttons)
    {
        var panel = new FlowLayoutPanel { AutoSize = true };
        foreach (var (text, click) in buttons)
        {
            var b = new Button { Text = text, AutoSize = true };
            b.Click += (_, _) => click();
            panel.Controls.Add(b);
        }
        return panel;
    }

    private void Show(FleetRecord r)
    {
        _version.Text = $"Version {r.Sequence} — {r.Change} ({r.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm}, {People.Name(r.SignerSid)})";
        _settings.Value = r.Settings;
        _exceptions.Items.Clear();
        foreach (var e in r.Exceptions) _exceptions.Items.Add($"{e.Label} ({e.Sids.Count} pers.) : {e.Settings.Describe()}");
        _installers.Items.Clear();
        foreach (var i in r.Installers) _installers.Items.Add($"{People.Name(i.Sid)} — empreinte {Convert.ToHexString(SigningPublicKey.FingerprintOf(i.SigningKey))[..16]}…");
    }

    private FleetException? SelectedException =>
        _exceptions.SelectedIndex >= 0 ? _fleet.Current.Exceptions[_exceptions.SelectedIndex] : null;

    /// <summary>Signe une nouvelle version avec la clé de l'installateur et l'ajoute sur le partage.</summary>
    private void Sign(string done, Func<FleetRecord, SigningKey, string, FleetRecord> change)
    {
        _status.ForeColor = SystemColors.ControlText;
        try
        {
            var protector = PcIdentity.For(_store);
            using var key = _store.OpenOwn(protector);
            var next = change(_fleet.Current, key, protector.CurrentUserSid);
            _fleet.Append(next);
            Program.Log($"[Parc] Version {next.Sequence} : {next.Change}");
            Show(next);
            _status.Text = done + " Les agents l'appliqueront dans l'heure.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                       or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            Program.Log("[Parc] " + ex);
            _status.ForeColor = Color.DarkRed;
            _status.Text = ex.Message;
            Show(_fleet.Current);
        }
    }

    private void EditException(FleetException? current)
    {
        using var dlg = new FleetExceptionDialog(_store, current);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (current is not null && !string.Equals(current.Label, dlg.ExceptionName, StringComparison.OrdinalIgnoreCase))
            Sign("Exception renommée.", (r, k, sid) => FleetRules.SetException(r, current.Label, [], FleetSettings.None, k, sid));
        Sign($"Exception « {dlg.ExceptionName} » enregistrée.", (r, k, sid) => FleetRules.SetException(r, dlg.ExceptionName, dlg.Sids, dlg.Settings, k, sid));
    }

    private void RemoveException()
    {
        if (SelectedException is not { } e) return;
        if (MessageBox.Show(this, $"Retirer l'exception « {e.Label} » ?", "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Sign("Exception retirée.", (r, k, sid) => FleetRules.SetException(r, e.Label, [], FleetSettings.None, k, sid));
    }

    private void AddInstaller()
    {
        using var dlg = new FleetInstallerDialog(_store);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        Sign($"{dlg.Installer!.Name} est installateur.", (r, k, sid) => FleetRules.AddInstaller(r, dlg.Installer!, k, sid));
    }

    private void RemoveInstaller()
    {
        if (_installers.SelectedIndex < 0) return;
        var who = _fleet.Current.Installers[_installers.SelectedIndex];
        if (MessageBox.Show(this, $"Retirer {People.Name(who.Sid)} des installateurs ?", "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Sign("Installateur retiré.", (r, k, sid) => FleetRules.RemoveInstaller(r, who.Sid, k, sid));
    }
}

/// <summary>Les cinq réglages, chacun « Libre » ou imposé.</summary>
internal sealed class SettingsEditor : TableLayoutPanel
{
    private readonly ComboBox _offDomain, _offline, _days, _paranoid, _update;

    public SettingsEditor(bool forException)
    {
        ColumnCount = 2; AutoSize = true;
        var free = forException ? "Comme le parc" : "Libre";
        _offDomain = Box(free, "Autorisées", "Interdites");
        _offline = Box(free, "Autorisé", "Interdit");
        _days = Box(free, "7 jours", "14 jours", "30 jours");
        _paranoid = Box(free, "Imposé", "Interdit");
        _update = Box(free, "Oui", "Non");
        Row("Personnes sans domaine :", _offDomain);
        Row("Disponible hors ligne :", _offline);
        Row("Durée hors ligne maximale :", _days);
        Row("Mode parano :", _paranoid);
        Row("Mises à jour automatiques :", _update);
    }

    private static ComboBox Box(string free, params string[] choices)
    {
        var b = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        b.Items.Add(free);
        b.Items.AddRange(choices);
        b.SelectedIndex = 0;
        return b;
    }

    private void Row(string label, Control c)
    {
        Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left });
        Controls.Add(c);
    }

    private static bool? Bool(ComboBox b) => b.SelectedIndex switch { 1 => true, 2 => false, _ => null };
    private static int Index(bool? v) => v switch { true => 1, false => 2, null => 0 };

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public FleetSettings Value
    {
        get => new(Bool(_offDomain), Bool(_offline), _days.SelectedIndex switch { 1 => 7, 2 => 14, 3 => 30, _ => null },
                   Bool(_paranoid), Bool(_update));
        set
        {
            _offDomain.SelectedIndex = Index(value.OffDomain);
            _offline.SelectedIndex = Index(value.OfflineAllowed);
            _days.SelectedIndex = value.MaxOfflineDays switch { 7 => 1, 14 => 2, 30 => 3, _ => 0 };
            _paranoid.SelectedIndex = Index(value.Paranoid);
            _update.SelectedIndex = Index(value.AutoUpdate);
        }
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

    public FleetExceptionDialog(IdentityStore store, FleetException? current) : base("Exception aux réglages du parc", "Enregistrer")
    {
        _known = SafeList(store);
        foreach (var p in _known) _offDomainPeople.Items.Add($"{p.Name} ({p.Sid[..10]}…)");
        AddRow("Nom :", _label);
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Text = "Personnes, une par ligne : compte du domaine (DOMAINE\\nom) ou identifiant K-… d'une personne sans domaine." });
        AddRow("Personnes :", _people);
        var add = new Button { Text = "Ajouter", AutoSize = true, Enabled = _known.Count > 0 };
        add.Click += (_, _) =>
        {
            if (_offDomainPeople.SelectedIndex < 0) return;
            var p = _known[_offDomainPeople.SelectedIndex];
            _people.AppendText((_people.Text.Length == 0 || _people.Text.EndsWith('\n') ? "" : Environment.NewLine) + $"{p.Sid}  # {p.Name}" + Environment.NewLine);
        };
        AddRow("Sans domaine :", _offDomainPeople, add);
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
        if (ExceptionName.Length == 0) throw new ArgumentException("Donnez un nom à l'exception (par exemple « Équipe de nuit »).");
        Sids.Clear();
        foreach (var raw in _people.Lines)
        {
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) continue;
            var sid = OffDomainIdentity.IsKeyId(line) ? line : ShareForm.SidOf(line) ?? throw new ArgumentException($"Compte introuvable : {line}");
            if (!Sids.Contains(sid)) Sids.Add(sid);
        }
        if (Sids.Count == 0) throw new ArgumentException("Indiquez au moins une personne.");
        if (Settings.IsEmpty) throw new ArgumentException("Choisissez au moins un réglage qui change pour ces personnes.");
        return true;
    }
}

/// <summary>Nouvel installateur : compte ou personne sans domaine, et empreinte lue de vive voix.</summary>
internal sealed class FleetInstallerDialog : SimpleDialog
{
    private readonly IdentityStore _store;
    private readonly TextBox _who = new() { Width = 320 };
    private readonly TextBox _fingerprint = new() { Width = 320, CharacterCasing = CharacterCasing.Upper };

    public FleetInstallerDialog(IdentityStore store) : base("Ajouter un installateur", "Ajouter")
    {
        _store = store;
        AddRow("Compte ou identifiant K- :", _who);
        AddRow("Empreinte lue :", _fingerprint);
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0),
            Text = "Demandez à la personne d'ouvrir « Mon empreinte » dans son agent et de vous lire, de vive voix, au moins les 8 premiers caractères. " +
                   "Un installateur peut faire installer un programme sur tous les postes : choisissez quelqu'un de confiance.",
        });
    }

    public FleetInstaller? Installer { get; private set; }

    protected override bool Accept()
    {
        var who = _who.Text.Trim();
        var sid = OffDomainIdentity.IsKeyId(who) ? who : ShareForm.SidOf(who) ?? throw new ArgumentException("Compte introuvable dans le domaine.");
        Installer = FleetRules.InstallerFromStore(_store, sid, People.Name(sid), _fingerprint.Text);
        return true;
    }
}

/// <summary>Empreinte des réglages du parc, à donner pour chaque installation.</summary>
internal sealed class FleetFingerprintDialog : Form
{
    public static string Format(string hex) => string.Join(" ", Enumerable.Range(0, hex.Length / 4).Select(i => hex.Substring(i * 4, 4)));

    public FleetFingerprintDialog(FleetDirectory fleet)
    {
        Text = "Algosafe — réglages du parc créés";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0),
            Text = $"Vous êtes installateur du parc ({fleet.Path}).\n\nPour qu'un poste suive ces réglages et installe les versions que vous validez, " +
                   "saisissez cette empreinte à son installation (assistant, ou algosafe-agent installer --parc-empreinte), ou dans « Réglages… » " +
                   "pour un poste déjà installé. Gardez-la : elle est aussi affichée dans « Gérer le parc… ».",
        });
        layout.Controls.Add(new TextBox { ReadOnly = true, Width = 520, Text = Format(fleet.Fingerprint) });
        var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
        layout.Controls.Add(ok);
        AcceptButton = ok;
        Controls.Add(layout);
    }
}
