using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Conflits d'un dossier : pour chaque fichier modifié à deux endroits, garder les deux (rien ne change), garder la version
/// enregistrée en copie de conflit, ou garder celle du partage. L'autre version reste dans l'historique du partage.
/// </summary>
internal sealed class ConflictForm : Form
{
    private readonly FolderAgent _agent;
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, Dock = DockStyle.Fill, HideSelection = false };
    private readonly Button _keepCopy = new() { Text = T("Garder la version en conflit", "Keep the conflicting version"), AutoSize = true };
    private readonly Button _keepShared = new() { Text = T("Garder la version du partage", "Keep the share version"), AutoSize = true };

    public ConflictForm(FolderAgent agent)
    {
        _agent = agent;
        Text = T($"Conflits — {agent.Name}", $"Conflicts — {agent.Name}");
        Width = 760; Height = 380;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = AppIcons.Main;
        _list.Columns.Add(T("Fichier", "File"), 300);
        _list.Columns.Add(T("Copie de conflit de", "Conflict copy from"), 160);
        _list.Columns.Add(T("Le", "On"), 140);
        var header = new Label
        {
            Dock = DockStyle.Top, Height = 52, Padding = new Padding(8),
            Text = T("Ces fichiers ont été modifiés à deux endroits. Par défaut, les deux versions sont gardées. " +
                   "Choisissez celle à garder : l'autre reste dans l'historique du partage.",
                   "These files were modified in two places. By default, both versions are kept. " +
                   "Choose the one to keep: the other stays in the share history."),
        };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(6) };
        var close = new Button { Text = T("Garder les deux et fermer", "Keep both and close"), AutoSize = true, DialogResult = DialogResult.Cancel };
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
            WorkProgressForm.Wait(this, T("Résolution du conflit", "Resolving the conflict"), () => _agent.Resolve(pair, keepCopy));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
            Program.Log($"[{_agent.Name}] Résolution de conflit : {ex}");
            MessageBox.Show(this, T("Impossible : ", "Failed: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        Fill();
        if (_list.Items.Count == 0) Close();
    }
}
