using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Notifications;

/// <summary>Une notification de l'agent, gardée dans la liste du panneau de l'icône.</summary>
/// <param name="Open">Ouvre le problème détaillé ou l'action demandée (null : le texte dit tout).</param>
public sealed record Notice(long Id, string Title, string Text, bool Warning, DateTimeOffset At, Action? Open = null)
{
    public bool Read { get; set; }
}

/// <summary>Bulle à afficher. <paramref name="Single"/> : la notification seule qu'elle annonce (null : résumé de plusieurs).</summary>
public sealed record NoticeBubble(string Title, string Text, bool Warning, Notice? Single);

/// <summary>
/// Notifications de l'agent (demande de Roddy, 29/12 : trop de bulles au démarrage, ouvertes les unes après les autres).
/// Toutes restent dans une liste ; les bulles sont regroupées : une seule pour tout le démarrage, puis une seule pour des
/// notifications rapprochées. À n'utiliser que depuis le fil de l'interface.
/// </summary>
public sealed class NoticeCenter(TimeProvider? clock = null)
{
    /// <summary>Démarrage : les premiers passages de tous les dossiers sont attendus avant l'unique bulle.</summary>
    public static readonly TimeSpan StartupHold = TimeSpan.FromSeconds(30), StartupMax = TimeSpan.FromSeconds(60), StartupQuiet = TimeSpan.FromSeconds(5);
    /// <summary>Ensuite : délai sans nouvelle notification, et attente maximale.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2), MaxWait = TimeSpan.FromSeconds(10);
    public const int Limit = 100;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly DateTimeOffset _start = (clock ?? TimeProvider.System).GetUtcNow();
    private readonly List<Notice> _all = [];
    private readonly List<Notice> _pending = [];
    private DateTimeOffset _firstPending, _lastPending;
    private long _next;

    /// <summary>De la plus récente à la plus ancienne.</summary>
    public IReadOnlyList<Notice> All => _all;
    public int Unread => _all.Count(n => !n.Read);
    /// <summary>Change à chaque modification de la liste.</summary>
    public int Version { get; private set; }
    /// <summary>Une bulle attend son heure (<see cref="TakeBubble"/>).</summary>
    public bool Pending => _pending.Count > 0;

    /// <summary>
    /// Ajoute une notification en tête. La même (titre et texte) remplace la précédente au lieu de s'ajouter.
    /// </summary>
    /// <param name="shown">Déjà montrée par une bulle immédiate : pas d'autre bulle.</param>
    public Notice Add(string title, string text, bool warning, Action? open = null, bool shown = false)
    {
        var now = _clock.GetUtcNow();
        bool Same(Notice n) => n.Title == title && n.Text == text;
        _all.RemoveAll(Same);
        _pending.RemoveAll(Same);
        var notice = new Notice(++_next, title, text, warning, now, open);
        _all.Insert(0, notice);
        if (_all.Count > Limit) _all.RemoveRange(Limit, _all.Count - Limit);
        if (!shown)
        {
            if (_pending.Count == 0) _firstPending = now;
            _lastPending = now;
            _pending.Add(notice);
        }
        Version++;
        return notice;
    }

    public void Remove(Notice notice)
    {
        if (_all.RemoveAll(n => n.Id == notice.Id) == 0) return;
        _pending.RemoveAll(n => n.Id == notice.Id);
        Version++;
    }

    public void Clear()
    {
        _all.Clear();
        _pending.Clear();
        Version++;
    }

    /// <summary>La liste est affichée : plus besoin de bulle.</summary>
    public void SkipBubble() => _pending.Clear();

    /// <summary>La liste a été vue.</summary>
    public void MarkAllRead()
    {
        _pending.Clear();
        if (Unread == 0) return;
        foreach (var n in _all) n.Read = true;
        Version++;
    }

    /// <summary>La bulle à montrer maintenant, ou null si rien n'attend ou s'il est trop tôt.</summary>
    public NoticeBubble? TakeBubble()
    {
        if (_pending.Count == 0 || _clock.GetUtcNow() < Due()) return null;
        var batch = _pending.ToList();
        _pending.Clear();
        if (batch is [var one]) return new NoticeBubble(one.Title, one.Text, one.Warning, one);
        var titles = batch.GroupBy(n => n.Title).Select(g => g.Count() > 1 ? $"{g.Key} ({g.Count()})" : g.Key).ToList();
        var text = string.Join("\n", titles.Take(3).Select(t => "• " + t)) + (titles.Count > 3 ? "\n…" : "")
            + "\n" + T("Cliquez pour voir la liste.", "Click to see the list.");
        return new NoticeBubble(T($"Algosafe : {batch.Count} notifications", $"Algosafe: {batch.Count} notifications"), text, batch.Any(n => n.Warning), null);
    }

    private DateTimeOffset Due()
    {
        static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
        static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
        return _firstPending < _start + StartupHold
            ? Min(Max(_start + StartupHold, _lastPending + StartupQuiet), _start + StartupMax)
            : Min(_lastPending + Quiet, _firstPending + MaxWait);
    }
}
