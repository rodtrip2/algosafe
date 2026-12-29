using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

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
    private readonly CheckBox _openings = new() { Text = T("Afficher les ouvertures", "Show openings"), AutoSize = true, Checked = true };
    private readonly TextBox _filter = new() { Width = 220, PlaceholderText = T("Filtrer (nom, personne)…", "Filter (name, person)…") };
    private readonly Label _status = new() { AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
    private static (string Label, int Days)[] Periods => [(T("7 derniers jours", "Last 7 days"), 7), (T("30 derniers jours", "Last 30 days"), 30), (T("3 derniers mois", "Last 3 months"), 92), (T("13 mois", "13 months"), 400)];
    private List<ActivityEntry> _entries = [];

    public ActivityForm(FolderAgent agent)
    {
        _agent = agent;
        Text = T($"Activité — {agent.Name}", $"Activity — {agent.Name}");
        Width = 900; Height = 520;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = AppIcons.Main;
        _list.Columns.Add("Date", 130);
        _list.Columns.Add(T("Personne", "Person"), 200);
        _list.Columns.Add("Action", 540);
        foreach (var (label, _) in Periods) _period.Items.Add(label);
        _period.SelectedIndex = 1;
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(6) };
        top.Controls.AddRange([new Label { Text = T("Période :", "Period:"), AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, _period, _filter, _openings, _status]);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(6) };
        var close = new Button { Text = T("Fermer", "Close"), AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(close);
        Controls.Add(_list);
        Controls.Add(buttons);
        Controls.Add(top);
        CancelButton = close;
        _period.SelectedIndexChanged += (_, _) => Reload();
        _openings.CheckedChanged += (_, _) => Render();
        _filter.TextChanged += (_, _) => Render();
        Shown += (_, _) => Reload();
    }

    private void Reload()
    {
        var rejected = new List<string>();
        var period = TimeSpan.FromDays(Periods[_period.SelectedIndex].Days);
        try { _entries = WorkProgressForm.Run(this, T("Lecture du journal d'activité", "Reading the activity log"), null, _ => _agent.Activity(period, rejected), quick: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _entries = []; rejected.Add(ex.Message); }
        _status.Text = rejected.Count == 0 ? "" : T($"{rejected.Count} événement(s) illisible(s) ou non signé(s) ignoré(s)", $"{rejected.Count} unreadable or unsigned event(s) ignored");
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
