using System.Net;
using Algosafe.Core.Remote;

namespace Algosafe.Tests;

/// <summary>Revue du 24/12 : situations où la synchronisation avec un stockage en ligne pouvait perdre ou écarter un fichier.</summary>
public class RemoteMirrorSafetyTests
{
    private const string Id = "3f2a9c1e-5b7d-4e8a-9c21-7d4e5f6a8b90";

    /// <summary>Stockage simulé avec des étiquettes faibles ou sans étiquette, et une action pendant un envoi ou une réception.</summary>
    private sealed class Store(FakeRemoteStore inner) : IRemoteStore
    {
        public Func<string?, string?> Tag { get; set; } = t => t;
        public Action<string>? During { get; set; }
        public Func<string, Exception?>? Fail { get; set; }
        public List<RemoteItem> Extra { get; } = [];
        public List<string?> Conditions { get; } = [];

        public async Task<IReadOnlyList<RemoteItem>> ListAsync(string directory, CancellationToken ct = default) =>
            [.. (await inner.ListAsync(directory, ct)).Select(i => i with { ETag = Tag(i.ETag) }), .. directory.Length == 0 ? Extra : []];

        public async Task<string?> DownloadAsync(string path, Stream destination, CancellationToken ct = default)
        {
            During?.Invoke(path);
            return await inner.DownloadAsync(path, destination, ct);
        }

        public async Task<string?> UploadAsync(string path, Stream content, string? expectedETag, CancellationToken ct = default)
        {
            Conditions.Add(expectedETag);
            if (Fail?.Invoke(path) is { } ex) throw ex;
            var ms = new MemoryStream();
            await content.CopyToAsync(ms, ct);
            During?.Invoke(path);
            ms.Position = 0;
            // Comme un vrai serveur : une étiquette faible ne satisfait jamais If-Match.
            if (expectedETag?.StartsWith("W/", StringComparison.Ordinal) == true) throw new RemoteConflictException(path);
            return Tag(await inner.UploadAsync(path, ms, expectedETag, ct));
        }

        public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => inner.CreateDirectoryAsync(path, ct);
        public Task DeleteAsync(string path, string? expectedETag, CancellationToken ct = default) => inner.DeleteAsync(path, expectedETag, ct);
    }

    private readonly FakeRemoteStore _remote = new();
    private readonly Store _store;
    private readonly string _local = TestData.TempDir();
    private readonly RemoteMirror _mirror;

    public RemoteMirrorSafetyTests()
    {
        _store = new Store(_remote);
        _mirror = new RemoteMirror(_store, _local, Path.Combine(TestData.TempDir(), "etat.json"), "Tel");
    }

    private string L(string rel) => Path.Combine(_local, rel.Replace('/', Path.DirectorySeparatorChar));
    private void Write(string rel, string text) => File.WriteAllText(L(rel), text);
    private string[] Here() => Directory.GetFiles(_local).Select(f => Path.GetFileName(f)).ToArray();

    [Fact]
    public async Task EmptyLookingStorageDeletesNothingHere()
    {
        _remote.Put($"{Id}.sec", "v1");
        await _mirror.SyncAsync();
        var saved = _remote.Files.ToDictionary();
        _remote.Files.Clear();
        await Assert.ThrowsAsync<IOException>(() => _mirror.SyncAsync());
        Assert.Equal([$"{Id}.sec"], Here());
        foreach (var f in saved) _remote.Files[f.Key] = f.Value;
        Assert.False((await _mirror.SyncAsync()).Changed);
    }

    [Fact]
    public async Task ErasedLocalCopyIsFetchedAgainInsteadOfEmptyingTheStorage()
    {
        _remote.Put($"{Id}.sec", "v1");
        _remote.Put(".algosafe/journal/000001.json", "j1");
        await _mirror.SyncAsync();
        Directory.Delete(_local, recursive: true);
        var r = await _mirror.SyncAsync();
        Assert.Equal((2, 0), (r.Downloaded, r.DeletedThere));
        Assert.Equal(2, _remote.Files.Count);
    }

    [Theory]
    [InlineData("../../evade.sec")]
    [InlineData("..\\..\\evade.sec")]
    [InlineData("C:evade.sec")]
    [InlineData("sous/../../evade.sec")]
    [InlineData("a.sec:flux")]
    public async Task NamesLeavingTheLocalCopyAreRefused(string name)
    {
        _remote.Put($"{Id}.sec", "v1");
        _store.Extra.Add(new RemoteItem(name, false, "\"x\"", 3, null));
        var r = await _mirror.SyncAsync();
        Assert.Single(r.Errors);
        Assert.Equal(1, r.Downloaded);
        Assert.True(RemoteMirror.SafePath(".algosafe/journal/000001.json"));
        Assert.True(RemoteMirror.SafePath($"{Id} (copie Tel 2).sec"));
    }

    [Fact]
    public async Task WeakETagsDoNotTurnEveryChangeIntoAConflict()
    {
        _store.Tag = t => t is null ? null : "W/" + t;
        _remote.Put($"{Id}.sec", "v1");
        await _mirror.SyncAsync();
        Write($"{Id}.sec", "v2-ici");
        var r = await _mirror.SyncAsync();
        Assert.Equal((1, 0), (r.Uploaded, r.Conflicts));
        Assert.Equal("v2-ici", _remote.Text($"{Id}.sec"));
    }

    [Fact]
    public async Task VersionSavedDuringTheUploadIsSentNext()
    {
        Write($"{Id}.sec", "v1");
        _store.During = p =>
        {
            _store.During = null;
            // Comme SecureFolder : l'ancienne version est rangée, puis la nouvelle posée (Windows refuse d'écraser un fichier en cours de lecture).
            File.Move(L(p), Path.Combine(TestData.TempDir(), "ancienne"));
            Write(p, "version 2");
        };
        await _mirror.SyncAsync();
        Assert.Equal("v1", _remote.Text($"{Id}.sec"));
        Assert.Equal(1, (await _mirror.SyncAsync()).Uploaded);
        Assert.Equal("version 2", _remote.Text($"{Id}.sec"));
    }

    [Fact]
    public async Task VersionSavedDuringTheDownloadIsNotOverwritten()
    {
        _remote.Put($"{Id}.sec", "v1");
        await _mirror.SyncAsync();
        _remote.Put($"{Id}.sec", "v2-distant");
        _store.During = p => { _store.During = null; Write(p, "v2-ici, enregistré pendant la réception"); };
        await _mirror.SyncAsync();
        Assert.Equal("v2-ici, enregistré pendant la réception", File.ReadAllText(L($"{Id}.sec")));
        Assert.Equal(1, (await _mirror.SyncAsync()).Conflicts);
        Assert.Equal(2, Here().Length); // les deux versions sont là
    }

    [Fact]
    public async Task ChangeSentByAnotherDeviceDuringThePassArrivesAtOnce()
    {
        _remote.Put($"{Id}.sec", "v1");
        await _mirror.SyncAsync();
        Write($"{Id}.sec", "v2-ici");
        _store.During = p => { _store.During = null; _remote.Put(p, "v2-ailleurs"); };
        Assert.Equal(1, (await _mirror.SyncAsync()).Conflicts);
        Assert.Equal("v2-ailleurs", File.ReadAllText(L($"{Id}.sec"))); // le fichier ne manque pas en attendant
        Assert.Equal(2, Here().Length);
    }

    [Fact]
    public async Task InterruptedPassDoesNotCreateConflicts()
    {
        Write("a.sec", "a1");
        Write("b.sec", "b1");
        await _mirror.SyncAsync();
        Write("a.sec", "a2 modifié");
        Write("b.sec", "b2 modifié");
        _store.Fail = p => p == "b.sec" ? new OperationCanceledException() : null;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _mirror.SyncAsync());
        _store.Fail = null;
        var r = await _mirror.SyncAsync();
        Assert.Equal((1, 0), (r.Uploaded, r.Conflicts));
    }

    [Fact]
    public async Task RefusalForOneFileDoesNotStopTheOthers()
    {
        Write("a.sec", "a");
        Write("b.sec", "b");
        _store.Fail = p => p == "a.sec" ? new UnauthorizedAccessException("lecture seule") : null;
        var r = await _mirror.SyncAsync();
        Assert.Equal(1, r.Uploaded);
        Assert.Single(r.Errors);
    }

    [Fact]
    public void UnreadableOrIncompleteAnswersAreErrorsNotDeletions()
    {
        var root = new Uri("https://nuage.example.org/dav/");
        Assert.Throws<IOException>(() => WebDavStore.ParseMultistatus("<html><body>Connexion<br></body></html>", root, root));
        Assert.Throws<IOException>(() => WebDavStore.ParseMultistatus("<html><body>Connexion</body></html>", root, root));
        Assert.Throws<IOException>(() => WebDavStore.ParseMultistatus(
            "<d:multistatus xmlns:d=\"DAV:\"><d:response><d:href>/dav/sous/</d:href><d:propstat><d:prop><d:resourcetype/></d:prop><d:status>HTTP/1.1 503 Service Unavailable</d:status></d:propstat></d:response></d:multistatus>",
            root, root));
    }

    private sealed class SlowHandler(TimeSpan perBlock, int blocks) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Content is not null) await request.Content.CopyToAsync(Stream.Null, ct);
            else for (int i = 0; i < blocks; i++) await Task.Delay(perBlock, ct);
            return new HttpResponseMessage(HttpStatusCode.Created);
        }
    }

    private sealed class SlowStream(TimeSpan perBlock, int blocks) : MemoryStream
    {
        private int _left = blocks;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_left-- <= 0) return 0;
            await Task.Delay(perBlock, ct);
            return Math.Min(10, buffer.Length);
        }
    }

    [Fact]
    public async Task SlowUploadGoesOnButSilentServerIsGivenUp()
    {
        using var handler = new SlowHandler(TimeSpan.FromSeconds(30), 1);
        using var dav = new WebDavStore(new Uri("https://nuage.example.org/dav/"), "claire", "secret", handler) { IdleTimeout = TimeSpan.FromSeconds(3) };
        await dav.UploadAsync("gros.sec", new SlowStream(TimeSpan.FromMilliseconds(250), 16), null); // 4 s en tout, jamais 3 s sans rien, même sur une machine chargée
        await Assert.ThrowsAsync<IOException>(() => dav.ListAsync("sous"));
    }

    [Fact]
    public async Task ConflictOnASubfolderNameLeavesNoStrayCopy()
    {
        Directory.CreateDirectory(L(Id));
        Write($"{Id}/.algosafe-dossier", "nom 1");
        await _mirror.SyncAsync();
        Write($"{Id}/.algosafe-dossier", "nom d'ici");
        _remote.Put($"{Id}/.algosafe-dossier", "nom d'ailleurs");
        await _mirror.SyncAsync();
        Assert.Equal("nom d'ailleurs", File.ReadAllText(Assert.Single(Directory.GetFiles(L(Id)))));
    }
}
