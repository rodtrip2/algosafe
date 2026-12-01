using System.Net.Http.Headers;
using System.Text.Json;
using Algosafe.Core.Updates;

namespace Algosafe.Agent;

/// <summary>
/// Versions publiées sur la page GitHub : une fois par jour, l'agent d'un installateur (réglages du parc épinglés) ou,
/// sans réglages du parc, de chaque personne, regarde la dernière version publiée. Plus récente que la version installée,
/// elle est annoncée ; l'installateur la valide (elle part alors aux agents du partage, signée de sa clé), la remet à plus
/// tard ou l'ignore.
/// </summary>
internal sealed class ReleaseWatcher : IDisposable
{
    public enum Role { None, Installer, Self }

    private readonly AgentConfig _config;
    private readonly Action<string> _log;
    private readonly Action<PublishedRelease, UpdateManifest, Role> _announce;
    private readonly System.Threading.Timer _timer;
    private readonly HttpClient _http;
    private int _running;

    private static string StatePath => Path.Combine(AgentConfig.AppData, "versions-annoncees.json");
    private sealed record State(string? Ignored, DateTimeOffset? LastCheck);

    public ReleaseWatcher(AgentConfig config, Action<string> log, Action<PublishedRelease, UpdateManifest, Role> announce)
    {
        _config = config;
        _log = m => log("[Versions GitHub] " + m);
        _announce = announce;
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        // Nom générique : aucune donnée du poste ni de l'utilisateur n'est envoyée.
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Algosafe-agent", Program.Version));
        _timer = new System.Threading.Timer(_ => _ = CheckAsync(manual: false), null, TimeSpan.FromMinutes(5), TimeSpan.FromHours(6));
    }

    /// <summary>Rôle de cette personne : installateur du parc, seule pour son poste (pas de réglages du parc épinglés), ou rien.</summary>
    public Role CurrentRole()
    {
        var fleet = FleetService.Load(_config);
        if (fleet is null) return Role.Self;
        return fleet.Current.Installer(FleetService.CurrentSid(_config)) is not null ? Role.Installer : Role.None;
    }

    public async Task CheckAsync(bool manual)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        try
        {
            var state = Load();
            if (!manual && state.LastCheck is { } last && DateTimeOffset.UtcNow - last < TimeSpan.FromHours(20)) return;
            var role = CurrentRole();
            if (role == Role.None) return; // les autres agents reçoivent les versions validées par le partage
            var release = ReleaseRelay.Parse(await _http.GetStringAsync(ReleaseRelay.LatestRelease));
            Save(state with { LastCheck = DateTimeOffset.UtcNow });
            // Clé de publication intégrée : le manifeste de la version doit être signé par l'éditeur.
            var manifest = await ReleaseRelay.CheckAsync(release, UpdateService.Installed, Download, UpdateService.PinnedKey(_config));
            if (manifest is null) { if (manual) _log("Aucune version plus récente sur la page GitHub."); return; }
            if (!manual && state.Ignored == manifest.Version) return;
            _log($"Version {manifest.Version} publiée sur GitHub : annoncée ({(role == Role.Installer ? "installateur" : "ce poste seulement")}).");
            _announce(release, manifest, role);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException
                                       or JsonException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            _log("Vérification impossible : " + ex.Message);
        }
        finally { Interlocked.Exchange(ref _running, 0); }
    }

    public Task<byte[]> Download(Uri url) => _http.GetByteArrayAsync(url);

    public static void Ignore(string version) => Save(Load() with { Ignored = version });

    private static State Load()
    {
        try { if (File.Exists(StatePath)) return JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) ?? new(null, null); }
        catch (Exception ex) when (ex is IOException or JsonException) { }
        return new(null, null);
    }

    private static void Save(State s)
    {
        Directory.CreateDirectory(AgentConfig.AppData);
        File.WriteAllText(StatePath, JsonSerializer.Serialize(s));
    }

    public void Dispose()
    {
        _timer.Dispose();
        _http.Dispose();
    }
}
