using System.Diagnostics;
using System.Text.Json;
using Algosafe.Core.Updates;

namespace Algosafe.Agent;

/// <summary>
/// Mises à jour automatiques : toutes les heures, l'agent lit le dossier des mises à jour sur le partage
/// (par défaut « algosafe\mises-a-jour » à côté des dossiers), vérifie la signature avec la clé de publication
/// épinglée, refuse tout retour en arrière, copie et vérifie les fichiers, les installe à côté de lui et redémarre.
/// Sans clé épinglée, rien n'est installé.
/// </summary>
internal sealed class UpdateService : IDisposable
{
    private readonly string _updatesDir;
    private readonly byte[]? _publisherKey;
    private readonly Action<string> _log;
    private readonly Action<UpdateManifest> _installed;
    private readonly System.Threading.Timer _timer;
    private int _running;

    private static string StatePath => Path.Combine(AgentConfig.AppData, "mise-a-jour.json");
    private sealed record UpdateState(string InstalledVersion);

    public UpdateService(AgentConfig config, Action<string> log, Action<UpdateManifest> installed)
    {
        _log = msg => log("[Mises à jour] " + msg);
        _installed = installed;
        _publisherKey = PinnedKey(config);
        var firstShare = config.Folders.FirstOrDefault()?.SharePath;
        _updatesDir = config.Updates
            ?? (firstShare is null ? "" : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(firstShare))!, "algosafe", "mises-a-jour"));
        _timer = new System.Threading.Timer(_ => CheckNow(), null, TimeSpan.FromMinutes(2), TimeSpan.FromHours(1));
        if (_publisherKey is null) _log("Aucune clé de publication épinglée : mises à jour automatiques désactivées.");
    }

    /// <summary>Version installée : la plus grande entre celle de l'exécutable et la dernière mise à jour appliquée (anti-retour arrière).</summary>
    public static Version Installed
    {
        get
        {
            var own = typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0);
            try
            {
                if (File.Exists(StatePath) && JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(StatePath)) is { } s
                    && Version.TryParse(s.InstalledVersion, out var v) && v > own) return v;
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }
            return own;
        }
    }

    /// <summary>Clé intégrée à la compilation (publication.pub.json), sinon PublisherKey dans agent.json (déploiement).</summary>
    internal static byte[]? PinnedKey(AgentConfig config)
    {
        using var s = typeof(UpdateService).Assembly.GetManifestResourceStream("publication.pub.json");
        if (s is not null)
        {
            var pub = JsonSerializer.Deserialize<PublisherPublicKey>(s, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (pub?.PublicKey is { Length: > 0 } k) return k;
        }
        return string.IsNullOrWhiteSpace(config.PublisherKey) ? null : Convert.FromBase64String(config.PublisherKey);
    }

    public void CheckNow()
    {
        if (_publisherKey is null || _updatesDir == "" || Interlocked.Exchange(ref _running, 1) == 1) return;
        try
        {
            var installDir = Path.GetDirectoryName(Environment.ProcessPath)!;
            var manifest = Updater.Check(_updatesDir, _publisherKey, Installed, _log);
            if (manifest is null) return;
            if (!IsUserWritable(installDir))
            {
                _log($"Version {manifest.Version} disponible, mais l'agent est installé hors du profil ({installDir}) : mise à jour manuelle.");
                return;
            }
            _log($"Version {manifest.Version} disponible : vérification des fichiers.");
            var staged = Updater.Stage(_updatesDir, manifest, Path.Combine(AgentConfig.AppData, "mises-a-jour"));
            Updater.Install(staged, manifest, installDir);
            Directory.CreateDirectory(AgentConfig.AppData);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(new UpdateState(manifest.Version)));
            _log($"Version {manifest.Version} installée dans {installDir}.");
            _installed(manifest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or FormatException)
        {
            _log("Vérification impossible : " + ex.Message);
        }
        finally { Interlocked.Exchange(ref _running, 0); }
    }

    /// <summary>Lance le nouvel agent, qui attendra la fin de celui-ci avant de démarrer.</summary>
    public static void Restart()
    {
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--attendre {Environment.ProcessId}") { UseShellExecute = false });
    }

    private static bool IsUserWritable(string dir)
    {
        var full = Path.GetFullPath(dir);
        return full.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose() => _timer.Dispose();
}
