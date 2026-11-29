using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Corbeille d'un dossier : les fichiers et sous-dossiers supprimés (sur ce poste ou ailleurs), qui les a supprimés et quand.
/// Un rédacteur les remet à leur place ; la corbeille est vidée après 90 jours par l'agent d'un administrateur.
/// </summary>
internal sealed class TrashForm : Form
{
    private readonly FolderAgent _agent;
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = true, Dock = DockStyle.Fill, HideSelection = false };
    private readonly Button _restore = new() { Text = T("Restaurer", "Restore"), AutoSize = true };

    public TrashForm(FolderAgent agent)
    {
        _agent = agent;
        Text = T($"Corbeille — {agent.Name}", $"Recycle bin — {agent.Name}");
        Width = 800; Height = 420;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = SystemIcons.Shield;
        _list.Columns.Add(T("Nom", "Name"), 300);
        _list.Columns.Add(T("Taille", "Size"), 110, HorizontalAlignment.Right);
        _list.Columns.Add(T("Supprimé le", "Deleted on"), 130);
        _list.Columns.Add(T("Par", "By"), 200);
        var header = new Label
        {
            Dock = DockStyle.Top, Height = 52, Padding = new Padding(8),
            Text = T("Éléments supprimés de ce dossier, ici ou sur un autre poste. Ils restent chiffrés sur le partage " +
                   "et sont effacés définitivement 90 jours après leur suppression.",
                   "Items deleted from this folder, here or on another PC. They stay encrypted on the share " +
                   "and are erased for good 90 days after their deletion."),
        };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(6) };
        var close = new Button { Text = T("Fermer", "Close"), AutoSize = true, DialogResult = DialogResult.Cancel };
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
            var size = t.IsDirectory ? T($"{t.Files} fichier(s)", $"{t.Files} file(s)") : T($"{Math.Max(1, t.Length / 1024):N0} Ko", $"{Math.Max(1, t.Length / 1024):N0} KB");
            var by = t.DeletedBy is null ? "" : ShareForm.NameOf(t.DeletedBy);
            _list.Items.Add(new ListViewItem([t.Name + (t.IsDirectory ? T(" (dossier)", " (folder)") : ""), size, t.DeletedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), by]) { Tag = t });
        }
        _restore.Enabled = false;
        if (!_agent.CanWrite) _restore.Text = T("Restaurer (lecteur : impossible)", "Restore (reader: not allowed)");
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
            MessageBox.Show(this, T("Impossible : ", "Failed: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { UseWaitCursor = false; }
        if (done.Count > 0)
            MessageBox.Show(this, T("Restauré :\n", "Restored:\n") + string.Join("\n", done.Take(10)) + (done.Count > 10 ? T($"\n… et {done.Count - 10} autre(s)", $"\n… and {done.Count - 10} more") : ""),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        Fill();
    }
}
