using System.Diagnostics;
using Algosafe.Core.Notifications;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>Ce qu'ouvre un clic sur la notification d'un dossier.</summary>
internal enum NoticeTarget
{
    /// <summary>Page du dossier dans le tableau de bord.</summary>
    Folder,
    /// <summary>Dossier local dans l'Explorateur.</summary>
    Explorer,
    Conflicts, HeldDeletions, HeldLocalDeletions, HeldModifications, OlderVersions, PlainFiles, Nested, Recovery,
    /// <summary>Version refusée : activité du dossier (administrateurs), sinon sa page.</summary>
    Refused,
    Members, Versions, OpenElsewhere, Services, Fingerprint, Backup,
}

// Notifications regroupées et panneau de l'icône (demande de Roddy, 29/12).
internal sealed partial class TrayApp
{
    private readonly NoticeCenter _notices = new();
    private readonly System.Windows.Forms.Timer _bubbleTimer = new() { Interval = 1000 };
    private TrayPanel? _panel;
    private long _panelClosedAt = -10_000;
    private bool _openOnClick = true;
    private Action? _bubbleClick;

    private void SetUpPanel()
    {
        // Un clic hors du panneau le ferme : quand ce clic est sur l'icône, il ne doit pas le rouvrir aussitôt.
        _icon.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) _openOnClick = _panel is null && Environment.TickCount64 - _panelClosedAt > 400; };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            if (_openOnClick) ShowPanel(); else _panel?.Close();
        };
        _icon.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) { _panel?.Close(); ShowDashboard(); } };
        _icon.BalloonTipClicked += (_, _) => _bubbleClick?.Invoke();
        _bubbleTimer.Tick += (_, _) => ShowPendingBubble();
    }

    /// <summary>
    /// Notification gardée dans la liste du panneau, et annoncée par une bulle regroupée avec les autres
    /// (<see cref="NoticeCenter"/>). À appeler depuis le fil de l'interface.
    /// </summary>
    /// <param name="open">Ce qu'ouvre un clic : le problème détaillé ou l'action demandée.</param>
    /// <param name="now">Bulle tout de suite, même au démarrage (fichier ouvert ailleurs : attendre ne servirait à rien).</param>
    private void Announce(string title, string text, ToolTipIcon icon, Action? open = null, bool now = false)
    {
        if (_disposed) return;
        var notice = _notices.Add(title, text, icon == ToolTipIcon.Warning, open, shown: now);
        if (now) Bubble(title, text, icon, open is null ? ShowPanel : () => OpenNotice(notice));
        else _bubbleTimer.Start();
        UpdateTip();
    }

    /// <summary>Réponse immédiate et passagère à une action (« Recherche d'une mise à jour… ») : une bulle, rien dans la liste.</summary>
    private void Toast(string title, string text, ToolTipIcon icon) => Bubble(title, text, icon, null);

    private void Bubble(string title, string text, ToolTipIcon icon, Action? click)
    {
        _bubbleClick = click;
        _icon.ShowBalloonTip(10000, title, text, icon);
    }

    private void ShowPendingBubble()
    {
        if (_notices.TakeBubble() is { } b)
            Bubble(b.Title, b.Text, b.Warning ? ToolTipIcon.Warning : ToolTipIcon.Info, b.Single is { Open: not null } one ? () => OpenNotice(one) : ShowPanel);
        if (!_notices.Pending) _bubbleTimer.Stop();
    }

    private void ShowPanel()
    {
        if (_panel is not null) { _panel.Activate(); return; }
        var panel = new TrayPanel(PanelFolders, _notices, OpenNotice,
        [
            (T("Tableau de bord", "Dashboard"), () => ShowDashboard()),
            (T("Synchroniser maintenant", "Sync now"), () => { var agents = LiveAgents(); Task.Run(() => agents.ForEach(a => a.SyncNow())); }),
            (T("Réglages…", "Settings…"), () => ShowSettings()),
        ], Cursor.Position);
        panel.FormClosed += (_, _) =>
        {
            _panel = null;
            _panelClosedAt = Environment.TickCount64;
            _notices.MarkAllRead();
            if (!_disposed) UpdateTip();
        };
        _panel = panel;
        panel.Show();
        panel.Activate();
    }

    private List<FolderAgent> LiveAgents() { lock (_agents) return _agents.ToList(); }

    private List<PanelFolder> PanelFolders() => LiveAgents()
        .Select(a => new PanelFolder(a.Name, a.LastStatus, a.HasProblem, a.Progress, () => OpenInExplorer(a))).ToList();

    /// <summary>Clic sur une notification (liste ou bulle) : son problème détaillé, ou l'action demandée.</summary>
    private void OpenNotice(Notice notice) => _ui.Post(_ =>
    {
        if (_disposed) return;
        notice.Read = true;
        UpdateTip();
        try { notice.Open?.Invoke(); }
        catch (Exception ex)
        {
            _log($"Ouverture de la notification « {notice.Title} » : {ex}");
            MessageBox.Show(ex.Message, "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }, null);

    /// <summary>
    /// Ouvre ce que signalait la notification d'un dossier. Le dossier a pu être rouvert depuis (renommé, déplacé) : on
    /// retrouve celui qui est ouvert maintenant. Un problème déjà réglé est annoncé comme tel.
    /// </summary>
    private void OpenTarget(FolderAgent origin, NoticeTarget target)
    {
        switch (target)
        {
            case NoticeTarget.Fingerprint: ShowMyFingerprint(); return;
            case NoticeTarget.Services: ShowServices(); return;
            case NoticeTarget.Backup: OpenBackup(); return;
        }
        var agents = LiveAgents();
        var a = agents.Contains(origin) ? origin : agents.FirstOrDefault(x => origin.Link.FolderId is { } id && x.Link.FolderId == id);
        if (a is null)
        {
            MessageBox.Show(T($"« {origin.Name} » n'est plus relié à ce poste.", $"\"{origin.Name}\" is no longer linked to this PC."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        void If(bool still, Action act)
        {
            if (still) { act(); return; }
            MessageBox.Show(T($"« {a.Name} » : c'est déjà réglé, il n'y a plus rien à faire.", $"\"{a.Name}\": already settled, nothing left to do."), "Algosafe", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        void Page() => ShowDashboard("folder:" + a.Name);
        switch (target)
        {
            case NoticeTarget.Explorer: Process.Start(new ProcessStartInfo(a.LocalPath) { UseShellExecute = true }); break;
            case NoticeTarget.Conflicts: If(a.Conflicts.Count > 0, () => { using var f = new ConflictForm(a); f.ShowDialog(); }); break;
            case NoticeTarget.HeldDeletions: If(a.HeldDeletions > 0, () => ConfirmHeld(a)); break;
            case NoticeTarget.HeldLocalDeletions: If(a.HeldLocalDeletions > 0, () => ConfirmHeldLocal(a)); break;
            case NoticeTarget.HeldModifications: If(a.HeldModifications > 0, () => ConfirmModifications(a)); break;
            case NoticeTarget.OlderVersions: If(a.ReplayedFiles > 0, () => ConfirmOlder(a)); break;
            case NoticeTarget.PlainFiles: If(a.PlainFiles.Count > 0, () => ShowPlainFiles(a)); break;
            case NoticeTarget.Nested: If(a.NestedFolders.Count > 0, () => PutBackNested(a, a.NestedFolders[0])); break;
            case NoticeTarget.Recovery:
                If(a.PendingRecovery is not null, () => { if (a.IsAdmin) ConfirmRecovery(a); else Page(); });
                break;
            case NoticeTarget.Refused:
                if (a.IsAdmin) { using var f = new ActivityForm(a); f.ShowDialog(); } else Page();
                break;
            case NoticeTarget.Members: ShowShare(a); break;
            case NoticeTarget.Versions: ShowVersions(a); break;
            case NoticeTarget.OpenElsewhere: var open = a.OpenElsewhere(); If(open.Count > 0, () => ShowOpenElsewhere(a, open)); break;
            default: Page(); break;
        }
    }

    /// <summary>Notification de sauvegarde : choisir un disque, décider (garde-fou), ou sauvegarder.</summary>
    private void OpenBackup()
    {
        if (_config.Backup is null || !_backup.DiskReady) ShowSettings("backup");
        else if (_backup.Blocked) ConfirmBlockedBackup();
        else BackupNow();
    }

    private void ConfirmBlockedBackup()
    {
        if (MessageBox.Show(T("Plus de 20 % des fichiers ont changé depuis la dernière sauvegarde. Si les fichiers s'ouvrent normalement, continuer ?", "More than 20% of the files changed since the last backup. If the files open normally, continue?"),
                "Algosafe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            BackupNow(force: true);
    }

    /// <summary>Texte affiché au survol de l'icône.</summary>
    private void UpdateTip()
    {
        var status = _agents.Count == 0 ? T("aucun dossier", "no folder") : string.Join(", ", _agents.Select(a => $"{a.Name} : {a.LastStatus}"));
        var unread = _notices.Unread > 0 ? $"{_notices.Unread} notification(s) — " : "";
        var tip = $"Algosafe {Program.ShortVersion} — {unread}{status}";
        _icon.Text = tip[..Math.Min(127, tip.Length)];
    }
}
