using Algosafe.Core.Sync;

namespace Algosafe.Agent;

/// <summary>
/// Conflits d'un dossier : pour chaque fichier modifié à deux endroits, garder les deux (rien ne change), garder la version
/// enregistrée en copie de conflit, ou garder celle du partage. L'autre version reste dans l'historique du partage.
/// </summary>
internal sealed class ConflictForm : Form
{
    private readonly FolderAgent _agent;
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, Dock = DockStyle.Fill, HideSelection = false };
    private readonly Button _keepCopy = new() { Text = "Garder la version en conflit", AutoSize = true };
    private readonly Button _keepShared = new() { Text = "Garder la version du partage", AutoSize = true };

    public ConflictForm(FolderAgent agent)
    {
        _agent = agent;
        Text = $"Conflits — {agent.Name}";
        Width = 760; Height = 380;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = SystemIcons.Shield;
        _list.Columns.Add("Fichier", 300);
        _list.Columns.Add("Copie de conflit de", 160);
        _list.Columns.Add("Le", 140);
        var header = new Label
        {
            Dock = DockStyle.Top, Height = 52, Padding = new Padding(8),
            Text = "Ces fichiers ont été modifiés à deux endroits. Par défaut, les deux versions sont gardées. " +
                   "Choisissez celle à garder : l'autre reste dans l'historique du partage.",
        };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(6) };
        var close = new Button { Text = "Garder les deux et fermer", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.AddRange([_keepCopy, _keepShared, close]);
        Controls.Add(_list);
        Controls.Add(buttons);
        Controls.Add(header);
        CancelButton = close;
        _keepCopy.Click += (_, _) => Resolve(keepCopy: true);
        _keepShared.Click += (_, _) => Resolve(keepCopy: false);
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        Fill();
    }

    private void Fill()
    {
        _list.Items.Clear();
        foreach (var p in _agent.Conflicts)
            _list.Items.Add(new ListViewItem([p.Original.Name, p.User, p.When.Replace('h', ':')]) { Tag = p });
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool can = _agent.CanWrite && _list.SelectedItems.Count == 1;
        _keepCopy.Enabled = _keepShared.Enabled = can;
    }

    private void Resolve(bool keepCopy)
    {
        var pair = (ConflictPair)_list.SelectedItems[0].Tag!;
        try
        {
            UseWaitCursor = true;
            _agent.Resolve(pair, keepCopy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
            Program.Log($"[{_agent.Name}] Résolution de conflit : {ex}");
            MessageBox.Show(this, "Impossible : " + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { UseWaitCursor = false; }
        Fill();
        if (_list.Items.Count == 0) Close();
    }
}
