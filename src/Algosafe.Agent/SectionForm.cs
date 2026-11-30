using System.Drawing.Drawing2D;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>Une section d'une fenêtre à navigation : son entrée à gauche, son contenu à droite.</summary>
internal sealed class Section(string key, string glyph, string name, string title, Func<Control> body)
{
    public string Key { get; } = key;
    public string Glyph { get; } = glyph;
    public string Name { get; set; } = name;
    public string Title { get; set; } = title;
    public string? Subtitle { get; set; }
    public Func<Control> Body { get; } = body;
    /// <summary>Le contenu occupe toute la hauteur (liste) au lieu de défiler.</summary>
    public bool Fill { get; init; }
    /// <summary>Petit texte à droite de l'entrée (nombre d'éléments, état).</summary>
    public string? Badge { get; set; }
    /// <summary>Pastille de couleur à la place de l'icône (état d'un dossier).</summary>
    public Color? Dot { get; set; }
    /// <summary>Boutons propres à la section, en bas à gauche.</summary>
    public Func<Control[]>? Actions { get; init; }
    /// <summary>Le contenu est recréé à chaque affichage : l'ancien est alors libéré.</summary>
    public bool Dynamic { get; init; }
}

/// <summary>
/// Fenêtre à navigation à gauche (style des Paramètres de Windows 11) : chaque section s'affiche à droite, avec son titre, son
/// contenu qui défile et ses boutons en bas. La fenêtre se redimensionne et tient dans l'écran (petits écrans compris).
/// </summary>
internal class SectionForm : Form
{
    protected readonly Label Status = new() { AutoSize = true, Anchor = AnchorStyles.Left, Font = Theme.Body };
    private readonly List<Section> _sections = [];
    private readonly FlowLayoutPanel _navTop, _navBottom;
    private readonly Label _navFooter = new() { AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, Dock = DockStyle.Bottom, Padding = new Padding(10, 6, 6, 8) };
    private readonly Label _title = new() { AutoSize = true, Font = Theme.Title, ForeColor = Theme.Text, Margin = new Padding(0) };
    private readonly Label _subtitle = new() { AutoSize = true, Font = Theme.Body, ForeColor = Theme.Muted, Margin = new Padding(0, 2, 0, 0) };
    private readonly Panel _body = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Surface };
    private readonly FlowLayoutPanel _actions = new() { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
    private readonly FlowLayoutPanel _closeArea = new() { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0) };
    private readonly Panel _main;
    private int _selected = -1;
    private Control? _shown;
    private bool _shownDynamic;

    protected SectionForm(string title, Size preferred)
    {
        Text = title;
        Icon = AppIcons.Main;
        Font = Theme.Body;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true; MinimizeBox = true;

        // Taille voulue, ramenée à l'écran de travail (barre des tâches exclue) : la fenêtre ne déborde jamais.
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        var size = new Size(S(preferred.Width), S(preferred.Height));
        Size = new Size(Math.Min(size.Width, area.Width - S(16)), Math.Min(size.Height, area.Height - S(16)));
        MinimumSize = new Size(Math.Min(S(560), area.Width), Math.Min(S(380), area.Height));

        _navTop = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(S(6), S(6), 0, 0) };
        _navBottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(S(6), 0, 0, 0) };
        var nav = new Panel { Dock = DockStyle.Left, Width = S(220), BackColor = Theme.Background };
        nav.Controls.Add(_navTop);
        nav.Controls.Add(_navBottom);
        nav.Controls.Add(_navFooter);
        _navTop.Resize += (_, _) => FitNav();

        var header = new FlowLayoutPanel { Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(S(22), S(16), S(22), S(10)), BackColor = Theme.Surface };
        header.Controls.Add(_title);
        header.Controls.Add(_subtitle);
        header.SizeChanged += (_, _) => _subtitle.MaximumSize = new Size(Math.Max(S(200), header.Width - S(44)), 0);

        var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 3, RowCount = 1, Padding = new Padding(S(22), S(10), S(22), S(10)), BackColor = Theme.Surface };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(_actions, 0, 0);
        footer.Controls.Add(Status, 1, 0);
        footer.Controls.Add(_closeArea, 2, 0);
        footer.Paint += (_, e) => { using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0); };
        footer.SizeChanged += (_, _) => Status.MaximumSize = new Size(Math.Max(S(120), footer.Width - _actions.Width - _closeArea.Width - S(70)), 0);

        _body.Padding = new Padding(S(22), S(4), S(22), S(16));
        _main = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
        _main.Controls.Add(_body);
        _main.Controls.Add(header);
        _main.Controls.Add(footer);
        _main.Paint += (_, e) => { using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, 0, 0, 0, _main.Height); };

        Controls.Add(_main);
        Controls.Add(nav);

        var close = Theme.Button(T("Fermer", "Close"), Close);
        close.Margin = new Padding(0);
        _closeArea.Controls.Add(close);
        CancelButton = close;
    }

    /// <summary>Taille logique (96 ppp) convertie à l'échelle de l'écran.</summary>
    protected int S(int value) => LogicalToDeviceUnits(value);

    protected string NavFooter { set => _navFooter.Text = value; }

    protected IReadOnlyList<Section> Sections => _sections;

    /// <summary>Pour les essais : nombre de sections et affichage de l'une d'elles.</summary>
    internal int SectionCount => _sections.Count;
    internal void ShowSectionAt(int index) => Select(index);
    protected Section? Current => _selected >= 0 && _selected < _sections.Count ? _sections[_selected] : null;

    protected void AddSection(Section s)
    {
        _sections.Add(s);
        int index = _sections.Count - 1;
        var item = new NavItem(this, s.Glyph, s.Name) { Badge = s.Badge, Dot = s.Dot, Tag = s };
        item.Click += (_, _) => Select(index);
        _navTop.Controls.Add(item);
        FitNav();
    }

    /// <summary>Intitulé de groupe dans la navigation (« Dossiers »).</summary>
    protected void AddNavCaption(string text) =>
        _navTop.Controls.Add(new Label { Text = text.ToUpperInvariant(), AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted, Margin = new Padding(S(10), S(12), 0, S(4)) });

    /// <summary>Entrée de navigation qui ouvre une fenêtre au lieu d'une section ; en bas de la colonne si <paramref name="bottom"/>.</summary>
    protected void AddNavAction(string glyph, string text, Action click, bool bottom = false)
    {
        var item = new NavItem(this, glyph, text) { Accent = !bottom };
        item.Click += (_, _) => click();
        (bottom ? _navBottom : _navTop).Controls.Add(item);
        FitNav();
    }

    /// <summary>Vide la navigation (pour la reconstruire) en gardant, si possible, la section affichée.</summary>
    protected void ClearSections(bool bottomToo = false)
    {
        _sections.Clear();
        foreach (Control c in _navTop.Controls.Cast<Control>().ToList()) { _navTop.Controls.Remove(c); c.Dispose(); }
        if (bottomToo) foreach (Control c in _navBottom.Controls.Cast<Control>().ToList()) { _navBottom.Controls.Remove(c); c.Dispose(); }
        _selected = -1;
    }

    /// <summary>Affiche la section dont la clé est donnée, sinon la première.</summary>
    protected void Select(string? key)
    {
        int i = _sections.FindIndex(s => s.Key == key);
        Select(i < 0 ? 0 : i);
    }

    protected void Select(int index)
    {
        if (index < 0 || index >= _sections.Count) return;
        _selected = index;
        foreach (var item in _navTop.Controls.OfType<NavItem>()) item.Selected = item.Tag == _sections[index];
        Render();
    }

    /// <summary>Reconstruit le contenu de la section affichée (après une modification).</summary>
    protected void Render()
    {
        if (Current is not { } s) return;
        SuspendLayout();
        _title.Text = s.Title;
        _subtitle.Text = s.Subtitle ?? "";
        _subtitle.Visible = !string.IsNullOrEmpty(s.Subtitle);
        var scroll = _body.AutoScrollPosition;
        var content = s.Body();
        if (_shown is not null && !ReferenceEquals(_shown, content))
        {
            _body.Controls.Remove(_shown); // un contenu fixe est réutilisé plus tard : seul un contenu recréé est libéré
            if (_shownDynamic) _shown.Dispose();
        }
        _shown = content;
        _shownDynamic = s.Dynamic;
        content.Dock = s.Fill ? DockStyle.Fill : DockStyle.Top;
        _body.AutoScroll = !s.Fill;
        if (content.Parent != _body) _body.Controls.Add(content);
        foreach (Control c in _actions.Controls.Cast<Control>().ToList()) { _actions.Controls.Remove(c); c.Dispose(); } // Actions recrée ses boutons
        foreach (var a in s.Actions?.Invoke() ?? []) _actions.Controls.Add(a);
        RefreshNav();
        ResumeLayout(true);
        if (!s.Fill) _body.AutoScrollPosition = new Point(-scroll.X, -scroll.Y);
        OnSectionShown(s);
    }

    /// <summary>Après l'affichage d'une section (contenu reconstruit).</summary>
    protected virtual void OnSectionShown(Section s) { }

    /// <summary>Largeur utile du contenu, pour faire passer à la ligne les rangées de cartes.</summary>
    protected int ContentWidth => Math.Max(S(240), _body.ClientSize.Width - _body.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);

    /// <summary>Met à jour le titre et le sous-titre de la section affichée, sans reconstruire son contenu.</summary>
    protected void RefreshHeader()
    {
        if (Current is not { } s) return;
        _title.Text = s.Title;
        _subtitle.Text = s.Subtitle ?? "";
        _subtitle.Visible = !string.IsNullOrEmpty(s.Subtitle);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (Current?.Dynamic == true) Render(); // largeur réelle connue
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        if (Current?.Dynamic == true) Render(); // les cartes se replacent à la nouvelle largeur
    }

    private FormWindowState _lastState;

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        // Agrandir ou restaurer ne passe pas par OnResizeEnd.
        if (IsHandleCreated && WindowState != _lastState && WindowState != FormWindowState.Minimized && Current?.Dynamic == true) BeginInvoke((Action)Render);
        _lastState = WindowState;
    }

    /// <summary>Met à jour les noms, petits textes et pastilles de la navigation, sans toucher au contenu affiché.</summary>
    protected void RefreshNav()
    {
        foreach (var item in _navTop.Controls.OfType<NavItem>())
            if (item.Tag is Section sec) { item.Text = sec.Name; item.AccessibleName = sec.Name; item.Badge = sec.Badge; item.Dot = sec.Dot; item.Invalidate(); }
    }

    protected void SetStatus(string text, bool error = false)
    {
        Status.ForeColor = error ? Theme.Danger : Theme.Ok;
        Status.Text = text;
    }

    private void FitNav()
    {
        int w = _navTop.ClientSize.Width - _navTop.Padding.Horizontal - S(6);
        foreach (var item in _navTop.Controls.OfType<NavItem>().Concat(_navBottom.Controls.OfType<NavItem>())) item.Width = Math.Max(S(120), w);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Ctrl+Tab / Ctrl+Maj+Tab : section suivante / précédente, comme les onglets.
        if ((keyData & ~Keys.Shift) == (Keys.Control | Keys.Tab) && _sections.Count > 0)
        {
            Select((_selected + ((keyData & Keys.Shift) != 0 ? _sections.Count - 1 : 1)) % _sections.Count);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>Entrée de la navigation : icône (ou pastille), nom, petit texte à droite ; barre bleue quand elle est choisie.</summary>
    private sealed class NavItem : Button
    {
        private readonly SectionForm _owner;
        private readonly string _glyph;
        private bool _selected, _hover;

        public NavItem(SectionForm owner, string glyph, string text)
        {
            _owner = owner;
            _glyph = glyph;
            Text = text;
            AccessibleName = text;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Height = owner.S(36);
            Margin = new Padding(0, 0, 0, owner.S(2));
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string? Badge { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Color? Dot { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Accent { get; set; }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Selected
        {
            get => _selected;
            set { _selected = value; AccessibleDescription = value ? T("affiché", "shown") : null; Invalidate(); }
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            if (_selected || _hover)
            {
                using var back = new SolidBrush(_selected ? Theme.Surface : Theme.Hover);
                using var path = Theme.Rounded(r, _owner.S(5));
                g.FillPath(back, path);
            }
            if (_selected)
            {
                using var bar = new SolidBrush(Theme.Accent);
                using var path = Theme.Rounded(new Rectangle(0, Height / 4, _owner.S(3), Height / 2), 1);
                g.FillPath(bar, path);
            }
            var color = _selected || Accent ? Theme.Accent : Theme.Text;
            int x = _owner.S(12);
            if (Dot is { } dot)
            {
                int d = _owner.S(8);
                using var brush = new SolidBrush(dot);
                g.FillEllipse(brush, x + _owner.S(4), (Height - d) / 2, d, d);
            }
            else if (Theme.Glyphs is { } glyphs && _glyph.Length > 0)
                TextRenderer.DrawText(g, _glyph, glyphs, new Rectangle(x, 0, _owner.S(18), Height), color, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            int textX = x + _owner.S(28);
            int badgeW = 0;
            if (!string.IsNullOrEmpty(Badge))
            {
                badgeW = TextRenderer.MeasureText(Badge, Theme.Small).Width;
                TextRenderer.DrawText(g, Badge, Theme.Small, new Rectangle(Width - badgeW - _owner.S(8), 0, badgeW, Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            }
            TextRenderer.DrawText(g, Text, _selected ? Theme.Bold : Theme.Body, new Rectangle(textX, 0, Width - textX - badgeW - _owner.S(12), Height), color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, new Rectangle(2, 2, Width - 4, Height - 4));
        }
    }
}
