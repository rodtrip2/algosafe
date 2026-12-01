using System.Net.Http.Headers;
using System.Text.Json;
using Algosafe.Core.Updates;
using static Algosafe.Core.Text.Lang;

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
    private readonly HttpClient _download;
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
        _download = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _download.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Algosafe-agent", Program.Version));
        _timer = new System.Threading.Timer(_ => _ = CheckAsync(manual: false), null, TimeSpan.FromMinutes(5), TimeSpan.FromHours(6));
    }

    /// <summary>Rôle de cette personne : installateur du parc, seule pour son poste (pas de réglages du parc épinglés), ou rien.</summary>
    public Role CurrentRole()
    {
        var fleet = FleetService.Load(_config);
        if (fleet is null) return Role.Self;
        return fleet.Current.Installer(FleetService.CurrentSid(_config)) is not null ? Role.Installer : Role.None;
    }

    /// <summary>
    /// Regarde la dernière version publiée sur GitHub. Renvoie le résultat à montrer à la personne (recherche lancée à la
    /// main) : null quand une version est annoncée (la fenêtre d'annonce suffit) ; sinon une phrase lisible (à jour,
    /// version publiée sans ses fichiers, erreur…).
    /// </summary>
    public async Task<string?> CheckAsync(bool manual)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return T("Une vérification de la page GitHub est déjà en cours.", "A check of the GitHub page is already running.");
        try
        {
            var state = Load();
            if (!manual && state.LastCheck is { } last && DateTimeOffset.UtcNow - last < TimeSpan.FromHours(20)) return null;
            var role = CurrentRole();
            // Les autres agents reçoivent les versions validées par l'installateur, par le partage.
            if (role == Role.None) return T("Page GitHub : les nouvelles versions de ce poste sont validées par l'installateur du parc, puis déposées sur le partage.", "GitHub page: new versions for this PC are approved by the fleet installer, then put on the share.");
            var release = ReleaseRelay.Parse(await _http.GetStringAsync(ReleaseRelay.LatestRelease));
            Save(state with { LastCheck = DateTimeOffset.UtcNow });
            if (!release.Assets.ContainsKey(Publisher.ManifestFile))
            {
                // Version publiée sans ses fichiers : la CI n'a pas fini, ou elle a échoué (tag sans changement du numéro de version).
                _log($"Version {release.Tag} publiée sans {Publisher.ManifestFile} : fichiers pas encore joints, ou publication échouée.");
                return T($"Page GitHub : la version {release.Tag} est publiée, mais ses fichiers n'y sont pas joints (publication en cours ou échouée). Réessayez plus tard.",
                         $"GitHub page: version {release.Tag} is published, but its files are not attached (publication running or failed). Try again later.");
            }
            // Clés de l'éditeur épinglées : la version doit porter sa signature (YubiKey, page de signature).
            UpdateManifest? manifest;
            try { manifest = await ReleaseRelay.CheckAsync(release, UpdateService.Installed, Download, UpdateService.Editor); }
            catch (ReleaseRelay.AwaitingEditorSignatureException wait)
            {
                _log(wait.Message);
                return T("Page GitHub : ", "GitHub page: ") + wait.Message;
            }
            if (manifest is null)
            {
                if (manual) _log("Aucune version plus récente sur la page GitHub.");
                return T($"Page GitHub : aucune version plus récente (dernière publiée : {release.Tag}).", $"GitHub page: no newer version (latest published: {release.Tag}).");
            }
            if (ReleaseRelay.MissingFiles(release, manifest) is { Count: > 0 } missing)
            {
                _log($"Version {manifest.Version} publiée, fichiers pas encore tous joints ({string.Join(", ", missing)}) : pas encore annoncée.");
                return T($"Page GitHub : la version {release.Tag} est en cours de publication (fichiers pas encore tous joints). Réessayez dans quelques minutes.",
                         $"GitHub page: version {release.Tag} is being published (not all files attached yet). Try again in a few minutes.");
            }
            if (!manual && state.Ignored == manifest.Version) return null;
            _log($"Version {manifest.Version} publiée sur GitHub : annoncée ({(role == Role.Installer ? "installateur" : "ce poste seulement")}).");
            _announce(release, manifest, role);
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException
                                       or JsonException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            _log("Vérification impossible : " + ex.Message);
            return T("Page GitHub : vérification impossible : ", "GitHub page: check failed: ") + Readable(ex);
        }
        finally { Interlocked.Exchange(ref _running, 0); }
    }

    /// <summary>Cause lisible d'un échec (réseau, délai, réponse refusée).</summary>
    private static string Readable(Exception ex) => ex switch
    {
        TaskCanceledException => T("pas de réponse de GitHub (délai dépassé).", "no answer from GitHub (timeout)."),
        HttpRequestException { StatusCode: { } code } => T($"GitHub a répondu {(int)code} ({code}).", $"GitHub answered {(int)code} ({code})."),
        HttpRequestException h => T("GitHub injoignable (réseau, proxy ou pare-feu) : ", "GitHub unreachable (network, proxy or firewall): ") + h.Message,
        _ => ex.Message,
    };

    public Task<byte[]> Download(Uri url) => _http.GetByteArrayAsync(url);

    /// <summary>
    /// Téléchargement d'un fichier de la version, en signalant les octets reçus (fenêtre d'avancement). Pas de délai
    /// global : un exécutable de 120 Mo sur une connexion lente dépasse les 5 minutes du client ; seule une coupure
    /// de plus de 2 minutes sans aucun octet reçu arrête le téléchargement.
    /// </summary>
    public async Task<byte[]> Download(Uri url, Action<long> received)
    {
        using var headers = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var response = await _download.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, headers.Token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var buffer = new MemoryStream(response.Content.Headers.ContentLength is { } n and < int.MaxValue ? (int)n : 0);
        var chunk = new byte[81920];
        long done = 0;
        while (true)
        {
            using var stall = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            int read = await stream.ReadAsync(chunk, stall.Token);
            if (read == 0) break;
            buffer.Write(chunk, 0, read);
            done += read;
            received(done);
        }
        return buffer.ToArray();
    }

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
        _download.Dispose();
    }
}
