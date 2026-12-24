using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace Algosafe.Core.Remote;

/// <summary>
/// Client WebDAV minimal (RFC 4918) : PROPFIND profondeur 1, GET, PUT conditionnel (If-Match / If-None-Match), MKCOL,
/// DELETE. Adresse de base = le dossier Algosafe chez le fournisseur, par exemple
/// <c>https://kDrive.infomaniak.com/…/Algosafe/Compta/</c> ou <c>https://nuage.example.org/remote.php/dav/files/claire/Compta/</c>.
/// Connexion par mot de passe d'application (jamais le mot de passe principal du compte).
/// </summary>
public sealed class WebDavStore : IRemoteStore, IDisposable
{
    private static readonly XNamespace Dav = "DAV:";
    private readonly HttpClient _http;
    private readonly Uri _base;
    private readonly bool _ownsClient;

    public WebDavStore(Uri baseUri, string user, string appPassword, HttpMessageHandler? handler = null)
    {
        if (baseUri.Scheme != Uri.UriSchemeHttps && !baseUri.IsLoopback)
            throw new ArgumentException(Text.Lang.T("Adresse WebDAV en https:// obligatoire.", "The WebDAV address must use https://."), nameof(baseUri));
        _base = baseUri.AbsoluteUri.EndsWith('/') ? baseUri : new Uri(baseUri.AbsoluteUri + "/");
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _ownsClient = true;
        _http.Timeout = Timeout.InfiniteTimeSpan; // délai d'inactivité par requête, voir Within : un gros fichier peut prendre des heures
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{appPassword}")));
    }

    public Uri BaseUri => _base;

    /// <summary>
    /// Durée sans aucun octet échangé au-delà de laquelle une requête est abandonnée. Un délai sur la requête entière
    /// empêchait d'envoyer un gros fichier par une connexion lente, et arrêtait chaque fois tout le reste.
    /// </summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Exécute une requête, abandonnée (IOException) après <see cref="IdleTimeout"/> sans appel à « alive ».</summary>
    private async Task<T> Within<T>(string path, Func<CancellationToken, Action, Task<T>> request, CancellationToken ct)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(IdleTimeout);
        try { return await request(idle.Token, () => idle.CancelAfter(IdleTimeout)).ConfigureAwait(false); }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        { throw new IOException(Text.Lang.T($"WebDAV : le serveur ne répond plus (« {path} »).", $"WebDAV: the server stopped responding (\"{path}\")."), ex); }
    }

    /// <summary>Le dossier de l'adresse de base existe-t-il chez le fournisseur ?</summary>
    public Task<bool> ExistsAsync(CancellationToken ct = default) => Within("", async (token, _) =>
    {
        using var req = new HttpRequestMessage(new HttpMethod("PROPFIND"), _base);
        req.Headers.Add("Depth", "0");
        using var resp = await _http.SendAsync(req, token).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) return false;
        Ensure(resp, _base.AbsolutePath);
        return true;
    }, ct);

    private Uri UriOf(string path, bool directory = false)
    {
        var escaped = string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
        if (directory && escaped.Length > 0) escaped += "/";
        return new Uri(_base, escaped);
    }

    public Task<IReadOnlyList<RemoteItem>> ListAsync(string directory, CancellationToken ct = default) => Within<IReadOnlyList<RemoteItem>>(directory, async (token, _) =>
    {
        var dirUri = UriOf(directory, directory.Length > 0);
        using var req = new HttpRequestMessage(new HttpMethod("PROPFIND"), dirUri)
        {
            Content = new StringContent("""<?xml version="1.0" encoding="utf-8"?><d:propfind xmlns:d="DAV:"><d:prop><d:resourcetype/><d:getetag/><d:getcontentlength/><d:getlastmodified/></d:prop></d:propfind>""",
                Encoding.UTF8, "application/xml"),
        };
        req.Headers.Add("Depth", "1");
        using var resp = await _http.SendAsync(req, token).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) return [];
        Ensure(resp, directory);
        var xml = await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        return ParseMultistatus(xml, _base, dirUri);
    }, ct);

    /// <summary>Lit une réponse PROPFIND : éléments directement sous <paramref name="dirUri"/>, chemins relatifs à <paramref name="baseUri"/>.</summary>
    /// <exception cref="IOException">Réponse illisible (page de connexion d'un proxy…) ou incomplète.</exception>
    public static IReadOnlyList<RemoteItem> ParseMultistatus(string xml, Uri baseUri, Uri dirUri)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch (System.Xml.XmlException ex)
        { throw new IOException(Text.Lang.T("WebDAV : réponse illisible du serveur (page de connexion ou adresse qui n'est pas WebDAV ?).", "WebDAV: unreadable server response (sign-in page, or not a WebDAV address?)."), ex); }
        if (doc.Root?.Name != Dav + "multistatus")
            throw new IOException(Text.Lang.T("WebDAV : l'adresse n'a pas répondu comme un stockage WebDAV.", "WebDAV: the address did not answer like a WebDAV storage."));
        var basePath = Uri.UnescapeDataString(baseUri.AbsolutePath).TrimEnd('/');
        var dirPath = Uri.UnescapeDataString(dirUri.AbsolutePath).TrimEnd('/');
        var items = new List<RemoteItem>();
        foreach (var r in doc.Descendants(Dav + "response"))
        {
            var href = r.Element(Dav + "href")?.Value;
            if (href is null) continue;
            var abs = Uri.UnescapeDataString(new Uri(baseUri, href).AbsolutePath).TrimEnd('/');
            if (abs == dirPath || !abs.StartsWith(basePath + "/", StringComparison.Ordinal)) continue;
            var rel = abs[(basePath.Length + 1)..];
            var prop = r.Elements(Dav + "propstat")
                .Where(p => (p.Element(Dav + "status")?.Value ?? "").Contains(" 200", StringComparison.Ordinal))
                .Select(p => p.Element(Dav + "prop")).FirstOrDefault(p => p is not null);
            if (prop is null)
            {
                // Élément listé sans ses propriétés (erreur passagère du serveur) : on ne sait même pas si c'est un dossier.
                // L'ignorer ferait prendre tout son contenu pour supprimé.
                if ((r.Element(Dav + "status")?.Value ?? "").Contains(" 404", StringComparison.Ordinal)) continue;
                throw new IOException(Text.Lang.T($"WebDAV : réponse incomplète du serveur pour « {rel} ».", $"WebDAV: incomplete server response for \"{rel}\"."));
            }
            bool isDir = prop.Element(Dav + "resourcetype")?.Element(Dav + "collection") is not null;
            long.TryParse(prop.Element(Dav + "getcontentlength")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var length);
            DateTimeOffset? modified = DateTimeOffset.TryParse(prop.Element(Dav + "getlastmodified")?.Value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var m) ? m : null;
            var etag = prop.Element(Dav + "getetag")?.Value;
            items.Add(new RemoteItem(rel, isDir, string.IsNullOrEmpty(etag) ? null : etag, length, modified));
        }
        return items;
    }

    public Task<string?> DownloadAsync(string path, Stream destination, CancellationToken ct = default) => Within(path, async (token, alive) =>
    {
        using var resp = await _http.GetAsync(UriOf(path), HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        Ensure(resp, path);
        await using var body = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[1 << 16];
        int n;
        while ((n = await body.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            alive();
            await destination.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
        }
        return resp.Headers.ETag?.ToString();
    }, ct);

    public Task<string?> UploadAsync(string path, Stream content, string? expectedETag, CancellationToken ct = default) => Within(path, async (token, alive) =>
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, UriOf(path)) { Content = new WatchedContent(content, alive) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (expectedETag is null) req.Headers.TryAddWithoutValidation("If-None-Match", "*");
        else if (expectedETag.Length > 0) req.Headers.TryAddWithoutValidation("If-Match", expectedETag);
        using var resp = await _http.SendAsync(req, token).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.PreconditionFailed) throw new RemoteConflictException(path);
        Ensure(resp, path);
        return resp.Headers.ETag?.ToString();
    }, ct);

    /// <summary>Corps d'un envoi, qui signale chaque bloc parti.</summary>
    private sealed class WatchedContent(Stream content, Action alive) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            var buffer = new byte[1 << 16];
            int n;
            while ((n = await content.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await stream.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                alive();
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = content.CanSeek ? content.Length - content.Position : 0;
            return content.CanSeek;
        }
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => Within(path, async (token, _) =>
    {
        using var req = new HttpRequestMessage(new HttpMethod("MKCOL"), UriOf(path, true));
        using var resp = await _http.SendAsync(req, token).ConfigureAwait(false);
        if (resp.StatusCode != HttpStatusCode.MethodNotAllowed) Ensure(resp, path); // 405 : existe déjà
        return true;
    }, ct);

    public Task DeleteAsync(string path, string? expectedETag, CancellationToken ct = default) => Within(path, async (token, _) =>
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, UriOf(path, expectedETag is null));
        if (!string.IsNullOrEmpty(expectedETag)) req.Headers.TryAddWithoutValidation("If-Match", expectedETag);
        using var resp = await _http.SendAsync(req, token).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) return true;
        if (resp.StatusCode == HttpStatusCode.PreconditionFailed) throw new RemoteConflictException(path);
        Ensure(resp, path);
        return true;
    }, ct);

    private static void Ensure(HttpResponseMessage resp, string path)
    {
        if (resp.IsSuccessStatusCode || (int)resp.StatusCode == 207) return;
        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new UnauthorizedAccessException(Text.Lang.T("Accès WebDAV refusé : vérifiez l'identifiant et le mot de passe d'application.",
                "WebDAV access refused: check the user name and app password."));
        throw new IOException(Text.Lang.T($"WebDAV : {(int)resp.StatusCode} {resp.ReasonPhrase} pour « {path} ».",
            $"WebDAV: {(int)resp.StatusCode} {resp.ReasonPhrase} for \"{path}\"."));
    }

    public void Dispose() { if (_ownsClient) _http.Dispose(); }
}
