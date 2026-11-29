using System.Security.Principal;
using Algosafe.Core.Keys;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Fenêtre « Partager » d'un dossier : membres, rôles, ajout avec vérification de l'empreinte lue de vive voix,
/// retrait (nouvelle version de clé) et transmission de la propriété. Seuls les administrateurs modifient.
/// </summary>
internal sealed class ShareForm : Form
{
    private readonly FolderAccess _access;
    private readonly string _mySid;
    private readonly Action _changed;
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, Dock = DockStyle.Fill, HideSelection = false };
    private readonly Label _header = new() { Dock = DockStyle.Top, Height = 48, Padding = new Padding(8) };
    private readonly Button _add = new() { Text = T("Ajouter…", "Add…"), AutoSize = true };
    private readonly Button _role = new() { Text = T("Changer le rôle…", "Change role…"), AutoSize = true };
    private readonly Button _remove = new() { Text = T("Retirer", "Remove"), AutoSize = true };
    private readonly Button _expiry = new() { Text = T("Date de fin…", "End date…"), AutoSize = true };
    private readonly Button _transfer = new() { Text = T("Transmettre la propriété…", "Transfer ownership…"), AutoSize = true };
    private FolderKeyRecord? _current;

    public ShareForm(string folderName, FolderAccess access, string mySid, Action changed)
    {
        _access = access;
        _mySid = mySid;
        _changed = changed;
        Text = T($"Partager « {folderName} » — Algosafe", $"Share \"{folderName}\" — Algosafe");
        Width = 840; Height = 460;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = AppIcons.Main;
        _list.Columns.Add(T("Personne", "Person"), 260);
        _list.Columns.Add(T("Rôle", "Role"), 140);
        _list.Columns.Add(T("Empreinte de sa clé", "Key fingerprint"), 280);
        _list.Columns.Add(T("Jusqu'au", "Until"), 110);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(6), FlowDirection = FlowDirection.LeftToRight };
        var close = new Button { Text = T("Fermer", "Close"), AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.AddRange([_add, _role, _expiry, _remove, _transfer, close]);
        Controls.Add(_list);
        Controls.Add(buttons);
        Controls.Add(_header);
        CancelButton = close;
        _add.Click += (_, _) => Guarded(AddMember);
        _role.Click += (_, _) => Guarded(ChangeRole);
        _remove.Click += (_, _) => Guarded(RemoveMember);
        _expiry.Click += (_, _) => Guarded(ChangeExpiry);
        _transfer.Click += (_, _) => Guarded(Transfer);
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        Load += (_, _) => Guarded(Reload);
    }

    private MemberEntry? Selected => _list.SelectedItems.Count == 1 ? (MemberEntry)_list.SelectedItems[0].Tag! : null;
    private Role? MyRole => _current?.Member(_mySid)?.Role;

    private void Reload()
    {
        _current = _access.Current;
        _list.Items.Clear();
        foreach (var m in _current.Members.OrderBy(m => m.Role).ThenBy(m => NameOf(m.Sid), StringComparer.CurrentCultureIgnoreCase))
        {
            var item = new ListViewItem([NameOf(m.Sid) + (m.Sid == _mySid ? T(" (vous)", " (you)") : ""), Capitalize(m.Role.ToDisplay()), FolderAccess.Fingerprint(m.SigningPublicKey),
                m.Expires is { } end ? end.LocalDateTime.ToString("dd/MM/yyyy") : ""]) { Tag = m };
            _list.Items.Add(item);
        }
        var recovery = string.Join(", ", _current.Recovery.Select(r => r.Label));
        _header.Text = (MyRole is { } r ? T($"Votre rôle : {r.ToDisplay()}.", $"Your role: {r.ToDisplay()}.") : T("Vous n'êtes plus membre de ce dossier.", "You are no longer a member of this folder."))
            + (_current.Service is null ? T(" Dossier personnel.", " Personal folder.") : T($" Service : {_current.Service}.", $" Service: {_current.Service}."))
            + T($"\nRécupération possible par : {recovery}.", $"\nCan be recovered by: {recovery}.");
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool admin = MyRole?.IsAdmin() == true;
        var s = Selected;
        _add.Enabled = admin;
        _role.Enabled = admin && s is not null && s.Role != Role.Owner;
        _remove.Enabled = admin && s is not null && s.Role != Role.Owner;
        _expiry.Enabled = admin && s is not null && !s.Role.IsAdmin();
        _transfer.Enabled = MyRole == Role.Owner && s is not null && s.Sid != _mySid;
    }

    private void AddMember()
    {
        using var dlg = new AddMemberDialog(_access);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _access.Add(dlg.Sid!, dlg.Role, dlg.SpokenFingerprint, dlg.Expires);
        Done(T($"{NameOf(dlg.Sid!)} a été ajouté(e) comme {dlg.Role.ToDisplay()}", $"{NameOf(dlg.Sid!)} was added as {dlg.Role.ToDisplay()}")
            + (dlg.Expires is { } end ? T($", jusqu'au {end.LocalDateTime:dd/MM/yyyy} (accès retiré automatiquement ensuite).", $", until {end.LocalDateTime:dd/MM/yyyy} (access removed automatically afterwards).") : "."));
    }

    private void ChangeExpiry()
    {
        var m = Selected!;
        using var dlg = new ExpiryDialog(NameOf(m.Sid), m.Expires);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _access.SetExpiry(m.Sid, dlg.Expires);
        Done(dlg.Expires is { } end ? T($"Accès de {NameOf(m.Sid)} jusqu'au {end.LocalDateTime:dd/MM/yyyy}.", $"Access of {NameOf(m.Sid)} until {end.LocalDateTime:dd/MM/yyyy}.") : T($"Accès de {NameOf(m.Sid)} sans date de fin.", $"Access of {NameOf(m.Sid)} with no end date."));
    }

    /// <summary>Fin d'accès : le jour choisi à 23:59, heure locale.</summary>
    internal static DateTimeOffset EndOfDay(DateTime day) => new(DateTime.SpecifyKind(day.Date.AddDays(1).AddMinutes(-1), DateTimeKind.Local));

    private void ChangeRole()
    {
        var m = Selected!;
        using var dlg = new RoleDialog(NameOf(m.Sid), m.Role);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Role == m.Role) return;
        _access.SetRole(m.Sid, dlg.Role);
        Done(T($"{NameOf(m.Sid)} est maintenant {dlg.Role.ToDisplay()}.", $"{NameOf(m.Sid)} is now {dlg.Role.ToDisplay()}."));
    }

    private void RemoveMember()
    {
        var m = Selected!;
        if (MessageBox.Show(this,
                T($"Retirer {NameOf(m.Sid)} du dossier ?\n\nUne nouvelle clé sera créée : la personne ne pourra pas lire les fichiers écrits ou modifiés ensuite. " +
                "Les fichiers existants sont ensuite rechiffrés par votre agent, peu à peu.",
                $"Remove {NameOf(m.Sid)} from the folder?\n\nA new key will be created: the person will not be able to read files written or modified afterwards. " +
                "Existing files are then re-encrypted by your agent, little by little."),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _access.Remove(m.Sid);
        Done(T($"{NameOf(m.Sid)} a été retiré(e) du dossier.", $"{NameOf(m.Sid)} was removed from the folder."));
    }

    private void Transfer()
    {
        var m = Selected!;
        if (MessageBox.Show(this,
                T($"Transmettre la propriété du dossier à {NameOf(m.Sid)} ?\n\nVous deviendrez co-administrateur ; seul le nouveau propriétaire pourra vous la rendre.", $"Transfer ownership of the folder to {NameOf(m.Sid)}?\n\nYou will become co-administrator; only the new owner can give it back to you."),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        _access.TransferOwnership(m.Sid);
        Done(T($"{NameOf(m.Sid)} est maintenant propriétaire du dossier.", $"{NameOf(m.Sid)} is now the owner of the folder."));
    }

    private void Done(string message)
    {
        Reload();
        _changed();
        MessageBox.Show(this, message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void Guarded(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                       or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            Program.Log($"[Partager] {ex}");
            MessageBox.Show(this, ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            try { Reload(); } catch (Exception) { }
        }
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0]) + s[1..];

    /// <summary>Nom affiché d'un membre (compte du domaine ou personne sans domaine).</summary>
    internal static string NameOf(string sid) => People.Name(sid);

    /// <summary>SID d'un compte saisi (« nom » ou « DOMAINE\nom ») ; null s'il est inconnu.</summary>
    internal static string? SidOf(string account)
    {
        account = account.Trim();
        if (account.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)) return account;
        try
        {
            var nt = account.Contains('\\') ? new NTAccount(account) : new NTAccount(Environment.UserDomainName, account);
            return nt.Translate(typeof(SecurityIdentifier)).Value;
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException) { return null; }
    }
}

/// <summary>Ajout d'un membre : compte, empreinte lue par la personne (jamais affichée ici), rôle.</summary>
internal sealed class AddMemberDialog : Form
{
    private readonly FolderAccess _access;
    private readonly RadioButton _domainKind = new() { Text = T("Compte du domaine (nom ou DOMAINE\\nom) :", "Domain account (name or DOMAIN\\name):"), AutoSize = true, Anchor = AnchorStyles.Left, Checked = true };
    private readonly TextBox _account = new() { Width = 300 };
    private readonly RadioButton _offDomainKind = new() { Text = T("Personne sans domaine (annuaire) :", "Person without a domain (directory):"), AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly ComboBox _person = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    private readonly List<IdentityRecord> _people;
    private readonly TextBox _fingerprint = new() { Width = 300, CharacterCasing = CharacterCasing.Upper };
    private readonly ComboBox _role = RoleDialog.RoleBox(Role.Reader);
    private readonly CheckBox _temporary = new() { Text = T("Accès temporaire, jusqu'au :", "Temporary access, until:"), AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly DateTimePicker _until = new() { Format = DateTimePickerFormat.Short, Enabled = false, MinDate = DateTime.Today, Value = DateTime.Today.AddMonths(1) };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(460, 0) };

    public AddMemberDialog(FolderAccess access)
    {
        _access = access;
        Text = T("Ajouter une personne", "Add a person");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = AppIcons.Main;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        var ok = new Button { Text = T("Ajouter", "Add"), AutoSize = true };
        var cancel = new Button { Text = T("Annuler", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var layout = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        _people = access.OffDomainCandidates().ToList();
        People.Learn(_people);
        foreach (var p in _people) _person.Items.Add($"{p.Name} ({p.Sid[..10]}…)");
        if (_people.Count > 0) _person.SelectedIndex = 0;
        // Sur un poste hors domaine, seules les personnes sans domaine peuvent être ajoutées.
        bool domain = !PcIdentity.HasOffDomainIdentity;
        _domainKind.Enabled = _account.Enabled = domain;
        _offDomainKind.Checked = !domain;
        bool offDomainAllowed = PcIdentity.OffDomainAllowed;
        _offDomainKind.Enabled = offDomainAllowed && _people.Count > 0;
        _offDomainKind.Visible = _person.Visible = offDomainAllowed;
        _person.Enabled = !domain && _people.Count > 0;
        _domainKind.CheckedChanged += (_, _) => { _account.Enabled = _domainKind.Checked; _person.Enabled = !_domainKind.Checked; };
        var top = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        top.Controls.Add(_domainKind, 0, 0);
        top.Controls.Add(_account, 1, 0);
        top.Controls.Add(_offDomainKind, 0, 1);
        top.Controls.Add(_person, 1, 1);
        layout.Controls.Add(top, 0, 0);
        layout.SetColumnSpan(top, 2);
        layout.Controls.Add(new Label { Text = T("Empreinte lue par la personne :", "Fingerprint read by the person:"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        layout.Controls.Add(_fingerprint, 1, 1);
        layout.Controls.Add(new Label { Text = T("Rôle :", "Role:"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        layout.Controls.Add(_role, 1, 2);
        layout.Controls.Add(_temporary, 0, 3);
        layout.Controls.Add(_until, 1, 3);
        _temporary.CheckedChanged += (_, _) => _until.Enabled = _temporary.Checked;
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(460, 0),
            Text = T("Demandez à la personne d'ouvrir le menu de l'icône Algosafe > « Mon empreinte » et de vous lire, de vive voix " +
                   "ou en face à face, au moins les 8 premiers caractères. Ne la recopiez pas d'un courriel.",
                   "Ask the person to open the Algosafe icon menu > \"My fingerprint\" and to read you, aloud " +
                   "or face to face, at least the first 8 characters. Do not copy it from an email.") +
                   (_people.Count == 0 ? "" : T("\nUne personne sans domaine apparaît ici dès qu'elle a ouvert un dossier de ce partage, ou qu'elle a publié sa fiche dans l'annuaire.",
                   "\nA person without a domain appears here once they have opened a folder on this share, or published their record in the directory.")),
        }, 0, 4);
        layout.SetColumnSpan(layout.GetControlFromPosition(0, 4)!, 2);
        layout.Controls.Add(_status, 0, 5);
        layout.SetColumnSpan(_status, 2);
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([cancel, ok]);
        layout.Controls.Add(buttons, 0, 6);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
        ok.Click += (_, _) => Validate();
    }

    public string? Sid { get; private set; }
    public Role Role => RoleDialog.RoleOf(_role);
    public string SpokenFingerprint => _fingerprint.Text;
    public DateTimeOffset? Expires => _temporary.Checked ? ShareForm.EndOfDay(_until.Value) : null;

    private new void Validate()
    {
        if (_offDomainKind.Checked)
        {
            if (_person.SelectedIndex < 0) { _status.Text = T("Choisissez une personne de l'annuaire.", "Choose a person from the directory."); return; }
            Sid = _people[_person.SelectedIndex].Sid;
        }
        else
        {
            Sid = ShareForm.SidOf(_account.Text);
            if (Sid is null) { _status.Text = T("Compte introuvable dans le domaine.", "Account not found in the domain."); return; }
        }
        if (_access.PublicKeyOf(Sid) is null) { _status.Text = T("Cette personne n'a pas encore de clé Algosafe : elle doit d'abord ouvrir « Mon empreinte » dans son agent.", "This person has no Algosafe key yet: they must first open \"My fingerprint\" in their agent."); return; }
        if (new string(_fingerprint.Text.Where(char.IsAsciiHexDigit).ToArray()).Length < 8) { _status.Text = T("Saisissez au moins 8 caractères de l'empreinte.", "Enter at least 8 characters of the fingerprint."); return; }
        if (_temporary.Checked && Role.IsAdmin()) { _status.Text = T("Un co-administrateur ne peut pas avoir d'accès temporaire.", "A co-administrator cannot have temporary access."); return; }
        DialogResult = DialogResult.OK;
    }
}

/// <summary>Date de fin d'accès d'un membre (ou aucune).</summary>
internal sealed class ExpiryDialog : Form
{
    private readonly CheckBox _temporary = new() { Text = T("Accès temporaire, jusqu'au :", "Temporary access, until:"), AutoSize = true };
    private readonly DateTimePicker _until = new() { Format = DateTimePickerFormat.Short, MinDate = DateTime.Today };

    public ExpiryDialog(string who, DateTimeOffset? current)
    {
        Text = T("Date de fin d'accès", "Access end date");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = AppIcons.Main;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        _temporary.Checked = current is not null;
        _until.Value = current is { } c && c.LocalDateTime.Date >= DateTime.Today ? c.LocalDateTime.Date : DateTime.Today.AddMonths(1);
        _until.Enabled = _temporary.Checked;
        _temporary.CheckedChanged += (_, _) => _until.Enabled = _temporary.Checked;
        var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = T("Annuler", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { Text = T($"Accès de {who} :", $"Access of {who}:"), AutoSize = true });
        layout.Controls.Add(_temporary);
        layout.Controls.Add(_until);
        layout.Controls.Add(new Label { Text = T("Le lendemain, l'agent d'un administrateur retire l'accès et rechiffre les fichiers.", "The next day, an administrator's agent removes the access and re-encrypts the files."), AutoSize = true, MaximumSize = new Size(360, 0) });
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange([ok, cancel]);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    public DateTimeOffset? Expires => _temporary.Checked ? ShareForm.EndOfDay(_until.Value) : null;
}

/// <summary>Choix d'un rôle (hors propriétaire, qui se transmet).</summary>
internal sealed class RoleDialog : Form
{
    private readonly ComboBox _role;

    public RoleDialog(string who, Role current)
    {
        Text = T("Changer le rôle", "Change role");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = AppIcons.Main;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        _role = RoleBox(current);
        var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = T("Annuler", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { Text = T($"Rôle de {who} :", $"Role of {who}:"), AutoSize = true });
        layout.Controls.Add(_role);
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange([ok, cancel]);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    public Role Role => RoleOf(_role);

    private static readonly Role[] Choices = [Role.Reader, Role.Writer, Role.CoAdmin];

    internal static ComboBox RoleBox(Role selected)
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        foreach (var r in Choices) box.Items.Add(r.ToDisplay());
        box.SelectedIndex = Math.Max(0, Array.IndexOf(Choices, selected));
        return box;
    }

    internal static Role RoleOf(ComboBox box) => Choices[Math.Max(0, box.SelectedIndex)];
}
