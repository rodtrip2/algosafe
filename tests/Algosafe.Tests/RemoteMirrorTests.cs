using System.Net;
using System.Text;
using Algosafe.Core.Files;
using Algosafe.Core.Remote;

namespace Algosafe.Tests;

/// <summary>Stockage distant simulé par un dossier : étiquette = compteur de versions.</summary>
internal sealed class FakeRemoteStore : IRemoteStore
{
    public readonly Dictionary<string, (byte[] Data, string ETag)> Files = new(StringComparer.Ordinal);
    public readonly HashSet<string> Dirs = new(StringComparer.Ordinal);
    private int _n;
    public bool GiveETagOnUpload { get; set; } = true;

    public void Put(string path, string text) => Files[path] = (Encoding.UTF8.GetBytes(text), $"\"{++_n}\"");
    public string Text(string path) => Encoding.UTF8.GetString(Files[path].Data);

    public Task<IReadOnlyList<RemoteItem>> ListAsync(string directory, CancellationToken ct = default)
    {
        var prefix = directory.Length == 0 ? "" : directory + "/";
        var items = new List<RemoteItem>();
        foreach (var (p, f) in Files)
            if (p.StartsWith(prefix, StringComparison.Ordinal) && !p[prefix.Length..].Contains('/'))
                items.Add(new RemoteItem(p, false, f.ETag, f.Data.Length, null));
        foreach (var p in Files.Keys.Concat(Dirs))
        {
            if (!p.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var rest = p[prefix.Length..];
            if (rest.Contains('/')) items.Add(new RemoteItem(prefix + rest[..rest.IndexOf('/')], true, null, 0, null));
            else if (Dirs.Contains(p)) items.Add(new RemoteItem(p, true, null, 0, null));
        }
        return Task.FromResult<IReadOnlyList<RemoteItem>>(items.DistinctBy(i => i.Path).ToList());
    }

    public async Task<string?> DownloadAsync(string path, Stream destination, CancellationToken ct = default)
    {
        await destination.WriteAsync(Files[path].Data, ct);
        return Files[path].ETag;
    }

    public async Task<string?> UploadAsync(string path, Stream content, string? expectedETag, CancellationToken ct = default)
    {
        bool exists = Files.TryGetValue(path, out var cur);
        if (expectedETag is null && exists) throw new RemoteConflictException(path);
        if (!string.IsNullOrEmpty(expectedETag) && (!exists || cur.ETag != expectedETag)) throw new RemoteConflictException(path);
        var ms = new MemoryStream();
        await content.CopyToAsync(ms, ct);
        var etag = $"\"{++_n}\"";
        Files[path] = (ms.ToArray(), etag);
        return GiveETagOnUpload ? etag : null;
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) { Dirs.Add(path); return Task.CompletedTask; }

    public Task DeleteAsync(string path, string? expectedETag, CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(expectedETag) && Files.TryGetValue(path, out var cur) && cur.ETag != expectedETag) throw new RemoteConflictException(path);
        Files.Remove(path);
        return Task.CompletedTask;
    }
}

public class RemoteMirrorTests
{
    private readonly FakeRemoteStore _remote = new();
    private readonly string _local = TestData.TempDir();
    private readonly RemoteMirror _mirror;
    private const string Id = "3f2a9c1e-5b7d-4e8a-9c21-7d4e5f6a8b90";

    public RemoteMirrorTests() =>
        _mirror = new RemoteMirror(_remote, _local, Path.Combine(TestData.TempDir(), "etat.json"), "Tel de Claire");

    private string L(string rel) => Path.Combine(_local, rel.Replace('/', Path.DirectorySeparatorChar));
    private void Write(string rel, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(L(rel))!);
        File.WriteAllText(L(rel), text);
    }

    [Fact]
    public async Task ChangesGoBothWays()
    {
        _remote.Put($"{Id}.sec", "v1");
        _remote.Put(".algosafe/journal/000001.json", "j1");
        var r = await _mirror.SyncAsync();
        Assert.Equal(2, r.Downloaded);
        Assert.Equal("j1", File.ReadAllText(L(".algosafe/journal/000001.json")));

        // Ici : nouveau fichier dans un sous-dossier ; là-bas : nouvelle version.
        Write("sous/b.sec", "b");
        _remote.Put($"{Id}.sec", "v2-distant");
        r = await _mirror.SyncAsync();
        Assert.Equal(1, r.Uploaded);
        Assert.Equal(1, r.Downloaded);
        Assert.Contains("sous", _remote.Dirs);
        Assert.Equal("b", _remote.Text("sous/b.sec"));
        Assert.Equal("v2-distant", File.ReadAllText(L($"{Id}.sec")));

        // Rien n'a changé : rien ne bouge.
        Assert.False((await _mirror.SyncAsync()).Changed);

        // Suppressions dans les deux sens.
        File.Delete(L("sous/b.sec"));
        _remote.Files.Remove(".algosafe/journal/000001.json");
        r = await _mirror.SyncAsync();
        Assert.Equal(1, r.DeletedThere);
        Assert.Equal(1, r.DeletedHere);
        Assert.False(_remote.Files.ContainsKey("sous/b.sec"));
        Assert.False(File.Exists(L(".algosafe/journal/000001.json")));
    }

    [Fact]
    public async Task BothChangedKeepsALocalConflictCopyRecognisedByAlgosafe()
    {
        _remote.Put($"{Id}.sec", "v1");
        await _mirror.SyncAsync();
        Write($"{Id}.sec", "v2-telephone");
        _remote.Put($"{Id}.sec", "v2-pc");
        var r = await _mirror.SyncAsync();
        Assert.Equal(1, r.Conflicts);
        Assert.Equal("v2-pc", File.ReadAllText(L($"{Id}.sec")));
        var copy = Directory.GetFiles(_local).Select(Path.GetFileName).Single(n => n != $"{Id}.sec")!;
        Assert.True(CloudStorage.IsProviderCopy(copy, out var stem));
        Assert.Equal(Id, stem);
        // Au passage suivant, la copie part chez le fournisseur comme les autres fichiers.
        Assert.Equal(1, (await _mirror.SyncAsync()).Uploaded);
    }

    [Fact]
    public async Task SameJournalEntryWrittenOnBothSidesBecomesACopy()
    {
        _remote.Put(".algosafe/journal/000001.json", "j1");
        await _mirror.SyncAsync();
        Write(".algosafe/journal/000002.json", "j2-telephone");
        _remote.Put(".algosafe/journal/000002.json", "j2-pc");
        var r = await _mirror.SyncAsync();
        Assert.Equal(1, r.Conflicts);
        Assert.Equal("j2-pc", File.ReadAllText(L(".algosafe/journal/000002.json")));
        Assert.Single(Directory.GetFiles(L(".algosafe/journal")), f => CloudStorage.IsProviderCopy(Path.GetFileName(f), out _));
    }

    [Fact]
    public async Task TemporaryFilesStayHereAndMissingETagsAreReadBack()
    {
        _remote.GiveETagOnUpload = false;
        Write(".algosafe/tmp/x.tmp", "temporaire");
        Write($"{Id}.sec", "v1");
        var r = await _mirror.SyncAsync();
        Assert.Equal(1, r.Uploaded);
        Assert.False(_remote.Files.ContainsKey(".algosafe/tmp/x.tmp"));
        Assert.False((await _mirror.SyncAsync()).Changed); // l'étiquette relue évite de retélécharger
    }

    [Fact]
    public void MultistatusIsParsed()
    {
        const string xml = """
            <?xml version="1.0"?>
            <d:multistatus xmlns:d="DAV:">
              <d:response><d:href>/dav/Compta/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>
              <d:response><d:href>/dav/Compta/.algosafe/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>
              <d:response><d:href>/dav/Compta/3f2a9c1e-5b7d-4e8a-9c21-7d4e5f6a8b90.sec</d:href><d:propstat><d:prop><d:resourcetype/><d:getetag>"abc"</d:getetag><d:getcontentlength>1234</d:getcontentlength><d:getlastmodified>Sat, 05 Dec 2026 19:00:00 GMT</d:getlastmodified></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>
              <d:response><d:href>/dav/Compta/Mon%20dossier/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>
            </d:multistatus>
            """;
        var root = new Uri("https://nuage.example.org/dav/Compta/");
        var items = WebDavStore.ParseMultistatus(xml, root, root);
        Assert.Equal(3, items.Count);
        var f = items.Single(i => !i.IsDirectory);
        Assert.Equal($"{Id}.sec", f.Path);
        Assert.Equal("\"abc\"", f.ETag);
        Assert.Equal(1234, f.Length);
        Assert.Contains(items, i => i.IsDirectory && i.Path == "Mon dossier");
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly List<HttpRequestMessage> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    [Fact]
    public async Task WebDavWritesAreConditional()
    {
        var handler = new Handler(r => new HttpResponseMessage(r.Headers.Contains("If-Match") ? HttpStatusCode.PreconditionFailed : HttpStatusCode.Created));
        using var dav = new WebDavStore(new Uri("https://nuage.example.org/dav/Compta"), "claire", "mot-de-passe-appli", handler);
        await dav.UploadAsync("sous dossier/a.sec", new MemoryStream([1]), null);
        var put = handler.Requests[^1];
        Assert.Equal("*", put.Headers.GetValues("If-None-Match").Single());
        Assert.Equal("https://nuage.example.org/dav/Compta/sous%20dossier/a.sec", put.RequestUri!.AbsoluteUri);
        Assert.Equal("Basic", put.Headers.Authorization!.Scheme);
        await Assert.ThrowsAsync<RemoteConflictException>(() => dav.UploadAsync("a.sec", new MemoryStream([1]), "\"abc\""));
        Assert.Throws<ArgumentException>(() => new WebDavStore(new Uri("http://nuage.example.org/dav/"), "u", "p"));
    }
}
