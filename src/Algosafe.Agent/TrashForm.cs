using Algosafe.Core.Sync;

namespace Algosafe.Agent;

/// <summary>
/// Corbeille d'un dossier : les fichiers et sous-dossiers supprimés (sur ce poste ou ailleurs), qui les a supprimés et quand.
/// Un rédacteur les remet à leur place ; la corbeille est vidée après 90 jours par l'agent d'un administrateur.
/// </summary>
internal sealed class TrashForm : Form
{
    private readonly FolderAgent _agent;
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = true, Dock = DockStyle.Fill, HideSelection = false };
    private readonly Button _restore = new() { Text = "Restaurer", AutoSize = true };

    public TrashForm(FolderAgent agent)
    {
        _agent = agent;
        Text = $"Corbeille — {agent.Name}";
        Width = 800; Height = 420;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = SystemIcons.Shield;
        _list.Columns.Add("Nom", 300);
        _list.Columns.Add("Taille", 110, HorizontalAlignment.Right);
        _list.Columns.Add("Supprimé le", 130);
        _list.Columns.Add("Par", 200);
        var header = new Label
        {
            Dock = DockStyle.Top, Height = 52, Padding = new Padding(8),
            Text = "Éléments supprimés de ce dossier, ici ou sur un autre poste. Ils restent chiffrés sur le partage " +
                   "et sont effacés définitivement 90 jours après leur suppression.",
        };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(6) };
        var close = new Button { Text = "Fermer", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.AddRange([_restore, close]);
        Controls.Add(_list);
        Controls.Add(buttons);
        Controls.Add(header);
        CancelButton = close;
        _restore.Click += (_, _) => Restore();
        _list.SelectedIndexChanged += (_, _) => _restore.Enabled = _agent.CanWrite && _list.SelectedItems.Count > 0;
        Fill();
    }

    private void Fill()
    {
        _list.Items.Clear();
        foreach (var t in _agent.Trash())
        {
            var size = t.IsDirectory ? $"{t.Files} fichier(s)" : $"{Math.Max(1, t.Length / 1024):N0} Ko";
            var by = t.DeletedBy is null ? "" : ShareForm.NameOf(t.DeletedBy);
            _list.Items.Add(new ListViewItem([t.Name + (t.IsDirectory ? " (dossier)" : ""), size, t.DeletedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), by]) { Tag = t });
        }
        _restore.Enabled = false;
        if (!_agent.CanWrite) _restore.Text = "Restaurer (lecteur : impossible)";
    }

    private void Restore()
    {
        var done = new List<string>();
        try
        {
            UseWaitCursor = true;
            foreach (ListViewItem i in _list.SelectedItems) done.Add(_agent.RestoreFromTrash((TrashItem)i.Tag!));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                       or System.Security.Cryptography.CryptographicException)
        {
            Program.Log($"[{_agent.Name}] Restauration depuis la corbeille : {ex}");
            MessageBox.Show(this, "Impossible : " + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { UseWaitCursor = false; }
        if (done.Count > 0)
            MessageBox.Show(this, "Restauré :\n" + string.Join("\n", done.Take(10)) + (done.Count > 10 ? $"\n… et {done.Count - 10} autre(s)" : ""),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        Fill();
    }
}
