using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Algosafe.Agent;

/// <summary>
/// Couleurs, polices et petits éléments communs aux fenêtres de l'agent (style des Paramètres de Windows 11,
/// couleurs de l'icône : bouclier bleu, serrure noire).
/// </summary>
internal static class Theme
{
    public static readonly Color Accent = Color.FromArgb(0x1F, 0x5F, 0xAE);
    public static readonly Color AccentDark = Color.FromArgb(0x17, 0x4A, 0x88);
    public static readonly Color AccentLight = Color.FromArgb(0xEA, 0xF1, 0xFB);
    public static readonly Color Background = Color.FromArgb(0xF3, 0xF4, 0xF6);
    public static readonly Color Surface = Color.White;
    public static readonly Color Border = Color.FromArgb(0xE1, 0xE4, 0xE8);
    public static readonly Color Text = Color.FromArgb(0x1B, 0x1B, 0x1F);
    public static readonly Color Muted = Color.FromArgb(0x5B, 0x61, 0x70);
    public static readonly Color Hover = Color.FromArgb(0xE7, 0xE9, 0xED);
    public static readonly Color Ok = Color.FromArgb(0x2E, 0x7D, 0x32);
    public static readonly Color Warning = Color.FromArgb(0xA3, 0x5A, 0x00);
    public static readonly Color WarningBack = Color.FromArgb(0xFF, 0xF4, 0xE5);
    public static readonly Color Danger = Color.FromArgb(0xA3, 0x26, 0x1B);
    public static readonly Color Neutral = Color.FromArgb(0x8A, 0x8F, 0x99);

    private static Font? _body, _title, _section, _small, _glyphs, _bold;

    public static Font Body => _body ??= new Font(SystemFonts.MessageBoxFont?.FontFamily ?? FontFamily.GenericSansSerif, 9f);
    public static Font Bold => _bold ??= new Font(Body, FontStyle.Bold);
    public static Font Small => _small ??= new Font(Body.FontFamily, 8.25f);
    public static Font Title => _title ??= new Font(Family("Segoe UI Semibold") ?? Body.FontFamily, 15f);
    public static Font Section => _section ??= new Font(Family("Segoe UI Semibold") ?? Body.FontFamily, 10.5f);

    /// <summary>Police d'icônes de Windows 11 (Segoe Fluent Icons), sinon celle de Windows 10 (Segoe MDL2 Assets).</summary>
    public static Font? Glyphs => _glyphs ??= (Family("Segoe Fluent Icons") ?? Family("Segoe MDL2 Assets")) is { } f ? new Font(f, 11f) : null;

    private static FontFamily? Family(string name)
    {
        using var installed = new InstalledFontCollection();
        // Famille recréée par son nom : celles de la collection ne survivent pas à sa libération.
        return installed.Families.Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) ? new FontFamily(name) : null;
    }

    /// <summary>Codes des icônes (communs à Segoe Fluent Icons et Segoe MDL2 Assets).</summary>
    public static class Icon
    {
        public const string Home = "", Settings = "", People = "", Key = "", Devices = "",
            Folder = "", Add = "", Sync = "", Shield = "", Help = "", Fingerprint = "",
            Fleet = "", Save = "", Update = "", Person = "\uE77B", Developer = "\uEC7A";
    }

    /// <summary>Bouton principal (fond bleu) ou ordinaire, à la taille de son texte.</summary>
    public static Button Button(string text, Action click, bool primary = false, bool danger = false)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlatStyle = FlatStyle.Flat,
            Padding = new Padding(8, 3, 8, 3), Margin = new Padding(0, 0, 8, 0), UseVisualStyleBackColor = false,
            BackColor = primary ? Accent : Surface, ForeColor = primary ? Color.White : danger ? Danger : Text, Cursor = Cursors.Hand,
        };
        b.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(0xC9, 0xCC, 0xD1);
        b.FlatAppearance.MouseOverBackColor = primary ? AccentDark : Hover;
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Lien d'action (texte bleu), pour les actions secondaires.</summary>
    public static LinkLabel Link(string text, Action click)
    {
        var l = new LinkLabel { Text = text, AutoSize = true, LinkColor = Accent, ActiveLinkColor = AccentDark, LinkBehavior = LinkBehavior.HoverUnderline, Margin = new Padding(0, 2, 12, 2) };
        l.LinkClicked += (_, _) => click();
        return l;
    }

    public static Label Label(string text, Color? color = null, Font? font = null, int maxWidth = 0) => new()
    {
        Text = text, AutoSize = true, ForeColor = color ?? Text, Font = font ?? Body,
        MaximumSize = new Size(maxWidth, 0), Margin = new Padding(0, 2, 0, 2),
    };

    /// <summary>Liste à lignes aérées (hauteur <paramref name="itemHeight"/> déjà à l'échelle), sélection bleu clair.</summary>
    public static ListBox List(int itemHeight)
    {
        var list = new ListBox { BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = itemHeight,
            Font = Body, BackColor = Surface, ForeColor = Text, Dock = DockStyle.Fill };
        list.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var back = new SolidBrush(selected ? AccentLight : Surface)) e.Graphics.FillRectangle(back, e.Bounds);
            if (selected) using (var bar = new SolidBrush(Accent)) e.Graphics.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + 4, 3, e.Bounds.Height - 8);
            var text = list.GetItemText(list.Items[e.Index]);
            TextRenderer.DrawText(e.Graphics, text, Body, new Rectangle(e.Bounds.X + 10, e.Bounds.Y, e.Bounds.Width - 14, e.Bounds.Height), Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            using var line = new Pen(Border);
            e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            e.DrawFocusRectangle();
        };
        return list;
    }

    /// <summary>Encadré blanc à bord fin, avec un titre, qui empile son contenu.</summary>
    public static FlowLayoutPanel Card(string? title, int width, params Control[] content)
    {
        var card = new CardPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(14, 12, 14, 12), Margin = new Padding(0, 0, 12, 12), BackColor = Surface, MinimumSize = new Size(width, 0), MaximumSize = new Size(width, 0) };
        if (title is not null) card.Controls.Add(Label(title, font: Section));
        card.Controls.AddRange(content);
        return card;
    }

    /// <summary>Rangée de boutons ou de liens, de gauche à droite.</summary>
    public static FlowLayoutPanel Row(params Control[] content)
    {
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = new Padding(0, 6, 0, 0), BackColor = Color.Transparent };
        row.Controls.AddRange(content);
        return row;
    }

    /// <summary>Menu de l'icône : même palette que les fenêtres, sélection arrondie.</summary>
    public static void Apply(ToolStrip menu)
    {
        menu.Renderer = new MenuRenderer();
        menu.Font = Body;
        menu.Padding = new Padding(2, 4, 2, 4);
    }

    private sealed class CardPanel : FlowLayoutPanel
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Border);
            using var path = Rounded(new Rectangle(0, 0, Width - 1, Height - 1), 6);
            e.Graphics.DrawPath(pen, path);
        }
    }

    public static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        int d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        public MenuRenderer() : base(new MenuColors()) { RoundedEdges = true; }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(Hover);
            using var path = Rounded(new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2), 4);
            e.Graphics.FillPath(brush, path);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Text : Muted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            // Coche bleue à la place du carré encadré de Windows Forms.
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var r = e.ImageRectangle;
            using var pen = new Pen(e.Item.Enabled ? Accent : Muted, 2f);
            e.Graphics.DrawLines(pen, [new PointF(r.Left + r.Width * 0.2f, r.Top + r.Height * 0.55f), new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.75f), new PointF(r.Left + r.Width * 0.8f, r.Top + r.Height * 0.3f)]);
        }
    }

    private sealed class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Surface;
        public override Color ImageMarginGradientBegin => Surface;
        public override Color ImageMarginGradientMiddle => Surface;
        public override Color ImageMarginGradientEnd => Surface;
        public override Color MenuBorder => Color.FromArgb(0xC9, 0xCC, 0xD1);
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => Hover;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Surface;
        public override Color CheckBackground => Color.Transparent;
        public override Color CheckSelectedBackground => Color.Transparent;
        public override Color CheckPressedBackground => Color.Transparent;
    }
}
