using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Corbeille d'un dossier : les fichiers et sous-dossiers supprimés (sur ce poste ou ailleurs), qui les a supprimés et quand.
/// Un rédacteur les remet à leur place ; la corbeille est vidée après 90 jours par l'agent d'un administrateur, ou tout
/// de suite par un administrateur (« Vider la corbeille… »).
/// </summary>
internal sealed class TrashForm : Form
{
    private readonly FolderAgent _agent;
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = true, Dock = DockStyle.Fill, HideSelection = false };
    private readonly Button _restore = new() { Text = T("Restaurer", "Restore"), AutoSize = true };
    private readonly Button _empty = new() { Text = T("Vider la corbeille…", "Empty the recycle bin…"), AutoSize = true, ForeColor = Theme.Danger };

    public TrashForm(FolderAgent agent)
    {
        _agent = agent;
        Text = T($"Corbeille — {agent.Name}", $"Recycle bin — {agent.Name}");
        Width = 800; Height = 420;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = AppIcons.Main;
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
        // Seuls les administrateurs vident la corbeille : c'est le filet de sécurité des autres membres.
        if (_agent.IsAdmin) { buttons.Controls.Add(_empty); _empty.Margin = new Padding(24, 3, 3, 3); }
        Controls.Add(_list);
        Controls.Add(buttons);
        Controls.Add(header);
        CancelButton = close;
        _restore.Click += (_, _) => Restore();
        _empty.Click += (_, _) => Empty();
        _list.SelectedIndexChanged += (_, _) => _restore.Enabled = _agent.CanWrite && _list.SelectedItems.Count > 0;
        Shown += (_, _) => Fill(); // une fois la fenêtre affichée : une grosse corbeille est longue à lire
    }

    private void Fill()
    {
        List<TrashItem> items;
        try { items = WorkProgressForm.Run(this, T("Lecture de la corbeille", "Reading the recycle bin"), null, _ => _agent.Trash(), quick: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Program.Log($"[{_agent.Name}] Corbeille illisible : {ex}");
            MessageBox.Show(this, T("Corbeille illisible : ", "Recycle bin unreadable: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _list.Items.Clear();
        foreach (var t in items)
        {
            var size = t.IsDirectory ? T($"{t.Files} fichier(s)", $"{t.Files} file(s)") : T($"{Math.Max(1, t.Length / 1024):N0} Ko", $"{Math.Max(1, t.Length / 1024):N0} KB");
            var by = t.DeletedBy is null ? "" : ShareForm.NameOf(t.DeletedBy);
            _list.Items.Add(new ListViewItem([t.Name + (t.IsDirectory ? T(" (dossier)", " (folder)") : ""), size, t.DeletedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), by]) { Tag = t });
        }
        _restore.Enabled = false;
        _empty.Enabled = _list.Items.Count > 0;
        if (!_agent.CanWrite) _restore.Text = T("Restaurer (lecteur : impossible)", "Restore (reader: not allowed)");
    }

    private void Empty()
    {
        int count = _list.Items.Count;
        if (MessageBox.Show(this, T($"Effacer définitivement les {count} élément(s) de la corbeille de « {_agent.Name} » ?\n\n" +
                                    "Personne, ni sur ce poste ni ailleurs, ne pourra plus les restaurer. Les sauvegardes déjà faites ne sont pas touchées.",
                                    $"Permanently erase the {count} item(s) in the recycle bin of \"{_agent.Name}\"?\n\n" +
                                    "Nobody, on this PC or elsewhere, will be able to restore them. Backups already made are not affected."),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        try
        {
            var n = WorkProgressForm.Run(this, T("Vidage de la corbeille", "Emptying the recycle bin"), null,
                f => _agent.EmptyTrash((done, total) => f.Display.Report(new Core.Text.WorkProgress(done, total, done, total))), quick: true);
            MessageBox.Show(this, T($"{n} élément(s) effacé(s) définitivement.", $"{n} item(s) permanently erased."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Program.Log($"[{_agent.Name}] Corbeille non vidée : {ex}");
            MessageBox.Show(this, T("Impossible : ", "Failed: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        Fill();
    }

    private void Restore()
    {
        var done = new List<string>();
        try
        {
            var chosen = _list.SelectedItems.Cast<ListViewItem>().Select(i => (TrashItem)i.Tag!).ToList();
            WorkProgressForm.Run(this, T("Restauration depuis la corbeille", "Restoring from the recycle bin"), null, f =>
            {
                for (int i = 0; i < chosen.Count && !f.Stopped; i++)
                {
                    f.Display.Report(new Core.Text.WorkProgress(i, chosen.Count, i, chosen.Count, chosen[i].Name));
                    done.Add(_agent.RestoreFromTrash(chosen[i]));
                }
                return true;
            }, canStop: true, quick: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                       or System.Security.Cryptography.CryptographicException)
        {
            Program.Log($"[{_agent.Name}] Restauration depuis la corbeille : {ex}");
            MessageBox.Show(this, T("Impossible : ", "Failed: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        if (done.Count > 0)
            MessageBox.Show(this, T("Restauré :\n", "Restored:\n") + string.Join("\n", done.Take(10)) + (done.Count > 10 ? T($"\n… et {done.Count - 10} autre(s)", $"\n… and {done.Count - 10} more") : ""),
                "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        Fill();
    }
}
