using Algosafe.Core.Keys;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>Une personne proposée : compte du domaine ou personne sans domaine, avec ou sans clé Algosafe.</summary>
internal sealed record PersonChoice(string Sid, string Name, string Account, string? Detail, bool HasKey, bool OffDomain);

/// <summary>
/// Choix d'une personne dans une liste, avec recherche : d'abord les personnes qui ont déjà une clé Algosafe (annuaire du
/// partage), puis, dès 2 lettres tapées, les comptes de l'Active Directory qui correspondent. On peut aussi taper
/// « DOMAINE\nom » directement. Le choix ne remplace jamais la vérification de l'empreinte de vive voix.
/// </summary>
internal sealed class PersonPicker : UserControl
{
    private readonly IdentityStore _store;
    private readonly Func<string, bool> _exclude;
    private readonly bool _domain, _offDomain;
    private readonly TextBox _search = new() { Dock = DockStyle.Top };
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Dock = DockStyle.Fill, HeaderStyle = ColumnHeaderStyle.Nonclickable };
    private readonly Label _hint = new() { Dock = DockStyle.Bottom, AutoSize = false, ForeColor = Theme.Muted, Font = Theme.Small, TextAlign = ContentAlignment.MiddleLeft };
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 350 };
    private List<PersonChoice> _known = [];
    private List<PersonChoice> _found = [];
    private HashSet<string> _withKey = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _pending;
    private string _searched = "";

    /// <param name="exclude">Personnes à ne pas proposer (déjà membres, par exemple).</param>
    /// <param name="domain">Comptes du domaine proposés (faux sur un poste hors domaine).</param>
    /// <param name="offDomain">Personnes sans domaine de l'annuaire proposées.</param>
    public PersonPicker(IdentityStore store, Func<string, bool>? exclude = null, bool domain = true, bool offDomain = false)
    {
        _store = store;
        _exclude = exclude ?? (_ => false);
        _domain = domain;
        _offDomain = offDomain;
        Size = new Size(LogicalToDeviceUnits(540), LogicalToDeviceUnits(210));
        Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(6));
        _search.PlaceholderText = domain
            ? T("Rechercher par nom, prénom ou identifiant (ou taper DOMAINE\\nom)…", "Search by name, first name or login (or type DOMAIN\\name)…")
            : T("Rechercher par nom…", "Search by name…");
        _hint.Height = LogicalToDeviceUnits(20);
        _list.Columns.Add(T("Nom", "Name"), LogicalToDeviceUnits(200));
        _list.Columns.Add(T("Compte", "Account"), LogicalToDeviceUnits(190));
        _list.Columns.Add(T("Clé Algosafe", "Algosafe key"), LogicalToDeviceUnits(110));
        _list.Resize += (_, _) => FitColumns();
        Controls.Add(_list);
        Controls.Add(_hint);
        Controls.Add(_search);
        _search.TextChanged += (_, _) => { Render(); _debounce.Stop(); _debounce.Start(); SelectionChanged?.Invoke(); };
        _search.KeyDown += (_, e) => { if (e.KeyCode == Keys.Down && _list.Items.Count > 0) { _list.Focus(); _list.Items[0].Selected = true; e.Handled = true; } };
        _debounce.Tick += (_, _) => { _debounce.Stop(); StartSearch(); };
        _list.SelectedIndexChanged += (_, _) => SelectionChanged?.Invoke();
        _list.DoubleClick += (_, _) => Chosen?.Invoke();
        HandleCreated += (_, _) => LoadKnown();
    }

    /// <summary>La sélection ou le texte tapé a changé.</summary>
    public event Action? SelectionChanged;
    /// <summary>Double-clic sur une personne.</summary>
    public event Action? Chosen;

    public PersonChoice? Selected => _list.SelectedItems.Count == 1 ? (PersonChoice)_list.SelectedItems[0].Tag! : null;

    public string TypedText => _search.Text.Trim();

    /// <summary>Personne choisie, ou compte tapé (« nom » ou « DOMAINE\nom »), ou null si rien ne correspond.</summary>
    public string? ResolveSid()
    {
        if (Selected is { } s) return s.Sid;
        var typed = TypedText;
        if (typed.Length == 0) return null;
        if (OffDomainIdentity.IsKeyId(typed)) return _offDomain ? typed : null;
        if (!_domain) return null;
        // Une seule personne affichée : c'est elle.
        if (_list.Items.Count == 1) return ((PersonChoice)_list.Items[0].Tag!).Sid;
        return ShareForm.SidOf(typed);
    }

    /// <summary>Annuaire du partage (personnes qui ont déjà une clé), lu sans bloquer la fenêtre.</summary>
    private void LoadKnown()
    {
        _hint.Text = T("Lecture de l'annuaire…", "Reading the directory…");
        Task.Run(() =>
        {
            var list = new List<PersonChoice>();
            var withKey = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (_domain)
                    foreach (var sid in _store.ListDomainSids())
                    {
                        withKey.Add(sid);
                        if (_exclude(sid)) continue;
                        var account = People.Name(sid);
                        list.Add(new PersonChoice(sid, ShortName(account), account, null, true, false));
                    }
                if (_offDomain)
                {
                    var people = _store.ListOffDomain();
                    People.Learn(people);
                    foreach (var p in people)
                    {
                        withKey.Add(p.Sid);
                        if (!_exclude(p.Sid)) list.Add(new PersonChoice(p.Sid, p.Name ?? p.Sid, p.Sid[..Math.Min(12, p.Sid.Length)] + "…", T("sans domaine", "no domain"), true, true));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Program.Log("[Choix d'une personne] " + ex.Message); }
            return (list, withKey);
        }).ContinueWith(t =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                (_known, _withKey) = t.Result;
                Render();
            });
        }, TaskScheduler.Default);
    }

    private void StartSearch()
    {
        var text = TypedText;
        if (!_domain || !DomainDirectory.Available || text.Length < 2 || text == _searched) return;
        _pending?.Cancel();
        var cancel = (_pending = new CancellationTokenSource()).Token;
        _hint.Text = T("Recherche dans le domaine…", "Searching the domain…");
        Task.Run(() => DomainDirectory.Search(text, cancel), cancel).ContinueWith(t =>
        {
            if (cancel.IsCancellationRequested || t.IsCanceled || IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                if (TypedText != text) return;
                _searched = text;
                _found = t.Result.Where(p => !_exclude(p.Sid))
                    .Select(p => new PersonChoice(p.Sid, p.DisplayName, p.Account, p.Detail, _withKey.Contains(p.Sid), false)).ToList();
                Render();
            });
        }, TaskScheduler.Default);
    }

    /// <summary>Liste affichée : personnes connues qui correspondent au texte, puis résultats de l'AD, celles avec une clé d'abord.</summary>
    private void Render()
    {
        var text = TypedText;
        var keep = Selected?.Sid;
        var shown = _known.Where(p => Matches(p, text)).ToList();
        if (text.Length >= 2 && text == _searched)
        {
            foreach (var f in _found)
            {
                int i = shown.FindIndex(p => string.Equals(p.Sid, f.Sid, StringComparison.OrdinalIgnoreCase));
                if (i >= 0) shown[i] = shown[i] with { Name = f.Name, Detail = f.Detail }; // nom affiché de l'AD, plus parlant
                else shown.Add(f);
            }
        }
        shown = shown.OrderByDescending(p => p.HasKey).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var p in shown)
        {
            var item = new ListViewItem([p.Name + (p.Detail is null ? "" : $" ({p.Detail})"), p.Account, p.HasKey ? T("oui", "yes") : T("pas encore", "not yet")]) { Tag = p };
            if (!p.HasKey) item.ForeColor = Theme.Muted;
            _list.Items.Add(item);
            if (p.Sid == keep) item.Selected = true;
        }
        _list.EndUpdate();
        _hint.Text = Hint(text, shown.Count);
    }

    private string Hint(string text, int count)
    {
        if (count == 0 && text.Length == 0)
            return _domain ? T("Personne n'a encore de clé Algosafe sur ce partage : tapez un nom pour chercher dans le domaine.", "Nobody has an Algosafe key on this share yet: type a name to search the domain.")
                           : T("Aucune personne sans domaine dans l'annuaire de ce partage.", "No person without a domain in this share's directory.");
        if (count == 0) return text.Length < 2 || !_domain ? T("Aucune personne ne correspond.", "No match.")
            : DomainDirectory.Available ? T("Aucune personne ne correspond dans le domaine.", "No match in the domain.") : T("Domaine injoignable : tapez DOMAINE\\nom.", "Domain unreachable: type DOMAIN\\name.");
        if (_domain && text.Length < 2) return T("Tapez au moins 2 lettres pour chercher aussi dans tout le domaine.", "Type at least 2 letters to also search the whole domain.");
        return T("« pas encore » : la personne doit d'abord installer Algosafe et ouvrir « Mon empreinte ».", "\"not yet\": the person must first install Algosafe and open \"My fingerprint\".");
    }

    private static bool Matches(PersonChoice p, string text) =>
        text.Length == 0 || p.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase) || p.Account.Contains(text, StringComparison.CurrentCultureIgnoreCase);

    private static string ShortName(string account) => account.Contains('\\') ? account[(account.LastIndexOf('\\') + 1)..] : account;

    private void FitColumns()
    {
        int w = _list.ClientSize.Width;
        if (w <= 0) return;
        int key = LogicalToDeviceUnits(100);
        _list.Columns[2].Width = key;
        _list.Columns[1].Width = Math.Max(LogicalToDeviceUnits(80), (w - key) * 2 / 5);
        _list.Columns[0].Width = Math.Max(LogicalToDeviceUnits(80), w - key - _list.Columns[1].Width - 2);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _debounce.Dispose(); _pending?.Cancel(); _pending?.Dispose(); }
        base.Dispose(disposing);
    }
}
