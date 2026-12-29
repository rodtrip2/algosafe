using Algosafe.Core.Notifications;
using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>Un dossier tel que le montre le panneau de l'icône.</summary>
internal sealed record PanelFolder(string Name, string Status, bool Problem, SyncActivity Activity, Action Open);

/// <summary>
/// Panneau ouvert par un clic gauche sur l'icône (demande de Roddy, 29/12) : avancement de la synchronisation, dossiers et
/// notifications, dans une liste qui défile. Il se ferme dès qu'on clique ailleurs, avec Échap ou avec sa croix, et se rouvre
/// par un clic sur l'icône. Un clic sur une notification ouvre le problème détaillé ou l'action demandée.
/// </summary>
internal sealed class TrayPanel : Form
{
    private const int Scale1000 = 1000;
    private readonly Func<IReadOnlyList<PanelFolder>> _folders;
    private readonly NoticeCenter _notices;
    private readonly Action<Notice> _open;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 300 };
    private readonly Label _summary, _detail;
    private readonly ProgressBar _bar;
    private readonly Panel _header, _body;
    private readonly FlowLayoutPanel _list, _folderList, _noticeList, _footer;
    private readonly List<FolderRow> _rows = [];
    private readonly Rectangle _area;
    private readonly bool _atTop;
    private readonly int _anchorX;
    private string _shape = "\0";
    private int _version = -1;
    private bool _closing;
    private Point? _scroll;

    /// <summary>Pour les essais : le panneau reste ouvert même s'il n'est plus au premier plan.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool StayOpen { get; init; }

    private sealed record FolderRow(Label State, Label Current);

    /// <param name="near">Point près duquel s'ouvrir (la souris, sur l'icône).</param>
    public TrayPanel(Func<IReadOnlyList<PanelFolder>> folders, NoticeCenter notices, Action<Notice> open, (string Text, Action Click)[] links, Point near)
    {
        _folders = folders;
        _notices = notices;
        _open = open;
        Text = T("Algosafe : notifications et synchronisation", "Algosafe: notifications and sync");
        Icon = AppIcons.Main;
        Font = Theme.Body;
        ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None; // tailles converties par S()
        BackColor = Color.FromArgb(0xC9, 0xCC, 0xD1); // bord d'un pixel laissé par Padding
        Padding = new Padding(1);
        _area = Screen.FromPoint(near).WorkingArea;
        _atTop = near.Y < _area.Top + _area.Height / 2; // barre des tâches en haut
        _anchorX = near.X;
        Width = Math.Min(S(390), _area.Width);

        int line = TextRenderer.MeasureText("Ag", Theme.Body).Height + S(2);
        int inner = Width - 2 - 2 * S(14);
        var close = new Button { Text = "✕", AccessibleName = T("Fermer", "Close"), FlatStyle = FlatStyle.Flat, Size = new Size(S(28), S(26)), Location = new Point(Width - 2 - S(36), S(8)),
            ForeColor = Theme.Muted, BackColor = Theme.Surface, Cursor = Cursors.Hand };
        close.FlatAppearance.BorderSize = 0;
        close.FlatAppearance.MouseOverBackColor = Theme.Hover;
        close.Click += (_, _) => Close();
        var title = new Label { Text = "Algosafe", AutoSize = true, Font = Theme.Section, Location = new Point(S(14), S(10)) };
        int y = S(10) + TextRenderer.MeasureText("Ag", Theme.Section).Height + S(4);
        _summary = new Label { AutoSize = false, AutoEllipsis = true, UseMnemonic = false, Font = Theme.Bold, Location = new Point(S(14), y), Size = new Size(inner, line) };
        y += line + S(2);
        _bar = new ProgressBar { Location = new Point(S(14), y), Size = new Size(inner, S(6)), Maximum = Scale1000, Style = ProgressBarStyle.Continuous, AccessibleName = T("Avancement de la synchronisation", "Sync progress") };
        // Même place pour la barre (synchronisation en cours) et pour la ligne de bilan : l'en-tête ne change pas de hauteur.
        _detail = new Label { AutoSize = false, AutoEllipsis = true, UseMnemonic = false, ForeColor = Theme.Muted, Location = new Point(S(14), y), Size = new Size(inner, line) };
        _header = new Panel { Dock = DockStyle.Top, Height = y + line + S(8), BackColor = Theme.Surface };
        _header.Controls.AddRange([close, title, _summary, _bar, _detail]);

        _footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, BackColor = Theme.Background, Padding = new Padding(S(14), S(8), S(8), S(8)) };
        foreach (var (text, click) in links) _footer.Controls.Add(Theme.Link(text, () => { Close(); click(); }));

        _folderList = Stack();
        _noticeList = Stack();
        _list = Stack();
        _list.Location = new Point(0, 0);
        _list.Controls.AddRange([_folderList, _noticeList]);
        _body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Surface };
        _body.Controls.Add(_list);
        Controls.Add(_body); // le dernier ancré remplit ce qui reste
        Controls.Add(_header);
        Controls.Add(_footer);
        _body.BringToFront();

        RefreshContent();
        _timer.Tick += (_, _) => RefreshContent();
        _timer.Start();
    }

    private int S(int value) => LogicalToDeviceUnits(value);

    /// <summary>Largeur d'une carte : la barre de défilement garde sa place, pour que rien ne bouge quand elle apparaît.</summary>
    private int CardWidth => Width - 2 - 2 * S(10) - SystemInformation.VerticalScrollBarWidth;

    private static FlowLayoutPanel Stack() => new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0), BackColor = Theme.Surface,
    };

    private Label Caption(string text) => new() { Text = text.ToUpperInvariant(), AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted, Margin = new Padding(S(14), S(10), S(8), S(4)) };

    /// <summary>Met l'affichage à jour : textes et barre à chaque fois, liste reconstruite seulement si elle a changé.</summary>
    internal void RefreshContent()
    {
        if (IsDisposed || _closing) return;
        var folders = _folders();
        // Une seule mise en page à la fin, pas une par élément ajouté : le panneau s'ouvre sans délai.
        Control[] parts = [this, _body, _list, _folderList, _noticeList];
        foreach (var c in parts) c.SuspendLayout();
        var shape = string.Join("\n", folders.Select(f => f.Name));
        if (shape != _shape) { _shape = shape; BuildFolders(folders); }
        for (int i = 0; i < folders.Count; i++) ShowFolder(_rows[i], folders[i]);
        ShowSummary(folders);
        if (_version != _notices.Version) { _version = _notices.Version; BuildNotices(); }
        _notices.SkipBubble(); // déjà sous les yeux
        foreach (var c in parts.Reverse()) c.ResumeLayout(true);
        if (_scroll is { } at) { _body.AutoScrollPosition = at; _scroll = null; }
        FitHeight();
    }

    private void ShowSummary(IReadOnlyList<PanelFolder> folders)
    {
        var (text, detail, fraction) = Summary(folders);
        _summary.Text = text;
        _detail.Text = detail;
        _bar.Visible = fraction is not null;
        _detail.Visible = fraction is null;
        if (fraction is { } f) _bar.Value = (int)Math.Round(f * Scale1000);
    }

    /// <summary>Ligne principale, ligne de détail et avancement (null : rien en cours) pour tous les dossiers.</summary>
    internal static (string Text, string Detail, double? Fraction) Summary(IReadOnlyList<PanelFolder> folders)
    {
        if (folders.Count == 0) return (T("Aucun dossier relié à ce poste", "No folder linked to this PC"), "", null);
        var busy = folders.Where(f => f.Activity.Busy).Select(f => f.Activity).ToList();
        if (busy.Count > 0)
        {
            int total = busy.Sum(a => a.Total), done = busy.Sum(a => a.Done);
            double partial = busy.Sum(a => a.ItemSize > 0 ? (double)a.ItemDone / a.ItemSize : 0);
            return (T($"Synchronisation : {done} fichier(s) sur {total}", $"Syncing: {done} of {total} file(s)"), "", Math.Clamp((done + partial) / total, 0, 1));
        }
        int synced = folders.Sum(f => f.Activity.Synced), waiting = folders.Sum(f => f.Activity.Waiting);
        int problems = folders.Count(f => f.Problem);
        var detail = T($"{synced} fichier(s) synchronisé(s)", $"{synced} file(s) synced") + (waiting > 0 ? T($" · {waiting} à synchroniser", $" · {waiting} to sync") : "");
        if (problems > 0) return (T($"{problems} dossier(s) avec un problème", $"{problems} folder(s) with a problem"), detail, null);
        if (folders.All(f => f.Activity.Files is null)) return (T("Démarrage…", "Starting…"), "", null);
        return (waiting > 0 ? T("Fichiers en attente", "Files waiting") : T("Tout est synchronisé", "Everything is synced"), detail, null);
    }

    private void BuildFolders(IReadOnlyList<PanelFolder> folders)
    {
        Empty(_folderList);
        _rows.Clear();
        if (folders.Count == 0) return;
        _folderList.Controls.Add(Caption(T("Dossiers", "Folders")));
        int line = TextRenderer.MeasureText("Ag", Theme.Body).Height + S(2);
        foreach (var f in folders)
        {
            var name = f.Name;
            var row = Stack();
            row.Margin = new Padding(S(14), 0, 0, S(8));
            var link = Theme.Link(name, () => { Close(); _folders().FirstOrDefault(x => x.Name == name)?.Open(); });
            link.UseMnemonic = false;
            link.Font = Theme.Bold;
            link.AutoEllipsis = true;
            link.Margin = new Padding(0);
            link.MaximumSize = new Size(CardWidth, 0);
            Label Line() => new() { AutoSize = false, AutoEllipsis = true, UseMnemonic = false, Size = new Size(CardWidth, line), Margin = new Padding(0), ForeColor = Theme.Muted };
            var r = new FolderRow(Line(), Line());
            row.Controls.AddRange([link, r.State, r.Current]);
            _folderList.Controls.Add(row);
            _rows.Add(r);
        }
    }

    private static void ShowFolder(FolderRow row, PanelFolder f)
    {
        var a = f.Activity;
        row.State.Text = StateText(f);
        row.State.ForeColor = f.Problem ? Theme.Warning : Theme.Muted;
        var current = a.Busy ? a.CurrentText : "";
        row.Current.Text = current;
        row.Current.Visible = a.Busy; // ligne gardée entre deux fichiers : la liste ne sautille pas
    }

    /// <summary>« 12 fichier(s) sur 40 », « 1238 synchronisé(s), 2 à synchroniser », ou l'état du dossier.</summary>
    internal static string StateText(PanelFolder f)
    {
        var a = f.Activity;
        if (a.Busy) return T($"{a.Done} fichier(s) sur {a.Total}, {a.Total - a.Done} restant(s)", $"{a.Done} of {a.Total} file(s), {a.Total - a.Done} left");
        if (a.Files is null) return f.Status;
        var counts = T($"{a.Synced} synchronisé(s)", $"{a.Synced} synced") + (a.Waiting > 0 ? T($", {a.Waiting} à synchroniser", $", {a.Waiting} to sync") : "");
        return $"{counts} · {f.Status}";
    }

    private void BuildNotices()
    {
        _scroll = new Point(-_body.AutoScrollPosition.X, -_body.AutoScrollPosition.Y); // remis après la mise en page
        Empty(_noticeList);
        var head = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0), BackColor = Theme.Surface };
        head.Controls.Add(Caption(_notices.All.Count == 0 ? "Notifications" : $"Notifications ({_notices.All.Count})"));
        if (_notices.All.Count > 0)
        {
            var clear = Theme.Link(T("Tout effacer", "Clear all"), _notices.Clear); // la liste se reconstruit au prochain rafraîchissement
            clear.Font = Theme.Small;
            clear.Margin = new Padding(0, S(10), 0, S(4));
            head.Controls.Add(clear);
        }
        _noticeList.Controls.Add(head);
        if (_notices.All.Count == 0)
        {
            var none = Theme.Label(T("Aucune notification.", "No notifications."), Theme.Muted);
            none.Margin = new Padding(S(14), 0, 0, S(10));
            _noticeList.Controls.Add(none);
        }
        foreach (var n in _notices.All) _noticeList.Controls.Add(Card(n));
    }

    private TableLayoutPanel Card(Notice n)
    {
        var back = n.Read ? Theme.Background : Theme.AccentLight; // pas encore vue : fond bleu clair
        int width = CardWidth, dismiss = S(24), pad = S(10);
        var card = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = back, Padding = new Padding(pad, S(6), S(4), S(8)),
            Margin = new Padding(S(10), 0, 0, S(6)), MinimumSize = new Size(width, 0), MaximumSize = new Size(width, 0) };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, dismiss));
        int text = width - pad - S(4) - dismiss - S(4);
        var title = Theme.Label(n.Title, n.Warning ? Theme.Warning : Theme.Text, Theme.Bold, text);
        var body = Theme.Label(n.Text, maxWidth: text);
        var at = n.At.ToLocalTime();
        var when = at.Date == DateTime.Today ? $"{at:HH:mm}" : $"{at:dd/MM HH:mm}";
        title.UseMnemonic = body.UseMnemonic = false;
        var x = new Button { Text = "✕", AccessibleName = T($"Effacer : {n.Title}", $"Dismiss: {n.Title}"), FlatStyle = FlatStyle.Flat, Size = new Size(dismiss, S(22)), Margin = new Padding(0),
            ForeColor = Theme.Muted, BackColor = back, Cursor = Cursors.Hand, Font = Theme.Small };
        x.FlatAppearance.BorderSize = 0;
        x.FlatAppearance.MouseOverBackColor = Theme.Hover;
        x.Click += (_, _) => _notices.Remove(n);
        var foot = Theme.Row(Theme.Label(when, Theme.Muted, Theme.Small));
        foot.Margin = new Padding(0, S(2), 0, 0);
        if (n.Open is not null)
        {
            void Go() { Close(); _open(n); }
            var link = Theme.Link(T("Voir et agir…", "View and act…"), Go); // atteint aussi au clavier
            link.AccessibleName = T($"Voir et agir : {n.Title}", $"View and act: {n.Title}");
            foot.Controls.Add(link);
            foreach (Control c in new Control[] { card, title, body, foot, foot.Controls[0] }) { c.Cursor = Cursors.Hand; c.Click += (_, _) => Go(); }
        }
        card.Controls.Add(title, 0, 0);
        card.Controls.Add(x, 1, 0);
        card.Controls.Add(body, 0, 1);
        card.Controls.Add(foot, 0, 2);
        return card;
    }

    private static void Empty(Control parent)
    {
        foreach (Control c in parent.Controls.Cast<Control>().ToList()) { parent.Controls.Remove(c); c.Dispose(); }
    }

    /// <summary>Hauteur du contenu, dans la limite de l'écran ; le bord côté barre des tâches ne bouge pas.</summary>
    private void FitHeight()
    {
        int wanted = 2 + _header.Height + _footer.GetPreferredSize(new Size(Width - 2, 0)).Height + _list.PreferredSize.Height + S(4);
        int height = Math.Min(wanted, Math.Min(S(620), _area.Height - 2 * S(8)));
        int left = Math.Clamp(_anchorX - Width / 2, _area.Left, Math.Max(_area.Left, _area.Right - Width - S(8)));
        var bounds = new Rectangle(left, _atTop ? _area.Top + S(8) : _area.Bottom - S(8) - height, Width, height);
        if (Bounds != bounds) Bounds = bounds;
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!StayOpen && !_closing) Close();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _closing = true;
        _timer.Stop();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
