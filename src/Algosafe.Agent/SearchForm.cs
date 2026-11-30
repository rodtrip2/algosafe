using System.Diagnostics;
using System.Globalization;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Recherche par nom dans les dossiers Algosafe du poste. Elle lit seulement la liste des fichiers du dossier local
/// (noms des espaces réservés) : rien n'est téléchargé ni déchiffré, elle marche hors ligne et en mode parano.
/// </summary>
internal static class NameSearch
{
    public sealed record Hit(string Folder, string Path, string Relative, bool IsDirectory, bool InContent = false);

    private static readonly CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;
    private const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth;
    private static readonly EnumerationOptions Listing = new() { IgnoreInaccessible = true, RecurseSubdirectories = false };

    /// <summary>
    /// Chaque mot de <paramref name="query"/> doit se trouver dans le nom (sans tenir compte des majuscules ni des accents).
    /// Parcours manuel des sous-dossiers : les dossiers d'une racine Cloud Files sont des points d'analyse.
    /// </summary>
    public static IEnumerable<Hit> Find(IEnumerable<(string Folder, string Root)> roots, string query, CancellationToken ct = default)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) yield break;
        foreach (var (folder, root) in roots)
        {
            var queue = new Queue<string>([root]);
            while (queue.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var dir = queue.Dequeue();
                List<string> subs, files;
                try
                {
                    subs = Directory.EnumerateDirectories(dir, "*", Listing).ToList();
                    files = Directory.EnumerateFiles(dir, "*", Listing).ToList();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                foreach (var s in subs)
                {
                    queue.Enqueue(s);
                    if (Matches(System.IO.Path.GetFileName(s), words)) yield return new Hit(folder, s, System.IO.Path.GetRelativePath(root, s), true);
                }
                foreach (var f in files)
                    if (Matches(System.IO.Path.GetFileName(f), words)) yield return new Hit(folder, f, System.IO.Path.GetRelativePath(root, f), false);
            }
        }
    }

    public static bool Matches(string name, string[] words) => words.All(w => Compare.IndexOf(name, w, Loose) >= 0);
}

/// <summary>
/// Fenêtre « Rechercher dans Algosafe » : noms de fichiers et de dossiers, dans tous les dossiers du poste, et contenu
/// des fichiers grâce à l'index chiffré de l'agent (sauf dossiers en mode parano).
/// </summary>
internal sealed class SearchForm : Form
{
    private const int MaxResults = 1000;
    private readonly Func<IReadOnlyList<(string Folder, string Root)>> _roots;
    private readonly Func<string, IReadOnlyList<NameSearch.Hit>> _content;
    private readonly Func<string> _indexStatus;
    private readonly CheckBox _inContent = new()
    {
        Text = T("Chercher aussi dans le contenu des fichiers", "Also search inside files"), AutoSize = true, Checked = true,
    };
    private readonly TextBox _query = new() { Dock = DockStyle.Fill };
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, Dock = DockStyle.Fill, HideSelection = false };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(8, 4, 8, 0), AutoEllipsis = true };
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 250 };
    private CancellationTokenSource? _running;

    /// <param name="content">Recherche dans l'index du contenu (fichiers trouvés).</param>
    /// <param name="indexStatus">État de l'index (fichiers restant à lire, dossiers parano), affiché sous les résultats.</param>
    public SearchForm(Func<IReadOnlyList<(string Folder, string Root)>> roots, Func<string, IReadOnlyList<NameSearch.Hit>> content, Func<string> indexStatus)
    {
        _roots = roots;
        _content = content;
        _indexStatus = indexStatus;
        Text = T("Rechercher dans Algosafe", "Search in Algosafe");
        Width = 860; Height = 500;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = AppIcons.Main;
        _list.Columns.Add(T("Nom", "Name"), 280);
        _list.Columns.Add(T("Dossier Algosafe", "Algosafe folder"), 160);
        _list.Columns.Add(T("Emplacement", "Location"), 300);
        _list.Columns.Add(T("Trouvé dans", "Found in"), 90);

        var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 90, Padding = new Padding(8), ColumnCount = 1 };
        top.Controls.Add(new Label
        {
            AutoSize = true,
            Text = T("Mots du nom ou du contenu (plusieurs mots possibles). Rien n'est téléchargé ni déchiffré sur le disque pour chercher.",
                     "Words of the name or of the content (several words allowed). Nothing is downloaded or decrypted to disk to search."),
        });
        top.Controls.Add(_query);
        top.Controls.Add(_inContent);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(6) };
        var open = new Button { Text = T("Ouvrir", "Open"), AutoSize = true };
        var locate = new Button { Text = T("Afficher dans l'Explorateur", "Show in File Explorer"), AutoSize = true };
        var close = new Button { Text = T("Fermer", "Close"), AutoSize = true };
        buttons.Controls.AddRange([open, locate, close]);
        Controls.Add(_list);
        Controls.Add(_status);
        Controls.Add(buttons);
        Controls.Add(top);
        CancelButton = close;
        close.Click += (_, _) => Close();
        open.Click += (_, _) => Open(select: false);
        locate.Click += (_, _) => Open(select: true);
        _list.ItemActivate += (_, _) => Open(select: false);
        _query.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };
        _inContent.CheckedChanged += (_, _) => Search();
        _query.KeyDown += (_, e) => { if (e.KeyCode == Keys.Down && _list.Items.Count > 0) { _list.Focus(); _list.Items[0].Selected = true; e.Handled = true; } };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Search(); };
        FormClosed += (_, _) => { _running?.Cancel(); _debounce.Dispose(); };
        Shown += (_, _) => _query.Focus();
    }

    private void Search()
    {
        _running?.Cancel();
        var cts = _running = new CancellationTokenSource();
        var query = _query.Text;
        _list.Items.Clear();
        if (string.IsNullOrWhiteSpace(query)) { _status.Text = ""; return; }
        _status.Text = T("Recherche…", "Searching…");
        var roots = _roots();
        bool inContent = _inContent.Checked;
        Task.Run(() =>
        {
            var hits = new List<NameSearch.Hit>();
            try
            {
                foreach (var h in NameSearch.Find(roots, query, cts.Token)) { hits.Add(h); if (hits.Count >= MaxResults) break; }
                if (inContent && hits.Count < MaxResults)
                {
                    var seen = hits.Select(h => h.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var h in _content(query))
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        if (!seen.Add(h.Path)) continue;
                        hits.Add(h);
                        if (hits.Count >= MaxResults) break;
                    }
                }
            }
            catch (OperationCanceledException) { return; }
            if (cts.IsCancellationRequested || IsDisposed) return;
            try { BeginInvoke(() => ShowHits(hits, cts)); } catch (InvalidOperationException) { }
        });
    }

    private void ShowHits(List<NameSearch.Hit> hits, CancellationTokenSource cts)
    {
        if (cts != _running) return;
        _list.BeginUpdate();
        foreach (var h in hits)
        {
            var name = System.IO.Path.GetFileName(h.Path) + (h.IsDirectory ? T(" (dossier)", " (folder)") : "");
            _list.Items.Add(new ListViewItem([name, h.Folder, System.IO.Path.GetDirectoryName(h.Relative) ?? "",
                h.InContent ? T("contenu", "content") : T("nom", "name")]) { Tag = h });
        }
        _list.EndUpdate();
        _status.Text = hits.Count switch
        {
            0 => T("Aucun résultat.", "No results."),
            >= MaxResults => T($"Plus de {MaxResults} résultats : précisez la recherche.", $"More than {MaxResults} results: refine the search."),
            var n => T($"{n} résultat(s).", $"{n} result(s)."),
        };
        if (_inContent.Checked && _indexStatus() is { Length: > 0 } status) _status.Text += "  " + status;
    }

    private void Open(bool select)
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not NameSearch.Hit h) return;
        try
        {
            if (select) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{h.Path}\"") { UseShellExecute = true });
            else Process.Start(new ProcessStartInfo(h.Path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            MessageBox.Show(this, T("Ouverture impossible : ", "Cannot open: ") + ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
