using Algosafe.Core.Files;
using Algosafe.Core.Invitations;
using Algosafe.Core.Keys;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>Invitations envoyées depuis ce poste (0.25.0) : code protégé par le compte Windows, jamais sur le partage.</summary>
internal static class AgentInvitations
{
    private static readonly WindowsAccountKeyProtection Protection = new();

    public static PendingInvitations Store { get; } =
        new(Path.Combine(AgentConfig.AppData, "invitations"), b => Protection.Protect(b), Protection.Unprotect);

    public static Invitation ReadInvitation(string path) => Invitation.FromJson(ShareLimits.ReadAllBytes(path, 64 * 1024));

    public static InvitationResponse ReadResponse(string path) => InvitationResponse.FromJson(ShareLimits.ReadAllBytes(path, ShareLimits.IdentityRecord + 16 * 1024));

    internal static TableLayoutPanel Grid() => new() { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 0, 0, 6) };

    internal static void Row(TableLayoutPanel grid, string label, Control control)
    {
        grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 3, 3) });
        grid.Controls.Add(control);
    }

    internal static Form Dialog(Form form, string title)
    {
        form.Text = title;
        form.FormBorderStyle = FormBorderStyle.FixedDialog;
        form.Icon = AppIcons.Main;
        form.MaximizeBox = form.MinimizeBox = false;
        form.StartPosition = FormStartPosition.CenterParent;
        form.AutoSize = true;
        form.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        form.Padding = new Padding(12);
        return form;
    }
}

/// <summary>
/// « Inviter par message… » : l'administrateur crée l'invitation (fichier à envoyer par e-mail ou à déposer) et obtient
/// un code à usage unique, valable 7 jours, à transmettre par un autre canal (SMS, appel, messagerie).
/// </summary>
internal sealed class InviteDialog : Form
{
    private readonly TextBox _person = new() { Width = 280 };
    private readonly ComboBox _role = RoleDialog.RoleBox(Role.Reader);
    private readonly TextBox _location = new() { Width = 280, PlaceholderText = T("ex. kDrive > Partagés > Équipe", "e.g. kDrive > Shared > Team") };
    private readonly TextBox _code = new() { ReadOnly = true, Width = 280, Font = new Font(FontFamily.GenericMonospace, 11f), Visible = false };
    private readonly Button _create = new() { Text = T("Créer l'invitation", "Create the invitation"), AutoSize = true };
    private readonly Button _copy = new() { Text = T("Copier le code", "Copy the code"), AutoSize = true, Visible = false };
    private readonly Button _save = new() { Text = T("Enregistrer l'invitation…", "Save the invitation…"), AutoSize = true, Visible = false };
    private readonly Label _help = new() { AutoSize = true, MaximumSize = new Size(520, 0) };
    private Invitation? _invitation;

    public InviteDialog(string folderName, Func<string, Role, string?, (Invitation Invitation, string Code)> create)
    {
        AgentInvitations.Dialog(this, T($"Inviter dans « {folderName} »", $"Invite to \"{folderName}\""));
        _help.Text = T("La personne invitée doit avoir installé Algosafe sur un poste sans domaine. Vous lui enverrez deux choses par deux canaux différents : " +
                       "le fichier d'invitation (e-mail, lien, dossier partagé) et le code (SMS, appel, messagerie). Pensez aussi à lui donner accès au stockage lui-même.",
                       "The invited person must have installed Algosafe on a PC without a domain. You will send two things through two different channels: " +
                       "the invitation file (email, link, shared folder) and the code (text message, call, messaging). Also remember to give them access to the storage itself.");
        var grid = AgentInvitations.Grid();
        AgentInvitations.Row(grid, T("Personne (pour vous) :", "Person (for you):"), _person);
        AgentInvitations.Row(grid, T("Rôle :", "Role:"), _role);
        AgentInvitations.Row(grid, T("Où trouver le stockage :", "Where to find the storage:"), _location);
        AgentInvitations.Row(grid, T("Code :", "Code:"), _code);
        var close = new Button { Text = T("Fermer", "Close"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange([_create, _copy, _save, close]);
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.AddRange([_help, grid, buttons]);
        Controls.Add(layout);
        CancelButton = close;
        AcceptButton = _create;
        _create.Click += (_, _) =>
        {
            if (_person.Text.Trim().Length == 0) { _person.Focus(); return; }
            try
            {
                var (invitation, code) = create(_person.Text.Trim(), RoleDialog.RoleOf(_role), _location.Text);
                AgentInvitations.Store.Save(invitation, _person.Text.Trim(), code);
                _invitation = invitation;
                _code.Text = code;
                _person.ReadOnly = _location.ReadOnly = true;
                _role.Enabled = false;
                _create.Visible = false;
                _code.Visible = _copy.Visible = _save.Visible = true;
                _help.Text = T($"Invitation créée, valable jusqu'au {invitation.Expires.LocalDateTime:dd/MM/yyyy HH:mm}. Enregistrez le fichier et envoyez-le ; donnez le code par un autre moyen. " +
                               "Quand la personne aura répondu, elle sera ajoutée automatiquement (réponse déposée dans le dossier partagé) ou avec « Importer une réponse… ».",
                               $"Invitation created, valid until {invitation.Expires.LocalDateTime:yyyy-MM-dd HH:mm}. Save the file and send it; give the code by another means. " +
                               "When the person has answered, they are added automatically (answer dropped in the shared folder) or with \"Import an answer…\".");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Security.Cryptography.CryptographicException)
            {
                MessageBox.Show(this, ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        _copy.Click += (_, _) => Clipboard.SetText(_code.Text);
        _save.Click += (_, _) =>
        {
            using var save = new SaveFileDialog
            {
                FileName = T($"Invitation {folderName}", $"Invitation {folderName}") + InvitationRules.Extension,
                Filter = T("Invitation Algosafe", "Algosafe invitation") + $" (*{InvitationRules.Extension})|*{InvitationRules.Extension}",
            };
            if (save.ShowDialog(this) != DialogResult.OK) return;
            try { File.WriteAllBytes(save.FileName, _invitation!.ToJson()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
    }
}

/// <summary>
/// « Ouvrir une invitation… » (poste sans domaine) : fichier reçu + code reçu à part. La première entrée du journal du
/// dossier est épinglée, puis la réponse est déposée dans le dossier partagé ou enregistrée pour être renvoyée.
/// </summary>
internal sealed class OpenInvitationDialog : Form
{
    private readonly TextBox _file = new() { Width = 320, ReadOnly = true };
    private readonly TextBox _code = new() { Width = 320, Font = new Font(FontFamily.GenericMonospace, 11f), PlaceholderText = "XXXXX-XXXXX-XXXXX-XXXXX-XXXXX" };
    private readonly Label _details = new() { AutoSize = true, MaximumSize = new Size(520, 0) };
    private readonly Button _check = new() { Text = T("Vérifier", "Check"), AutoSize = true };
    private readonly Button _drop = new() { Text = T("Déposer la réponse dans le dossier partagé…", "Drop the answer in the shared folder…"), AutoSize = true, Enabled = false };
    private readonly Button _saveAnswer = new() { Text = T("Enregistrer la réponse…", "Save the answer…"), AutoSize = true, Enabled = false };
    private Invitation? _invitation;

    public OpenInvitationDialog(string? path = null)
    {
        AgentInvitations.Dialog(this, T("Ouvrir une invitation", "Open an invitation"));
        var browse = new Button { Text = T("Choisir…", "Browse…"), AutoSize = true };
        var fileRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        fileRow.Controls.AddRange([_file, browse]);
        var grid = AgentInvitations.Grid();
        AgentInvitations.Row(grid, T("Fichier d'invitation :", "Invitation file:"), fileRow);
        AgentInvitations.Row(grid, T("Code reçu à part :", "Code received separately:"), _code);
        var close = new Button { Text = T("Fermer", "Close"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange([_check, _drop, _saveAnswer, close]);
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.AddRange([grid, _details, buttons]);
        Controls.Add(layout);
        CancelButton = close;
        AcceptButton = _check;
        if (path is not null) _file.Text = path;
        browse.Click += (_, _) =>
        {
            using var open = new OpenFileDialog { Filter = T("Invitation Algosafe", "Algosafe invitation") + $" (*{InvitationRules.Extension})|*{InvitationRules.Extension}|*.*|*.*" };
            if (open.ShowDialog(this) == DialogResult.OK) _file.Text = open.FileName;
        };
        _check.Click += (_, _) => Guarded(Check);
        _drop.Click += (_, _) => Guarded(() =>
        {
            using var pick = new FolderBrowserDialog { Description = T("Dossier partagé par la personne qui vous invite (celui qui contient « .algosafe »)", "Folder shared by the person who invites you (the one containing \".algosafe\")") };
            if (pick.ShowDialog(this) != DialogResult.OK) return;
            if (!FolderJournal.Exists(pick.SelectedPath))
                throw new InvalidOperationException(T("Ce dossier n'est pas un dossier chiffré par Algosafe : choisissez le dossier partagé lui-même.", "This folder is not encrypted by Algosafe: choose the shared folder itself."));
            if (FolderJournal.Load(pick.SelectedPath).Entries[0].Hash() is var g && !g.AsSpan().SequenceEqual(_invitation!.GenesisHash))
                throw new UnauthorizedAccessException(T("Ce dossier n'est pas celui de l'invitation.", "This folder is not the one of the invitation."));
            var target = InvitationRules.ResponsePath(pick.SelectedPath, _invitation.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            AtomicFile.Write(target, Answer().ToJson());
            Done(T("Réponse déposée. Vous serez ajouté(e) au prochain passage de l'agent de la personne qui vous invite ; ajoutez ensuite ce dossier avec « Ajouter un dossier existant… ».",
                   "Answer dropped. You will be added the next time the inviting person's agent runs; then add this folder with \"Add an existing folder…\"."));
        });
        _saveAnswer.Click += (_, _) => Guarded(() =>
        {
            using var save = new SaveFileDialog
            {
                FileName = T("Réponse", "Answer") + InvitationRules.ResponseExtension,
                Filter = T("Réponse Algosafe", "Algosafe answer") + $" (*{InvitationRules.ResponseExtension})|*{InvitationRules.ResponseExtension}",
            };
            if (save.ShowDialog(this) != DialogResult.OK) return;
            File.WriteAllBytes(save.FileName, Answer().ToJson());
            Done(T("Réponse enregistrée : renvoyez ce fichier à la personne qui vous invite (« Importer une réponse… » dans sa fenêtre Partager). Ajoutez ensuite le dossier avec « Ajouter un dossier existant… ».",
                   "Answer saved: send this file back to the person who invites you (\"Import an answer…\" in their Share window). Then add the folder with \"Add an existing folder…\"."));
        });
    }

    private void Check()
    {
        _drop.Enabled = _saveAnswer.Enabled = false;
        if (_file.Text.Length == 0) throw new InvalidOperationException(T("Choisissez le fichier d'invitation.", "Choose the invitation file."));
        var invitation = AgentInvitations.ReadInvitation(_file.Text);
        var opened = InvitationRules.Open(invitation, _code.Text, DateTimeOffset.UtcNow);
        if (PcIdentity.OwnPublic is null)
            throw new InvalidOperationException(T("Ce poste n'a pas encore d'identité sans domaine : créez-la d'abord (au premier lancement de l'agent, ou « Réglages… »), puis rouvrez l'invitation.",
                "This PC has no no-domain identity yet: create it first (at the agent's first launch, or \"Settings…\"), then open the invitation again."));
        // Le dossier à rejoindre est épinglé dès maintenant : un autre dossier présenté sous ce nom serait refusé.
        var pins = PinStore.Default();
        if (pins.Get(invitation.FolderId) is { } pinned && !pinned.AsSpan().SequenceEqual(invitation.GenesisHash))
            throw new UnauthorizedAccessException(T("Ce poste connaît déjà ce dossier avec une autre empreinte : l'invitation est refusée.", "This PC already knows this folder with another fingerprint: the invitation is refused."));
        pins.Set(invitation.FolderId, invitation.GenesisHash);
        _invitation = invitation;
        _details.Text = T($"{invitation.InviterName} (empreinte {FolderAccess.Fingerprint(invitation.InviterSigningKey)}) vous invite au dossier « {opened.FolderName} » comme {invitation.Role.ToDisplay()}."
                          + (opened.Location is { } l ? $"\nStockage : {l}." : "") + $"\nValable jusqu'au {invitation.Expires.LocalDateTime:dd/MM/yyyy HH:mm}.",
                          $"{invitation.InviterName} (fingerprint {FolderAccess.Fingerprint(invitation.InviterSigningKey)}) invites you to the \"{opened.FolderName}\" folder as {invitation.Role.ToDisplay()}."
                          + (opened.Location is { } l2 ? $"\nStorage: {l2}." : "") + $"\nValid until {invitation.Expires.LocalDateTime:yyyy-MM-dd HH:mm}.");
        _drop.Enabled = _saveAnswer.Enabled = true;
    }

    private InvitationResponse Answer() => InvitationRules.Respond(_invitation!, _code.Text, PcIdentity.OwnPublic!, DateTimeOffset.UtcNow);

    private void Done(string message)
    {
        MessageBox.Show(this, message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        DialogResult = DialogResult.OK;
    }

    private void Guarded(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or FormatException
                                       or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
        {
            Program.Log("[Invitation] " + ex.Message);
            MessageBox.Show(this, ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
