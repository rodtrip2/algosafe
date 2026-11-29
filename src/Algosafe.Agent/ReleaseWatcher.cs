using System.Net.Http.Headers;
using System.Text.Json;
using Algosafe.Core.Keys;
using Algosafe.Core.Updates;

namespace Algosafe.Agent;

/// <summary>
/// Versions publiées sur la page GitHub : une fois par jour, l'agent d'un responsable (responsable des services ou
/// responsable de service de la liste des services) ou, sans liste des services, de chaque personne, regarde la dernière
/// version publiée. Plus récente que la version installée, elle est annoncée ; le responsable la valide (elle part alors
/// aux agents du partage, signée de sa clé), la remet à plus tard ou l'ignore.
/// </summary>
internal sealed class ReleaseWatcher : IDisposable
{
    public enum Role { None, Responsible, Self }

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

    /// <summary>Rôle de cette personne : responsable (liste des services), seule pour son poste (pas de liste), ou rien.</summary>
    public Role CurrentRole(out string me)
    {
        me = "";
        var share = _config.Folders.FirstOrDefault()?.SharePath;
        if (share is null) return Role.Self;
        var store = ShareLayout.Identities(_config, share);
        me = PcIdentity.For(store).CurrentUserSid;
        var list = ShareLayout.Services(_config, share)?.Current;
        if (list is null) return Role.Self;
        var sid = me;
        return list.PoleSid == sid || list.Services.Any(s => s.CadreSid == sid) ? Role.Responsible : Role.None;
    }

    public async Task CheckAsync(bool manual)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        try
        {
            var state = Load();
            if (!manual && state.LastCheck is { } last && DateTimeOffset.UtcNow - last < TimeSpan.FromHours(20)) return;
            var role = CurrentRole(out _);
            if (role == Role.None) return; // les autres agents reçoivent les versions validées par le partage
            var release = ReleaseRelay.Parse(await _http.GetStringAsync(ReleaseRelay.LatestRelease));
            Save(state with { LastCheck = DateTimeOffset.UtcNow });
            var manifest = await ReleaseRelay.CheckAsync(release, UpdateService.Installed, Download);
            if (manifest is null) { if (manual) _log("Aucune version plus récente sur la page GitHub."); return; }
            if (!manual && state.Ignored == manifest.Version) return;
            _log($"Version {manifest.Version} publiée sur GitHub : annoncée ({(role == Role.Responsible ? "responsable" : "ce poste seulement")}).");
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
