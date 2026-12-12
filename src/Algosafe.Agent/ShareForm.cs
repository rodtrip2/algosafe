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
    private readonly Label _header = new() { Dock = DockStyle.Top, AutoSize = false, Padding = new Padding(8, 8, 8, 6) };
    private readonly Button _add = new() { Text = T("Ajouter…", "Add…"), AutoSize = true };
    private readonly Button _role = new() { Text = T("Changer le rôle…", "Change role…"), AutoSize = true };
    private readonly Button _remove = new() { Text = T("Retirer", "Remove"), AutoSize = true };
    private readonly Button _expiry = new() { Text = T("Date de fin…", "End date…"), AutoSize = true };
    private readonly Button _transfer = new() { Text = T("Transmettre la propriété…", "Transfer ownership…"), AutoSize = true };
    private readonly Button _invite = new() { Text = T("Inviter par message…", "Invite by message…"), AutoSize = true };
    private readonly Button _import = new() { Text = T("Importer une réponse…", "Import an answer…"), AutoSize = true };
    private readonly Button _certify = new() { Text = T("Certifier une identité…", "Certify an identity…"), AutoSize = true, Visible = false };
    private readonly string _folderName;
    private readonly CertificationTrust _trust;
    private FolderKeyRecord? _current;

    public ShareForm(string folderName, FolderAccess access, string mySid, Action changed, CertificationTrust? trust = null)
    {
        _access = access;
        _trust = trust ?? CertificationTrust.None;
        _folderName = folderName;
        _mySid = mySid;
        _changed = changed;
        Text = T($"Partager « {folderName} » — Algosafe", $"Share \"{folderName}\" — Algosafe");
        // Taille voulue, ramenée à l'écran de travail (petits écrans, zoom à 125-150 %) : la fenêtre ne déborde jamais.
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(LogicalToDeviceUnits(840), area.Width - 16), Math.Min(LogicalToDeviceUnits(460), area.Height - 16));
        MinimumSize = new Size(Math.Min(LogicalToDeviceUnits(520), area.Width), Math.Min(LogicalToDeviceUnits(300), area.Height));
        StartPosition = FormStartPosition.CenterScreen;
        Icon = AppIcons.Main;
        _list.Columns.Add(T("Personne", "Person"), 260);
        _list.Columns.Add(T("Rôle", "Role"), 140);
        _list.Columns.Add(T("Empreinte de sa clé", "Key fingerprint"), 280);
        _list.Columns.Add(T("Jusqu'au", "Until"), 110);
        // Les boutons passent à la ligne si la fenêtre est étroite, au lieu d'être coupés.
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6), FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
        var close = new Button { Text = T("Fermer", "Close"), AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.AddRange([_add, _invite, _import, _role, _expiry, _remove, _transfer, _certify, close]);
        Controls.Add(_list);
        Controls.Add(buttons);
        Controls.Add(_header);
        CancelButton = close;
        _add.Click += (_, _) => Guarded(AddMember);
        _role.Click += (_, _) => Guarded(ChangeRole);
        _remove.Click += (_, _) => Guarded(RemoveMember);
        _expiry.Click += (_, _) => Guarded(ChangeExpiry);
        _transfer.Click += (_, _) => Guarded(Transfer);
        _invite.Click += (_, _) => Guarded(Invite);
        _import.Click += (_, _) => Guarded(ImportAnswer);
        _certify.Click += (_, _) => Guarded(Certify);
        // Installateurs et responsables : certifier une identité pour tout le parc (0.43.0).
        try { _certify.Visible = access.Identities.Find(mySid) is { } me && _trust.IsCertifier(mySid, me.PublicKey); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        _header.SizeChanged += (_, _) => FitHeader();
        _list.Resize += (_, _) => FitColumns();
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
        FitHeader();
        UpdateButtons();
    }

    /// <summary>Hauteur de l'en-tête d'après son texte, qui passe à la ligne selon la largeur de la fenêtre.</summary>
    private void FitHeader()
    {
        int width = Math.Max(50, _header.Width - _header.Padding.Horizontal);
        var text = TextRenderer.MeasureText(_header.Text.Length == 0 ? " " : _header.Text, _header.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak);
        int height = text.Height + _header.Padding.Vertical + 2;
        if (_header.Height != height) _header.Height = height;
    }

    /// <summary>Colonnes à la largeur de la liste : l'empreinte reste lisible, la colonne « Personne » prend le reste.</summary>
    private void FitColumns()
    {
        int w = _list.ClientSize.Width;
        if (w <= 0 || _list.Columns.Count < 4) return;
        int role = LogicalToDeviceUnits(120), until = LogicalToDeviceUnits(90);
        int fingerprint = Math.Min(LogicalToDeviceUnits(330), Math.Max(LogicalToDeviceUnits(160), (w - role - until) / 2));
        _list.Columns[1].Width = role;
        _list.Columns[2].Width = fingerprint;
        _list.Columns[3].Width = until;
        _list.Columns[0].Width = Math.Max(LogicalToDeviceUnits(120), w - role - fingerprint - until - 4);
    }

    private void UpdateButtons()
    {
        bool admin = MyRole?.IsAdmin() == true;
        var s = Selected;
        _add.Enabled = admin;
        // Invitation à distance d'une personne sans domaine (0.25.0), sauf si l'organisation n'autorise que son domaine.
        _invite.Visible = _import.Visible = _access.DomainRule is null;
        _invite.Enabled = _import.Enabled = admin;
        _role.Enabled = admin && s is not null && s.Role != Role.Owner;
        _remove.Enabled = admin && s is not null && s.Role != Role.Owner;
        _expiry.Enabled = admin && s is not null && !s.Role.IsAdmin();
        _transfer.Enabled = MyRole == Role.Owner && s is not null && s.Sid != _mySid;
    }

    private void AddMember()
    {
        var verified = VerifiedPeople.Default();
        using var dlg = new AddMemberDialog(_access, verified, _trust);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string? certified = null;
        if (dlg.AlreadyVerified) _access.AddKnown(dlg.Sid!, dlg.Role, verified, dlg.Expires);
        else if (dlg.Certified) _access.AddCertified(dlg.Sid!, dlg.Role, _trust, dlg.Expires);
        else
        {
            _access.Add(dlg.Sid!, dlg.Role, dlg.SpokenFingerprint, dlg.Expires);
            Remember(verified, dlg.Sid!);
            if (dlg.CertifyToo)
            {
                _access.Certify(dlg.Sid!, dlg.SpokenFingerprint, _trust, DateTimeOffset.UtcNow);
                certified = T(" Son identité est aussi certifiée pour tout le parc.", " Their identity is also certified for the whole fleet.");
            }
        }
        Done(T($"{NameOf(dlg.Sid!)} a été ajouté(e) comme {dlg.Role.ToDisplay()}", $"{NameOf(dlg.Sid!)} was added as {dlg.Role.ToDisplay()}")
            + (dlg.Expires is { } end ? T($", jusqu'au {end.LocalDateTime:dd/MM/yyyy} (accès retiré automatiquement ensuite).", $", until {end.LocalDateTime:dd/MM/yyyy} (access removed automatically afterwards).") : ".")
            + certified);
    }

    /// <summary>Certifier, pour tout le parc, l'identité d'une personne (membre du dossier ou non), après lecture de son empreinte.</summary>
    private void Certify()
    {
        using var dlg = new CertifyDialog(_access.Identities, sid => _access.CanCertify(sid, _trust), _access.DomainRule is null);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _access.Certify(dlg.Sid!, dlg.SpokenFingerprint, _trust, DateTimeOffset.UtcNow);
        Remember(VerifiedPeople.Default(), dlg.Sid!);
        MessageBox.Show(this, T($"L'identité de {NameOf(dlg.Sid!)} est certifiée : les membres du parc pourront lui partager des dossiers sans lui demander son empreinte.",
            $"{NameOf(dlg.Sid!)}'s identity is certified: fleet members can share folders with them without asking for their fingerprint."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>Retient la clé qui vient d'être vérifiée : le code ne sera plus redemandé pour cette personne sur ce poste.</summary>
    private void Remember(VerifiedPeople verified, string sid)
    {
        try { if (_access.PublicKeyOf(sid) is { } key) verified.Remember(sid, key); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    private void Invite()
    {
        using var dlg = new InviteDialog(_folderName, (person, role, location) =>
            _access.Invite(People.Name(_mySid), role, _folderName, location, DateTimeOffset.UtcNow));
        dlg.ShowDialog(this);
    }

    /// <summary>Réponse renvoyée par e-mail : vérifiée avec le code gardé sur ce poste, puis la personne est ajoutée.</summary>
    private void ImportAnswer()
    {
        using var open = new OpenFileDialog { Filter = T("Réponse Algosafe", "Algosafe answer") + $" (*{Algosafe.Core.Invitations.InvitationRules.ResponseExtension})|*{Algosafe.Core.Invitations.InvitationRules.ResponseExtension}|*.*|*.*" };
        if (open.ShowDialog(this) != DialogResult.OK) return;
        var response = AgentInvitations.ReadResponse(open.FileName);
        var pending = AgentInvitations.Store.Find(response.InvitationId, DateTimeOffset.UtcNow)
            ?? throw new InvalidOperationException(T("Aucune invitation en attente sur ce poste ne correspond à cette réponse (expirée, déjà utilisée, ou créée sur un autre poste).",
                "No invitation waiting on this PC matches this answer (expired, already used, or created on another PC)."));
        _access.AcceptInvitation(pending.Invitation, pending.Code, response, DateTimeOffset.UtcNow);
        Remember(VerifiedPeople.Default(), response.Identity.Sid);
        AgentInvitations.Store.Remove(pending.Invitation.Id);
        Done(T($"{response.Identity.Name} ({pending.Person}) a été ajouté(e) comme {pending.Invitation.Role.ToDisplay()}.",
               $"{response.Identity.Name} ({pending.Person}) was added as {pending.Invitation.Role.ToDisplay()}."));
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
        if (dlg.Role.IsAdmin()) RequirePerson(m.Sid);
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

    /// <summary>Un identifiant partagé du service ne désigne personne : il ne peut pas administrer un dossier (limite de l'agent).</summary>
    internal static void RequirePerson(string sid)
    {
        if (People.IsShared(sid))
            throw new InvalidOperationException(T($"{People.Name(sid)} est un identifiant partagé : il ne peut pas administrer le dossier. Choisissez lecteur ou rédacteur.",
                $"{People.Name(sid)} is a shared account: it cannot administer the folder. Choose reader or editor."));
    }

    private void Transfer()
    {
        var m = Selected!;
        RequirePerson(m.Sid);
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
                                       or ArgumentException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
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

/// <summary>Ajout d'un membre : personne choisie dans la liste (annuaire du partage, Active Directory), empreinte lue par la personne (jamais affichée ici), rôle.</summary>
internal sealed class AddMemberDialog : Form
{
    private readonly FolderAccess _access;
    private readonly VerifiedPeople _verified;
    private readonly CertificationTrust _trust;
    private readonly CheckBox _certifyToo = new() { Text = T("Certifier aussi son identité pour tout le parc", "Also certify their identity for the whole fleet"), AutoSize = true, Checked = true, Visible = false };
    private readonly PersonPicker _picker;
    private readonly Label _known = new() { AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Color.DarkGreen, Visible = false };
    private readonly TextBox _fingerprint = new() { Width = 300, CharacterCasing = CharacterCasing.Upper };
    private readonly ComboBox _role = RoleDialog.RoleBox(Role.Reader);
    private readonly CheckBox _temporary = new() { Text = T("Accès temporaire, jusqu'au :", "Temporary access, until:"), AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly DateTimePicker _until = new() { Format = DateTimePickerFormat.Short, Enabled = false, MinDate = DateTime.Today, Value = DateTime.Today.AddMonths(1) };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Color.DarkRed };

    public AddMemberDialog(FolderAccess access, VerifiedPeople verified, CertificationTrust? trust = null)
    {
        _access = access;
        _verified = verified;
        _trust = trust ?? CertificationTrust.None;
        Text = T("Ajouter une personne", "Add a person");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = AppIcons.Main;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        var current = access.Current;
        // Sur un poste hors domaine, seules les personnes sans domaine peuvent être ajoutées.
        _picker = new PersonPicker(access.Identities, sid => current.Member(sid) is not null,
            domain: !PcIdentity.HasOffDomainIdentity, offDomain: PcIdentity.OffDomainAllowed && access.DomainRule is null);
        _picker.SelectionChanged += () => { _status.Text = ""; ShowKnown(); };
        _picker.Chosen += () => { if (_fingerprint.Enabled) _fingerprint.Focus(); };
        var ok = new Button { Text = T("Ajouter", "Add"), AutoSize = true };
        var cancel = new Button { Text = T("Annuler", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var layout = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { Text = T("Personne :", "Person:"), AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 0, 0);
        layout.SetColumnSpan(layout.GetControlFromPosition(0, 0)!, 2);
        layout.Controls.Add(_picker, 0, 1);
        layout.SetColumnSpan(_picker, 2);
        layout.Controls.Add(new Label { Text = T("Empreinte lue par la personne :", "Fingerprint read by the person:"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        layout.Controls.Add(_fingerprint, 1, 2);
        layout.Controls.Add(new Label { Text = T("Rôle :", "Role:"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        layout.Controls.Add(_role, 1, 3);
        layout.Controls.Add(_temporary, 0, 4);
        layout.Controls.Add(_until, 1, 4);
        _temporary.CheckedChanged += (_, _) => _until.Enabled = _temporary.Checked;
        var help = new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0),
            Text = T("Demandez à la personne d'ouvrir le menu de l'icône Algosafe > « Mon empreinte » et de vous lire, de vive voix " +
                   "ou en face à face, au moins les 16 premiers caractères (4 groupes). Ne la recopiez pas d'un courriel.",
                   "Ask the person to open the Algosafe icon menu > \"My fingerprint\" and to read you, aloud " +
                   "or face to face, at least the first 16 characters (4 groups). Do not copy it from an email."),
        };
        layout.Controls.Add(help, 0, 5);
        layout.SetColumnSpan(help, 2);
        layout.Controls.Add(_known, 0, 6);
        layout.SetColumnSpan(_known, 2);
        layout.Controls.Add(_certifyToo, 0, 7);
        layout.SetColumnSpan(_certifyToo, 2);
        layout.Controls.Add(_status, 0, 8);
        layout.SetColumnSpan(_status, 2);
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([cancel, ok]);
        layout.Controls.Add(buttons, 0, 9);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
        ok.Click += (_, _) => Validate();
    }

    public string? Sid { get; private set; }
    public Role Role => RoleDialog.RoleOf(_role);
    public string SpokenFingerprint => _fingerprint.Text;

    /// <summary>La clé de la personne choisie est celle déjà vérifiée par ce compte : pas de code à redemander.</summary>
    public bool AlreadyVerified { get; private set; }

    /// <summary>La clé de la personne choisie est certifiée dans le parc (installateur ou responsable) : pas de code.</summary>
    public bool Certified { get; private set; }

    /// <summary>Après l'ajout avec code, certifier aussi l'identité pour tout le parc (installateurs et responsables).</summary>
    public bool CertifyToo => _certifyToo.Visible && _certifyToo.Checked;

    private bool IsKnown(string? sid)
    {
        if (sid is null) return false;
        try { return _verified.IsVerified(sid, _access.PublicKeyOf(sid)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or System.Security.Cryptography.CryptographicException) { return false; }
    }

    private (IdentityCertificate Certificate, string Role)? CertificateOf(string? sid)
    {
        if (sid is null) return null;
        try { return _access.CertificateOf(sid, _trust); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or System.Security.Cryptography.CryptographicException) { return null; }
    }

    private bool CanCertify(string? sid)
    {
        if (sid is null) return false;
        try { return _access.CanCertify(sid, _trust); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>
    /// Personne choisie dans la liste dont l'empreinte a déjà été vérifiée par ce compte, ou dont l'identité est certifiée
    /// dans le parc : le champ du code est inutile. Sinon, un installateur ou responsable peut certifier en même temps.
    /// </summary>
    private void ShowKnown()
    {
        var sid = _picker.Selected?.Sid;
        bool known = IsKnown(sid);
        var cert = known ? null : CertificateOf(sid);
        bool noCode = known || cert is not null;
        _fingerprint.Enabled = !noCode;
        if (noCode) _fingerprint.Text = "";
        _known.Visible = noCode;
        _known.Text = known
            ? T("Vous avez déjà vérifié l'empreinte de cette personne et sa clé n'a pas changé : inutile de la redemander.",
                "You have already checked this person's fingerprint and their key has not changed: no need to ask again.")
            : cert is { } c
                ? T($"Identité certifiée par {People.Name(c.Certificate.CertifierSid)} ({c.Role}) le {c.Certificate.Timestamp.LocalDateTime:dd/MM/yyyy} : inutile de demander son empreinte.",
                    $"Identity certified by {People.Name(c.Certificate.CertifierSid)} ({c.Role}) on {c.Certificate.Timestamp.LocalDateTime:dd/MM/yyyy}: no need to ask for their fingerprint.")
                : "";
        _certifyToo.Visible = !noCode && CanCertify(sid);
    }
    public DateTimeOffset? Expires => _temporary.Checked ? ShareForm.EndOfDay(_until.Value) : null;

    private new void Validate()
    {
        Sid = _picker.ResolveSid();
        if (Sid is null)
        {
            _status.Text = _picker.TypedText.Length == 0 ? T("Choisissez une personne dans la liste.", "Choose a person from the list.") : T("Compte introuvable dans le domaine.", "Account not found in the domain.");
            return;
        }
        if (_access.Current.Member(Sid) is not null) { _status.Text = T("Cette personne est déjà membre du dossier.", "This person is already a member of the folder."); return; }
        if (_access.PublicKeyOf(Sid) is null) { _status.Text = T("Cette personne n'a pas encore de clé Algosafe : elle doit d'abord installer Algosafe et ouvrir « Mon empreinte ».", "This person has no Algosafe key yet: they must first install Algosafe and open \"My fingerprint\"."); return; }
        AlreadyVerified = IsKnown(Sid);
        Certified = !AlreadyVerified && CertificateOf(Sid) is not null;
        if (!AlreadyVerified && !Certified && new string(_fingerprint.Text.Where(char.IsAsciiHexDigit).ToArray()).Length < FolderAccess.MinSpokenLength) { _status.Text = T("Saisissez au moins 16 caractères de l'empreinte (4 groupes).", "Enter at least 16 characters of the fingerprint (4 groups)."); return; }
        if (_temporary.Checked && Role.IsAdmin()) { _status.Text = T("Un co-administrateur ne peut pas avoir d'accès temporaire.", "A co-administrator cannot have temporary access."); return; }
        if (People.IsShared(Sid))
        {
            if (Role.IsAdmin()) { _status.Text = T("C'est un identifiant partagé du service : il ne peut pas administrer le dossier. Choisissez lecteur ou rédacteur.", "This is a shared account of the department: it cannot administer the folder. Choose reader or editor."); return; }
            if (MessageBox.Show(this, T($"{People.Name(Sid)} est un identifiant partagé du service.\n\nToutes les personnes qui ouvrent une session avec ce compte verront le dossier, et le journal d'activité ne pourra pas dire laquelle a agi.\n\nAjouter quand même ?",
                    $"{People.Name(Sid)} is a shared account of the department.\n\nEveryone who signs in with this account will see the folder, and the activity log will not be able to tell which of them acted.\n\nAdd anyway?"),
                    "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        }
        DialogResult = DialogResult.OK;
    }
}

/// <summary>
/// Certification d'une identité pour tout le parc (0.43.0) : installateur ou responsable, une seule fois par personne, après
/// lecture de son empreinte de vive voix. Les membres du parc lui partagent ensuite des dossiers sans redemander le code.
/// </summary>
internal sealed class CertifyDialog : Form
{
    private readonly IdentityStore _store;
    private readonly Func<string, bool> _canCertify;
    private readonly PersonPicker _picker;
    private readonly TextBox _fingerprint = new() { Width = 300, CharacterCasing = CharacterCasing.Upper };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Color.DarkRed };

    /// <param name="canCertify">Le compte courant peut-il certifier cette personne (installateur, ou un de ses responsables) ?</param>
    /// <param name="offDomain">Proposer aussi les personnes sans domaine de l'annuaire.</param>
    public CertifyDialog(IdentityStore store, Func<string, bool> canCertify, bool offDomain)
    {
        _store = store;
        _canCertify = canCertify;
        Text = T("Certifier une identité", "Certify an identity");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = AppIcons.Main;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        _picker = new PersonPicker(store, _ => false, domain: !PcIdentity.HasOffDomainIdentity, offDomain: PcIdentity.OffDomainAllowed && offDomain);
        _picker.SelectionChanged += () => _status.Text = "";
        _picker.Chosen += () => _fingerprint.Focus();
        var ok = new Button { Text = T("Certifier", "Certify"), AutoSize = true };
        var cancel = new Button { Text = T("Annuler", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var layout = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        var help = new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0),
            Text = T("Une seule fois par personne : demandez-lui d'ouvrir le menu de l'icône Algosafe > « Mon empreinte » et de vous lire, de vive voix " +
                     "ou en face à face, au moins les 32 premiers caractères (8 groupes). Ensuite, les membres du parc lui partagent des dossiers sans lui redemander. " +
                     "Si sa clé change (nouveau poste sans domaine, fiche recréée), il faudra la certifier de nouveau.",
                     "Once per person: ask them to open the Algosafe icon menu > \"My fingerprint\" and to read you, aloud or face to face, " +
                     "at least the first 32 characters (8 groups). Fleet members can then share folders with them without asking again. " +
                     "If their key changes (new PC without a domain, record recreated), it must be certified again."),
        };
        layout.Controls.Add(help, 0, 0);
        layout.SetColumnSpan(help, 2);
        layout.Controls.Add(_picker, 0, 1);
        layout.SetColumnSpan(_picker, 2);
        layout.Controls.Add(new Label { Text = T("Empreinte lue par la personne :", "Fingerprint read by the person:"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        layout.Controls.Add(_fingerprint, 1, 2);
        layout.Controls.Add(_status, 0, 3);
        layout.SetColumnSpan(_status, 2);
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([cancel, ok]);
        layout.Controls.Add(buttons, 0, 4);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
        ok.Click += (_, _) => Check();
    }

    public string? Sid { get; private set; }
    public string SpokenFingerprint => _fingerprint.Text;

    /// <summary>Clé de signature de la personne dans l'annuaire (fiche sans domaine vérifiée), ou null.</summary>
    private byte[]? PublicKeyOf(string sid)
    {
        try
        {
            var record = _store.Find(sid);
            if (record is not null && OffDomainIdentity.IsKeyId(sid)) OffDomainIdentity.Verify(record);
            return record?.PublicKey;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException) { return null; }
    }

    private void Check()
    {
        Sid = _picker.ResolveSid();
        if (Sid is null) { _status.Text = T("Choisissez une personne dans la liste.", "Choose a person from the list."); return; }
        if (PublicKeyOf(Sid) is not { } key) { _status.Text = T("Cette personne n'a pas encore de clé Algosafe.", "This person has no Algosafe key yet."); return; }
        if (!_canCertify(Sid)) { _status.Text = T("Vous n'êtes ni installateur du parc ni responsable de cette personne : vous ne pouvez pas la certifier.", "You are neither a fleet installer nor one of this person's managers: you cannot certify them."); return; }
        if (!FolderAccess.FingerprintMatches(key, _fingerprint.Text, FolderAccess.MinTrustedLength)) { _status.Text = T("L'empreinte ne correspond pas (32 caractères au moins, soit 8 groupes). Ne certifiez pas cette personne et vérifiez avec elle.", "The fingerprint does not match (32 characters at least, i.e. 8 groups). Do not certify this person; check with them."); return; }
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
