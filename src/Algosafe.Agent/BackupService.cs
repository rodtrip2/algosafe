using System.Text.Json;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Sauvegarde quotidienne sur le disque USB personnel : dès que le disque est branché et que la dernière sauvegarde a plus
/// de 20 heures, chaque dossier est copié (déjà chiffré) dans un nouvel instantané. Rappel si rien n'a été sauvegardé depuis 3 jours.
/// </summary>
internal sealed class BackupService : IDisposable
{
    private readonly AgentConfig _config;
    private readonly Func<IReadOnlyList<FolderAgent>> _agents;
    private readonly Action<string> _log;
    private readonly Action<string, string, ToolTipIcon> _notify;
    private readonly System.Threading.Timer _timer;
    private int _running;
    private DateTimeOffset _lastReminder = DateTimeOffset.MinValue;

    private static string StatePath => Path.Combine(AgentConfig.AppData, "sauvegarde.json");
    private sealed record BackupState(DateTimeOffset LastSuccess);

    public BackupService(AgentConfig config, Func<IReadOnlyList<FolderAgent>> agents, Action<string> log, Action<string, string, ToolTipIcon> notify)
    {
        _config = config;
        _agents = agents;
        _log = m => log("[Sauvegarde] " + m);
        _notify = notify;
        _timer = new System.Threading.Timer(_ => Tick(), null, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(15));
    }

    public static DateTimeOffset? LastSuccess
    {
        get
        {
            try { return File.Exists(StatePath) ? JsonSerializer.Deserialize<BackupState>(File.ReadAllText(StatePath))?.LastSuccess : null; }
            catch (Exception ex) when (ex is IOException or JsonException) { return null; }
        }
    }

    private void Tick()
    {
        if (_config.Backup is not { } disk) return;
        var last = LastSuccess;
        if (Directory.Exists(disk))
        {
            if (last is null || DateTimeOffset.UtcNow - last > TimeSpan.FromHours(20)) RunNow(silent: true);
        }
        else if ((last is null || DateTimeOffset.UtcNow - last > TimeSpan.FromDays(3)) && DateTimeOffset.UtcNow - _lastReminder > TimeSpan.FromDays(1))
        {
            _lastReminder = DateTimeOffset.UtcNow;
            _notify(T("Sauvegarde Algosafe", "Algosafe backup"), last is null ? T("Aucune sauvegarde encore : branchez votre disque de sauvegarde.", "No backup yet: plug in your backup disk.")
                : T($"Dernière sauvegarde le {last.Value.ToLocalTime():dd/MM} : branchez votre disque de sauvegarde.", $"Last backup on {last.Value.ToLocalTime():dd/MM}: plug in your backup disk."), ToolTipIcon.Warning);
        }
    }

    /// <summary>Sauvegarde tous les dossiers maintenant (menu de l'icône).</summary>
    /// <summary>Le garde-fou a arrêté la dernière sauvegarde (trop de fichiers changés).</summary>
    public bool Blocked { get; private set; }

    /// <summary>Une sauvegarde est en cours (automatique ou demandée).</summary>
    public bool Running => Volatile.Read(ref _running) == 1;

    /// <summary>Le disque de sauvegarde est réglé et branché.</summary>
    public bool DiskReady => _config.Backup is { } disk && Directory.Exists(disk);

    /// <param name="progress">Avancement en octets du dossier en cours (fenêtre de « Sauvegarder maintenant »).</param>
    /// <param name="step">Dossier en cours (« Sauvegarde de « Compta » (1 sur 3)… »).</param>
    public void RunNow(bool silent = false, bool force = false, IProgress<Algosafe.Core.Text.WorkProgress>? progress = null, Action<string>? step = null)
    {
        if (_config.Backup is not { } disk)
        {
            if (!silent) _notify(T("Sauvegarde Algosafe", "Algosafe backup"), T("Aucun disque de sauvegarde choisi : Réglages, section « Sauvegarde ».", "No backup disk chosen: Settings, \"Backup\" section."), ToolTipIcon.Info);
            return;
        }
        if (!Directory.Exists(disk)) { if (!silent) _notify(T("Sauvegarde Algosafe", "Algosafe backup"), T($"Le disque {disk} n'est pas branché.", $"The disk {disk} is not plugged in."), ToolTipIcon.Warning); return; }
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        try
        {
            int ok = 0, failed = 0;
            Blocked = false;
            var agents = _agents();
            for (int i = 0; i < agents.Count; i++)
            {
                var a = agents[i];
                step?.Invoke(T($"Sauvegarde de « {a.Name} » ({i + 1} sur {agents.Count})…", $"Backing up \"{a.Name}\" ({i + 1} of {agents.Count})…"));
                try
                {
                    var r = a.BackupTo(disk, force, progress);
                    _log($"{a.Name} : {r.Files} fichier(s), {r.NewObjects} nouveau(x), {r.NewBytes:N0} o.");
                    ok++;
                }
                catch (Algosafe.Core.Backup.SuspiciousChangeException ex)
                {
                    Blocked = true;
                    _log($"{a.Name} : {ex.Message}");
                    _notify(T("Sauvegarde arrêtée par précaution", "Backup stopped as a precaution"), T($"{a.Name} : {ex.Changed} fichiers sur {ex.Total} ont changé. Vérifiez qu'ils s'ouvrent, puis « Sauvegarder quand même ».", $"{a.Name}: {ex.Changed} files out of {ex.Total} changed. Check that they open, then \"Back up anyway\"."), ToolTipIcon.Warning);
                    failed++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
                {
                    _log($"{a.Name} : échec ({ex.Message})");
                    failed++;
                }
            }
            if (failed == 0 && ok > 0)
            {
                Directory.CreateDirectory(AgentConfig.AppData);
                File.WriteAllText(StatePath, JsonSerializer.Serialize(new BackupState(DateTimeOffset.UtcNow)));
            }
            if (!silent || failed > 0)
                _notify(T("Sauvegarde Algosafe", "Algosafe backup"), failed == 0 ? T($"{ok} dossier(s) sauvegardé(s) sur {disk}.", $"{ok} folder(s) backed up to {disk}.") : T($"{failed} dossier(s) non sauvegardé(s) : voir le journal.", $"{failed} folder(s) not backed up: see the log."),
                    failed == 0 ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }
        finally { Interlocked.Exchange(ref _running, 0); }
    }

    public void Dispose() => _timer.Dispose();
}
