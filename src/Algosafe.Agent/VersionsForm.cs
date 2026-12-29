using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Versions précédentes d'un fichier (les 10 dernières, gardées sur le partage) : date, taille, auteur.
/// Un rédacteur remet une version ; celle qu'elle remplace rejoint l'historique, rien n'est perdu.
/// </summary>
internal sealed class VersionsForm : Form
{
    private readonly FolderAgent _agent;
    private readonly Guid _fileId;
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, Dock = DockStyle.Fill, HideSelection = false };
    private readonly Button _restore = new() { Text = T("Remettre cette version", "Restore this version"), AutoSize = true };

    public VersionsForm(FolderAgent agent, Guid fileId, string fileName)
    {
        _agent = agent;
        _fileId = fileId;
        Text = T($"Versions précédentes — {fileName}", $"Previous versions — {fileName}");
        Width = 700; Height = 380;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = AppIcons.Main;
        _list.Columns.Add(T("Remplacée le", "Replaced on"), 140);
        _list.Columns.Add(T("Modifiée le", "Modified on"), 140);
        _list.Columns.Add(T("Taille", "Size"), 100, HorizontalAlignment.Right);
        _list.Columns.Add(T("Écrite par", "Written by"), 220);
        var header = new Label
        {
            Dock = DockStyle.Top, Height = 44, Padding = new Padding(8),
            Text = T("Les 10 dernières versions sont gardées, chiffrées, sur le partage. Remettre une version garde aussi la version actuelle dans cette liste.", "The last 10 versions are kept, encrypted, on the share. Restoring a version also keeps the current version in this list."),
        };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(6) };
        var close = new Button { Text = T("Fermer", "Close"), AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.AddRange([_restore, close]);
        Controls.Add(_list);
        Controls.Add(buttons);
        Controls.Add(header);
        CancelButton = close;
        _restore.Click += (_, _) => Restore();
        _list.SelectedIndexChanged += (_, _) => _restore.Enabled = _agent.CanWrite && _list.SelectedItems.Count == 1;
        Fill();
    }

    private void Fill()
    {
        _list.Items.Clear();
        foreach (var v in _agent.Versions(_fileId))
            _list.Items.Add(new ListViewItem([v.ReplacedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), v.Modified.ToLocalTime().ToString("dd/MM/yyyy HH:mm"),
                T($"{Math.Max(1, v.Length / 1024):N0} Ko", $"{Math.Max(1, v.Length / 1024):N0} KB"), v.AuthorSid is null ? "" : ShareForm.NameOf(v.AuthorSid)]) { Tag = v });
        _restore.Enabled = false;
        if (_list.Items.Count == 0) _list.Items.Add(new ListViewItem([T("aucune version précédente", "no previous version"), "", "", ""]));
    }

    private void Restore()
    {
        if (_list.SelectedItems[0].Tag is not FileVersion v) return;
        if (MessageBox.Show(this, T($"Remettre la version remplacée le {v.ReplacedAt.ToLocalTime():dd/MM/yyyy à HH:mm} ?\n\nLa version actuelle restera dans l'historique.", $"Restore the version replaced on {v.ReplacedAt.ToLocalTime():dd/MM/yyyy} at {v.ReplacedAt.ToLocalTime():HH:mm}?\n\nThe current version will stay in the history."),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            WorkProgressForm.Wait(this, T("Remise de la version précédente", "Restoring the previous version"), () => _agent.RestoreVersion(_fileId, v));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
            Program.Log($"[{_agent.Name}] Version précédente : {ex}");
            MessageBox.Show(this, T("Impossible : ", "Failed: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        Fill();
    }
}
