using System.Text.Json;
using Algosafe.Agent.CloudFiles;
using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Agent;

/// <summary>Un dossier du partage relié à un dossier local de l'utilisateur.</summary>
public sealed record FolderLink(string SharePath, string LocalName);

/// <summary>Réglages de l'agent, dans %LOCALAPPDATA%\Algosafe\agent.json.</summary>
public sealed class AgentConfig
{
    public List<FolderLink> Folders { get; set; } = [];
    /// <summary>Dossier local qui contient les dossiers synchronisés (par défaut %USERPROFILE%\Algosafe).</summary>
    public string? LocalRoot { get; set; }
    /// <summary>Annuaire des clés de signature, s'il n'est pas à côté des dossiers.</summary>
    public string? Directory { get; set; }
    public int PurgeMinutes { get; set; } = 60;

    public static string AppData => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Algosafe");
    public static string ConfigPath => Path.Combine(AppData, "agent.json");
    public string Root => LocalRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Algosafe");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static AgentConfig Load() =>
        File.Exists(ConfigPath) ? JsonSerializer.Deserialize<AgentConfig>(File.ReadAllText(ConfigPath), Options) ?? new() : new();

    public void Save()
    {
        System.IO.Directory.CreateDirectory(AppData);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, Options));
    }
}

/// <summary>
/// Fait vivre un dossier : racine Cloud Files, moteur de synchronisation, passages périodiques
/// (toutes les minutes) et déclenchés par les changements locaux ou sur le partage.
/// </summary>
internal sealed class FolderAgent : IDisposable
{
    private readonly FolderLink _link;
    private readonly SecureFolder _folder;
    private readonly SyncEngine _engine;
    private readonly SyncRoot _root;
    private readonly string _statePath;
    private readonly Action<string> _log;
    private readonly System.Threading.Timer _timer;
    private readonly System.Threading.Timer _debounce;
    private readonly FileSystemWatcher _localWatcher;
    private readonly FileSystemWatcher? _shareWatcher;
    private readonly object _syncLock = new();

    public string LocalPath { get; }
    public string Name => _link.LocalName;
    public DateTimeOffset? LastSync { get; private set; }
    public string LastStatus { get; private set; } = "démarrage";
    public event Action? StatusChanged;
    public event Action<string, string>? Notify;

    public FolderAgent(FolderLink link, AgentConfig config, IMemberKeyProtector protector, Action<string> log)
    {
        _link = link;
        _log = msg => log($"[{link.LocalName}] {msg}");
        LocalPath = Path.Combine(config.Root, link.LocalName);
        var identities = new IdentityStore(config.Directory
            ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(link.SharePath))!, ".algosafe-annuaire"));
        _log("Ouverture du dossier chiffré : " + link.SharePath);
        _folder = SecureFolder.Open(link.SharePath, protector, identities, PinStore.Default());
        var folderId = _folder.Journal.Current.FolderId;
        _statePath = Path.Combine(AgentConfig.AppData, "etat", folderId + ".json");

        var user = Environment.UserName;
        _engine = new SyncEngine(_folder, new CloudFilesView(LocalPath, () => !_folder.CanWrite, _log), SyncState.Load(_statePath), user)
        {
            PurgeDelay = TimeSpan.FromMinutes(config.PurgeMinutes),
        };
        _root = new SyncRoot(LocalPath, Hydrate, () => Trigger(), _log);
        _log("Déclaration de la racine Cloud Files : " + LocalPath);
        _root.Register(folderId, typeof(FolderAgent).Assembly.GetName().Version?.ToString() ?? "0.1");
        _log("Connexion de la racine Cloud Files");
        _root.Connect();
        _log("Racine connectée");

        _debounce = new System.Threading.Timer(_ => SyncFromTimer(), null, Timeout.Infinite, Timeout.Infinite);
        _timer = new System.Threading.Timer(_ => SyncFromTimer(), null, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));

        _localWatcher = new FileSystemWatcher(LocalPath) { IncludeSubdirectories = false, EnableRaisingEvents = true };
        _localWatcher.Changed += (_, _) => Trigger();
        _localWatcher.Created += (_, _) => Trigger();
        _localWatcher.Deleted += (_, _) => Trigger();
        _localWatcher.Renamed += (_, _) => Trigger();
        try
        {
            // Les partages SMB transmettent les notifications de changement : les autres postes voient vite les nouveautés.
            _shareWatcher = new FileSystemWatcher(link.SharePath, "*.sec") { EnableRaisingEvents = true };
            _shareWatcher.Changed += (_, _) => Trigger();
            _shareWatcher.Created += (_, _) => Trigger();
            _shareWatcher.Deleted += (_, _) => Trigger();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException) { _log("Surveillance du partage indisponible : " + ex.Message); }
    }

    private long Hydrate(Guid fileId, Stream output) => _engine.Hydrate(fileId, output).Length;

    /// <summary>Regroupe les rafales de changements (enregistrement Office…) en un seul passage.</summary>
    private void Trigger() => _debounce.Change(TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);

    /// <summary>Passage déclenché par une minuterie : ignoré si un passage est déjà en cours.</summary>
    private void SyncFromTimer()
    {
        if (!Monitor.TryEnter(_syncLock)) return;
        try { Run(); } finally { Monitor.Exit(_syncLock); }
    }

    /// <summary>Passage demandé explicitement : attend la fin d'un passage en cours.</summary>
    public void SyncNow()
    {
        lock (_syncLock) Run();
    }

    private void Run()
    {
        try
        {
            var actions = _engine.Reconcile();
            _engine.SaveState(_statePath);
            foreach (var a in actions.Where(a => a.Kind != SyncActionKind.Skipped))
                _log($"{a.Kind} : {a.Name}{(a.Detail is null ? "" : " — " + a.Detail)}");
            foreach (var c in actions.Where(a => a.Kind == SyncActionKind.Conflict))
                Notify?.Invoke("Conflit de modification", $"{c.Name} : {c.Detail}");
            int errors = actions.Count(a => a.Kind == SyncActionKind.Error);
            int pending = actions.Count(a => a.Kind == SyncActionKind.Skipped);
            LastStatus = errors > 0 ? $"{errors} problème(s)" : pending > 0 ? $"{pending} fichier(s) ouvert(s) en attente" : "à jour";
        }
        catch (Exception ex)
        {
            LastStatus = "partage injoignable";
            _log("Synchronisation impossible : " + ex);
        }
        finally
        {
            LastSync = DateTimeOffset.Now;
            StatusChanged?.Invoke();
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        _debounce.Dispose();
        _localWatcher.Dispose();
        _shareWatcher?.Dispose();
        _root.Dispose();
        try { _engine.SaveState(_statePath); } catch (IOException) { }
        _folder.Dispose();
    }
}
