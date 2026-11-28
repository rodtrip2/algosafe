using Algosafe.Core.Sync;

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
    private readonly Button _restore = new() { Text = "Remettre cette version", AutoSize = true };

    public VersionsForm(FolderAgent agent, Guid fileId, string fileName)
    {
        _agent = agent;
        _fileId = fileId;
        Text = $"Versions précédentes — {fileName}";
        Width = 700; Height = 380;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = SystemIcons.Shield;
        _list.Columns.Add("Remplacée le", 140);
        _list.Columns.Add("Modifiée le", 140);
        _list.Columns.Add("Taille", 100, HorizontalAlignment.Right);
        _list.Columns.Add("Écrite par", 220);
        var header = new Label
        {
            Dock = DockStyle.Top, Height = 44, Padding = new Padding(8),
            Text = "Les 10 dernières versions sont gardées, chiffrées, sur le partage. Remettre une version garde aussi la version actuelle dans cette liste.",
        };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(6) };
        var close = new Button { Text = "Fermer", AutoSize = true, DialogResult = DialogResult.Cancel };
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
                $"{Math.Max(1, v.Length / 1024):N0} Ko", v.AuthorSid is null ? "" : ShareForm.NameOf(v.AuthorSid)]) { Tag = v });
        _restore.Enabled = false;
        if (_list.Items.Count == 0) _list.Items.Add(new ListViewItem(["aucune version précédente", "", "", ""]));
    }

    private void Restore()
    {
        if (_list.SelectedItems[0].Tag is not FileVersion v) return;
        if (MessageBox.Show(this, $"Remettre la version remplacée le {v.ReplacedAt.ToLocalTime():dd/MM/yyyy à HH:mm} ?\n\nLa version actuelle restera dans l'historique.",
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            UseWaitCursor = true;
            _agent.RestoreVersion(_fileId, v);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
            Program.Log($"[{_agent.Name}] Version précédente : {ex}");
            MessageBox.Show(this, "Impossible : " + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { UseWaitCursor = false; }
        Fill();
    }
}
