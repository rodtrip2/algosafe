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
        _http.Timeout = TimeSpan.FromMinutes(10);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{appPassword}")));
    }

    public Uri BaseUri => _base;

    private Uri UriOf(string path, bool directory = false)
    {
        var escaped = string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
        if (directory && escaped.Length > 0) escaped += "/";
        return new Uri(_base, escaped);
    }

    public async Task<IReadOnlyList<RemoteItem>> ListAsync(string directory, CancellationToken ct = default)
    {
        var dirUri = UriOf(directory, directory.Length > 0);
        using var req = new HttpRequestMessage(new HttpMethod("PROPFIND"), dirUri)
        {
            Content = new StringContent("""<?xml version="1.0" encoding="utf-8"?><d:propfind xmlns:d="DAV:"><d:prop><d:resourcetype/><d:getetag/><d:getcontentlength/><d:getlastmodified/></d:prop></d:propfind>""",
                Encoding.UTF8, "application/xml"),
        };
        req.Headers.Add("Depth", "1");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) return [];
        Ensure(resp, directory);
        var xml = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseMultistatus(xml, _base, dirUri);
    }

    /// <summary>Lit une réponse PROPFIND : éléments directement sous <paramref name="dirUri"/>, chemins relatifs à <paramref name="baseUri"/>.</summary>
    public static IReadOnlyList<RemoteItem> ParseMultistatus(string xml, Uri baseUri, Uri dirUri)
    {
        var doc = XDocument.Parse(xml);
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
            bool isDir = prop?.Element(Dav + "resourcetype")?.Element(Dav + "collection") is not null;
            long.TryParse(prop?.Element(Dav + "getcontentlength")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var length);
            DateTimeOffset? modified = DateTimeOffset.TryParse(prop?.Element(Dav + "getlastmodified")?.Value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var m) ? m : null;
            var etag = prop?.Element(Dav + "getetag")?.Value;
            items.Add(new RemoteItem(rel, isDir, string.IsNullOrEmpty(etag) ? null : etag, length, modified));
        }
        return items;
    }

    public async Task<string?> DownloadAsync(string path, Stream destination, CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync(UriOf(path), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        Ensure(resp, path);
        await resp.Content.CopyToAsync(destination, ct).ConfigureAwait(false);
        return resp.Headers.ETag?.ToString();
    }

    public async Task<string?> UploadAsync(string path, Stream content, string? expectedETag, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, UriOf(path)) { Content = new StreamContent(content) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (expectedETag is null) req.Headers.TryAddWithoutValidation("If-None-Match", "*");
        else if (expectedETag.Length > 0) req.Headers.TryAddWithoutValidation("If-Match", expectedETag);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.PreconditionFailed) throw new RemoteConflictException(path);
        Ensure(resp, path);
        return resp.Headers.ETag?.ToString();
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(new HttpMethod("MKCOL"), UriOf(path, true));
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.MethodNotAllowed) return; // existe déjà
        Ensure(resp, path);
    }

    public async Task DeleteAsync(string path, string? expectedETag, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, UriOf(path, expectedETag is null));
        if (!string.IsNullOrEmpty(expectedETag)) req.Headers.TryAddWithoutValidation("If-Match", expectedETag);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) return;
        if (resp.StatusCode == HttpStatusCode.PreconditionFailed) throw new RemoteConflictException(path);
        Ensure(resp, path);
    }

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
