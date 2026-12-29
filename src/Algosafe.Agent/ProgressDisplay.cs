using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Algosafe.Core.Text;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Barre de progression d'un traitement long (demande de Roddy, 04/12 : une barre figée pendant un gros fichier, ou une
/// copie sans barre, faisait croire à un plantage). L'avancement arrive de n'importe quel fil (<see cref="Report"/>,
/// <see cref="Step"/>) et n'est affiché que quatre fois par seconde : la barre avance pendant un gros fichier, le temps
/// restant est estimé, et si rien n'avance pendant quelques secondes la fenêtre dit que le travail continue.
/// </summary>
internal sealed class ProgressDisplay : IProgress<WorkProgress>, IDisposable
{
    private const int Scale = 1000;
    private static readonly TimeSpan StallNotice = TimeSpan.FromSeconds(4);
    private readonly object _gate = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 250 };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private RemainingTime _eta = new();
    private WorkProgress? _latest;
    private string? _step;
    private long _lastDone = -1;
    private TimeSpan _lastChange;
    private string? _stopping;

    public ProgressBar Bar { get; } = new() { Width = 460, Height = 20, Minimum = 0, Maximum = Scale, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30 };
    /// <summary>Étape en cours (en gras), masquée tant qu'il n'y en a pas.</summary>
    public Label Heading { get; } = new() { AutoSize = true, MaximumSize = new Size(460, 0), Font = Theme.Bold, Visible = false };
    /// <summary>« 45 % · fichier 12 sur 340 · environ 3 min restantes ».</summary>
    public Label Summary { get; } = new() { AutoSize = false, Font = Theme.Body, Text = T("Préparation…", "Preparing…") };
    /// <summary>Élément en cours, et « toujours en cours » s'il prend du temps.</summary>
    public Label Item { get; } = new() { AutoSize = false, Font = Theme.Body, ForeColor = Theme.Muted, AutoEllipsis = true };

    public ProgressDisplay(int width = 460)
    {
        Bar.Width = width;
        Heading.MaximumSize = new Size(width, 0);
        // Une ligne de hauteur fixe chacune : la fenêtre ne change pas de taille à chaque fichier (les longs chemins sont coupés « … »).
        int line = TextRenderer.MeasureText("Ag", Theme.Body).Height + 4;
        Summary.Size = new Size(width, line);
        Item.Size = new Size(width, line);
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
    }

    /// <summary>Les trois lignes et la barre, dans l'ordre d'affichage.</summary>
    public Control[] Controls => [Heading, Bar, Summary, Item];

    /// <summary>Temps écoulé depuis le début.</summary>
    public TimeSpan Elapsed => _clock.Elapsed;

    public void Report(WorkProgress value)
    {
        lock (_gate) _latest = value;
    }

    /// <summary>
    /// Nouvelle étape (« Arrêt de l'agent déjà lancé… ») : la barre défile sans pourcentage jusqu'au prochain
    /// <see cref="Report"/>, et l'estimation du temps restant repart de zéro.
    /// </summary>
    public void Step(string text)
    {
        lock (_gate) { _step = text; _latest = null; _eta = new RemainingTime(); _lastDone = -1; }
    }

    /// <summary>Plus d'étape affichée (l'avancement chiffré prend le relais).</summary>
    public void ClearStep()
    {
        lock (_gate) _step = null;
    }

    /// <summary>Arrêt demandé : la ligne de l'élément le dit (le traitement s'arrête entre deux fichiers).</summary>
    public void Stopping(string text)
    {
        lock (_gate) _stopping = text;
        Refresh();
    }

    /// <summary>Met l'affichage à jour (fil de l'interface).</summary>
    public void Refresh()
    {
        WorkProgress? p;
        string? step, stopping;
        lock (_gate) { p = _latest; step = _step; stopping = _stopping; }
        var now = _clock.Elapsed;
        Heading.Visible = step is not null;
        if (step is not null) Heading.Text = step;
        if (p is not { } w || w.Total <= 0)
        {
            if (Bar.Style != ProgressBarStyle.Marquee) Bar.Style = ProgressBarStyle.Marquee;
            Summary.Text = T($"En cours depuis {ProgressText.Elapsed(now)}…", $"Running for {ProgressText.Elapsed(now)}…");
            Item.Text = stopping ?? (p is { } q ? q.Name : "");
            return;
        }
        if (Bar.Style != ProgressBarStyle.Continuous) Bar.Style = ProgressBarStyle.Continuous;
        Bar.Value = (int)Math.Round(w.Fraction * Scale);
        TimeSpan? left;
        lock (_gate)
        {
            left = _eta.Update(w.Done, w.Total, now);
            if (w.Done != _lastDone) { _lastDone = w.Done; _lastChange = now; }
        }
        Summary.Text = ProgressText.Summary(w, left);
        var item = ProgressText.Item(w);
        var still = now - _lastChange;
        // Rien n'a bougé depuis quelques secondes (fichier verrouillé, partage lent, vérification d'un gros fichier) :
        // on le dit, pour qu'une pause ne passe pas pour un plantage.
        if (still >= StallNotice && w.Done < w.Total)
            item += (item.Length > 0 ? " — " : "") + T($"toujours en cours ({ProgressText.Elapsed(still)})…", $"still working ({ProgressText.Elapsed(still)})…");
        Item.Text = stopping ?? item;
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Dispose();
    }
}

/// <summary>
/// Fenêtre d'avancement pour un traitement long lancé depuis une autre fenêtre ou depuis le menu de l'icône : le travail
/// tourne sur un fil à part (l'interface reste vivante), la fenêtre montre <see cref="ProgressDisplay"/> et, selon le cas,
/// un bouton « Arrêter » (entre deux fichiers) ou « Masquer » (le travail continue).
/// </summary>
internal sealed class WorkProgressForm : Form
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly Button _stop = new() { Text = T("Arrêter", "Stop"), AutoSize = true };
    private readonly Button _hide = new() { Text = T("Masquer", "Hide"), AutoSize = true };
    private bool _finished;

    public ProgressDisplay Display { get; } = new();
    public CancellationToken Token => _cancel.Token;
    public bool Stopped => _cancel.IsCancellationRequested;

    public WorkProgressForm(string title, string? intro, bool canStop = false, bool canHide = false)
    {
        Text = title;
        Icon = AppIcons.Main;
        Font = Theme.Body;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ControlBox = canHide;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        if (intro is not null) layout.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(460, 0), Text = intro, Margin = new Padding(3, 3, 3, 8) });
        layout.Controls.AddRange(Display.Controls);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Width = 466, Margin = new Padding(0, 8, 0, 0) };
        if (canHide) buttons.Controls.Add(_hide);
        if (canStop) buttons.Controls.Add(_stop);
        if (buttons.Controls.Count > 0) layout.Controls.Add(buttons);
        Controls.Add(layout);
        _stop.Click += (_, _) => RequestStop();
        _hide.Click += (_, _) => Hide();
        // Le travail n'est pas interrompu par la croix : la fenêtre se masque seulement (ou reste, si on ne peut pas la masquer).
        FormClosing += (_, e) =>
        {
            if (_finished || e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            if (canHide) Hide();
        };
    }

    /// <summary>
    /// Fait <paramref name="work"/> sur un fil à part en montrant la fenêtre (modale), puis rend son résultat ou relance
    /// son exception. <paramref name="sta"/> : fil STA, pour un travail qui crée des raccourcis (COM).
    /// </summary>
    /// <param name="quick">
    /// Travail souvent instantané mais parfois long (gros dossier, partage lent, passage en cours) : la fenêtre n'apparaît
    /// qu'au bout d'une demi-seconde, pour ne pas clignoter. Les autres fenêtres restent bloquées dès le début.
    /// </param>
    public static T Run<T>(IWin32Window? owner, string title, string? intro, Func<WorkProgressForm, T> work, bool canStop = false, bool sta = false, bool quick = false)
    {
        using var form = new WorkProgressForm(title, intro, canStop);
        using var appear = new System.Windows.Forms.Timer { Interval = 500 };
        if (quick)
        {
            form.Opacity = 0;
            form.ShowInTaskbar = false;
            appear.Tick += (_, _) => { appear.Stop(); form.Opacity = 1; };
            appear.Start();
        }
        T result = default!;
        ExceptionDispatchInfo? error = null;
        form.Shown += (_, _) => form.StartWorker(() => result = work(form), e => error = e, () => form.DialogResult = DialogResult.OK, sta);
        form.ShowDialog(owner);
        error?.Throw();
        return result;
    }

    /// <summary>Comme <see cref="Run{T}"/> en mode « quick », pour un travail sans résultat ni avancement chiffré.</summary>
    public static void Wait(IWin32Window? owner, string title, Action work) =>
        Run(owner, title, null, _ => { work(); return true; }, quick: true);

    /// <summary>
    /// Fenêtre non modale qu'on peut masquer (sauvegarde, vérification) : <paramref name="done"/> est appelé sur le fil de
    /// l'interface à la fin, avec l'erreur éventuelle, après fermeture de la fenêtre.
    /// </summary>
    public static WorkProgressForm Start(string title, string? intro, Action<WorkProgressForm> work, Action<Exception?> done, bool canStop = false)
    {
        var form = new WorkProgressForm(title, intro, canStop, canHide: true);
        ExceptionDispatchInfo? error = null;
        form.Shown += (_, _) => form.StartWorker(() => work(form), e => error = e, () =>
        {
            form.Close();
            form.Dispose();
            done(error?.SourceException);
        }, sta: false);
        form.Show();
        return form;
    }

    /// <summary>Arrêt demandé (bouton « Arrêter », ou réglage changé ailleurs) : le travail s'arrête entre deux fichiers.</summary>
    public void RequestStop()
    {
        if (_cancel.IsCancellationRequested) return;
        _cancel.Cancel();
        _stop.Enabled = false;
        Display.Stopping(T("Arrêt après le fichier en cours…", "Stopping after the current file…"));
    }

    private bool _started;

    private void StartWorker(Action work, Action<ExceptionDispatchInfo> failed, Action finished, bool sta)
    {
        if (_started) return; // Shown revient si la fenêtre masquée est remontrée
        _started = true;
        var thread = new Thread(() =>
        {
            try { work(); }
            catch (Exception ex) { failed(ExceptionDispatchInfo.Capture(ex)); }
            finally
            {
                try { BeginInvoke(() => { _finished = true; finished(); }); }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { } // fenêtre déjà détruite (fermeture de l'agent)
            }
        }) { IsBackground = true, Name = "Algosafe : traitement long" };
        if (sta) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Display.Dispose(); _cancel.Dispose(); }
        base.Dispose(disposing);
    }
}
