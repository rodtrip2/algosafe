using Algosafe.Core.Sync;

namespace Algosafe.Agent;

/// <summary>
/// Journal d'activité d'un dossier (administrateurs) : qui a créé, modifié, ouvert, déplacé, supprimé ou restauré quoi.
/// Chaque événement est chiffré avec la clé du dossier et signé par son auteur ; il est gardé 13 mois.
/// </summary>
internal sealed class ActivityForm : Form
{
    private readonly FolderAgent _agent;
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill };
    private readonly ComboBox _period = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
    private readonly CheckBox _openings = new() { Text = "Afficher les ouvertures", AutoSize = true, Checked = true };
    private readonly TextBox _filter = new() { Width = 220, PlaceholderText = "Filtrer (nom, personne)…" };
    private readonly Label _status = new() { AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
    private static readonly (string Label, int Days)[] Periods = [("7 derniers jours", 7), ("30 derniers jours", 30), ("3 derniers mois", 92), ("13 mois", 400)];
    private List<ActivityEntry> _entries = [];

    public ActivityForm(FolderAgent agent)
    {
        _agent = agent;
        Text = $"Activité — {agent.Name}";
        Width = 900; Height = 520;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = SystemIcons.Shield;
        _list.Columns.Add("Date", 130);
        _list.Columns.Add("Personne", 200);
        _list.Columns.Add("Action", 540);
        foreach (var (label, _) in Periods) _period.Items.Add(label);
        _period.SelectedIndex = 1;
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(6) };
        top.Controls.AddRange([new Label { Text = "Période :", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, _period, _filter, _openings, _status]);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(6) };
        var close = new Button { Text = "Fermer", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(close);
        Controls.Add(_list);
        Controls.Add(buttons);
        Controls.Add(top);
        CancelButton = close;
        _period.SelectedIndexChanged += (_, _) => Reload();
        _openings.CheckedChanged += (_, _) => Render();
        _filter.TextChanged += (_, _) => Render();
        Load += (_, _) => Reload();
    }

    private void Reload()
    {
        var rejected = new List<string>();
        try { _entries = _agent.Activity(TimeSpan.FromDays(Periods[_period.SelectedIndex].Days), rejected); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _entries = []; rejected.Add(ex.Message); }
        _status.Text = rejected.Count == 0 ? "" : $"{rejected.Count} événement(s) illisible(s) ou non signé(s) ignoré(s)";
        Render();
    }

    private void Render()
    {
        var filter = _filter.Text.Trim();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var e in _entries)
        {
            if (!_openings.Checked && e.Kind == ActivityKind.Opened) continue;
            var who = FolderAgent.Who(e.Sid);
            var what = e.Describe();
            if (filter.Length > 0 && !who.Contains(filter, StringComparison.CurrentCultureIgnoreCase) && !what.Contains(filter, StringComparison.CurrentCultureIgnoreCase)) continue;
            _list.Items.Add(new ListViewItem([e.At.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), who, what]));
            if (_list.Items.Count >= 5000) break;
        }
        _list.EndUpdate();
    }
}
