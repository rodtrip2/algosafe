using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Confirmation avant de retirer le chiffrement d'un dossier : ce qui va se passer, et une case à cocher avant que le
/// bouton ne s'active (l'opération n'est pas annulable, seulement réversible en chiffrant de nouveau le dossier).
/// </summary>
internal sealed class RemoveEncryptionDialog : Form
{
    public RemoveEncryptionDialog(string name, string sharePath, FolderDecryption.Survey survey, string size)
    {
        Text = T("Retirer le chiffrement — Algosafe", "Remove encryption — Algosafe");
        Icon = AppIcons.Main;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        BackColor = Theme.Surface;
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0), Font = new Font(Font.FontFamily, 12f, FontStyle.Bold), Padding = new Padding(0, 0, 0, 8),
            Text = survey.Resuming ? T($"Reprendre le retrait du chiffrement de « {name} »", $"Resume removing the encryption of \"{name}\"")
                                   : T($"Retirer le chiffrement de « {name} » ?", $"Remove the encryption of \"{name}\"?"),
        });
        var lines = new List<string>
        {
            T($"• Ses {survey.Files} fichier(s) ({size}) seront déchiffrés à leur place sur le partage : {sharePath}. Toute personne qui a accès à ce dossier du serveur pourra les lire.",
              $"• Its {survey.Files} file(s) ({size}) will be decrypted where they are on the share: {sharePath}. Anyone with access to this server folder will be able to read them."),
            survey.OtherMembers > 0
                ? T($"• Les {survey.OtherMembers} autre(s) membre(s) n'auront plus besoin d'Algosafe pour ce dossier : leur poste le détache tout seul et les prévient.",
                    $"• The {survey.OtherMembers} other member(s) will no longer need Algosafe for this folder: their PC detaches it by itself and tells them.")
                : T("• Vous êtes le seul membre du dossier.", "• You are the folder's only member."),
            T($"• Les versions précédentes ({survey.Versions}), la corbeille d'Algosafe ({survey.TrashItems} élément(s)) et le journal d'activité du dossier sont effacés.",
              $"• Previous versions ({survey.Versions}), the Algosafe recycle bin ({survey.TrashItems} item(s)) and the folder's activity log are erased."),
            T("• Les droits du dossier sur le serveur ne changent pas : vérifiez qui peut l'ouvrir.",
              "• The folder's rights on the server do not change: check who can open it."),
            T("• Pour le protéger de nouveau plus tard : clic droit > « Ajouter à Algosafe… » > « Chiffrer ce dossier ».",
              "• To protect it again later: right-click > \"Add to Algosafe…\" > \"Encrypt this folder\"."),
            T("Vous pouvez arrêter en cours de route et reprendre ensuite ; pendant l'opération, les postes des membres ne synchronisent plus ce dossier.",
              "You can stop along the way and resume later; during the operation, the members' PCs no longer synchronise this folder."),
        };
        layout.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Text = string.Join("\n\n", lines), Padding = new Padding(0, 0, 0, 8) });
        var understood = new CheckBox
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = T("J'ai compris : les fichiers de ce dossier ne seront plus chiffrés", "I understand: this folder's files will no longer be encrypted"),
        };
        layout.Controls.Add(understood);
        var go = new Button
        {
            Text = survey.Resuming ? T("Reprendre", "Resume") : T("Retirer le chiffrement", "Remove encryption"),
            AutoSize = true, Enabled = false, DialogResult = DialogResult.OK, BackColor = Color.FromArgb(0xB4, 0x23, 0x18), ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
        };
        var cancel = new Button { Text = T("Annuler", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        understood.CheckedChanged += (_, _) => go.Enabled = understood.Checked;
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 12, 0, 0) };
        buttons.Controls.AddRange([cancel, go]);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        CancelButton = cancel; // pas de bouton par défaut : Entrée ne lance rien
    }
}

/// <summary>Progression du retrait du chiffrement : arrêt possible entre deux fichiers, reprise ensuite.</summary>
internal sealed class RemoveEncryptionForm : Form
{
    private readonly ProgressBar _bar = new() { Width = 460, Minimum = 0, Maximum = 1 };
    private readonly Label _current = new() { AutoSize = true, MaximumSize = new Size(460, 0) };
    private readonly Button _stop = new() { Text = T("Arrêter", "Stop"), AutoSize = true };
    private readonly CancellationTokenSource _cancel = new();

    public FolderDecryption.Result? Result { get; private set; }
    public Exception? Error { get; private set; }

    public RemoveEncryptionForm(FolderAgent agent)
    {
        Text = T($"Retrait du chiffrement de « {agent.Name} »", $"Removing the encryption of \"{agent.Name}\"");
        Icon = AppIcons.Main;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ControlBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(460, 0),
            Text = T("Chaque fichier est déchiffré (sa signature est vérifiée) puis sa copie chiffrée est effacée du partage.",
                     "Each file is decrypted (its signature is checked), then its encrypted copy is erased from the share."),
        });
        layout.Controls.Add(_bar);
        layout.Controls.Add(_current);
        layout.Controls.Add(_stop);
        Controls.Add(layout);
        _stop.Click += (_, _) => { _cancel.Cancel(); _stop.Enabled = false; _current.Text = T("Arrêt après le fichier en cours…", "Stopping after the current file…"); };
        Shown += async (_, _) =>
        {
            var progress = new Progress<(int Done, int Total, string Path)>(p =>
            {
                _bar.Maximum = Math.Max(1, p.Total);
                _bar.Value = Math.Min(p.Done, _bar.Maximum);
                if (!_cancel.IsCancellationRequested) _current.Text = $"{p.Done} / {p.Total}  {p.Path}";
            });
            try { Result = await Task.Run(() => agent.RemoveEncryption(progress, _cancel.Token)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                           or System.Security.Cryptography.CryptographicException)
            {
                Program.Log($"[{agent.Name}] Retrait du chiffrement : {ex}");
                Error = ex;
            }
            DialogResult = DialogResult.OK;
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _cancel.Dispose();
        base.Dispose(disposing);
    }
}
