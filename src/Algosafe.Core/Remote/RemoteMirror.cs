using System.Text.Json;

namespace Algosafe.Core.Remote;

/// <summary>Bilan d'une synchronisation avec le stockage distant.</summary>
public sealed record MirrorResult(int Downloaded, int Uploaded, int DeletedHere, int DeletedThere, int Conflicts, List<string> Errors)
{
    public bool Changed => Downloaded + Uploaded + DeletedHere + DeletedThere + Conflicts > 0;
}

/// <summary>
/// Copie locale, fichier pour fichier, d'un dossier Algosafe gardé chez un fournisseur sans son application (WebDAV) :
/// le téléphone (et plus tard le PC) travaille sur cette copie avec le code habituel, puis les changements sont envoyés.
/// Tout est déjà chiffré : rien en clair ne passe par ici.
/// <para>
/// Comparaison à trois points (dernier état synchronisé, local, distant). Si les deux côtés ont changé, la version locale
/// est gardée sous un nom de copie en conflit (<c>&lt;identifiant&gt; (copie &lt;appareil&gt;).sec</c>), comme le ferait
/// l'application d'un fournisseur : Algosafe la range ensuite dans les versions précédentes (fichiers) ou la réunit
/// (journal de clés). Les écritures sont conditionnelles : rien n'écrase une version distante inconnue.
/// </para>
/// </summary>
public sealed class RemoteMirror(IRemoteStore store, string localRoot, string statePath, string deviceName)
{
    private sealed record Seen(string? ETag, long Length, long WriteTicks);

    /// <summary>Fichiers techniques jamais synchronisés (temporaires d'Algosafe).</summary>
    public static bool Excluded(string relativePath) =>
        relativePath.StartsWith(".algosafe/tmp/", StringComparison.OrdinalIgnoreCase)
        || relativePath.Equals(".algosafe/tmp", StringComparison.OrdinalIgnoreCase)
        || relativePath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    public string LocalRoot { get; } = localRoot;

    /// <summary>Nom de copie en conflit reconnu par <see cref="Files.CloudStorage.IsProviderCopy"/>.</summary>
    public string ConflictName(string path)
    {
        var dir = path.Contains('/') ? path[..(path.LastIndexOf('/') + 1)] : "";
        var leaf = path[dir.Length..];
        var dot = leaf.IndexOf('.', 1);
        var (stem, ext) = dot < 0 ? (leaf, "") : (leaf[..dot], leaf[dot..]);
        var device = new string(deviceName.Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray());
        if (device.Length == 0) device = "appareil";
        var name = $"{dir}{stem} (copie {device}){ext}";
        for (int i = 2; File.Exists(Local(name)); i++) name = $"{dir}{stem} (copie {device} {i}){ext}";
        return name;
    }

    private string Local(string rel) => Path.Combine(LocalRoot, rel.Replace('/', Path.DirectorySeparatorChar));

    public async Task<MirrorResult> SyncAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(LocalRoot);
        var state = LoadState();
        var errors = new List<string>();
        int down = 0, up = 0, delHere = 0, delThere = 0, conflicts = 0;

        // Distant : parcours dossier par dossier (beaucoup de serveurs refusent la profondeur infinie).
        var remote = new Dictionary<string, RemoteItem>(StringComparer.Ordinal);
        var remoteDirs = new HashSet<string>(StringComparer.Ordinal) { "" };
        var queue = new Queue<string>([""]);
        while (queue.Count > 0)
        {
            var dir = queue.Dequeue();
            foreach (var item in await store.ListAsync(dir, ct).ConfigureAwait(false))
            {
                if (Excluded(item.Path)) continue;
                if (item.IsDirectory) { if (remoteDirs.Add(item.Path)) queue.Enqueue(item.Path); }
                else remote[item.Path] = item with { ETag = item.ETag ?? $"lm:{item.Modified?.UtcTicks}:{item.Length}" };
            }
        }

        var local = new Dictionary<string, (long Length, long Ticks)>(StringComparer.Ordinal);
        foreach (var f in Directory.EnumerateFiles(LocalRoot, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(LocalRoot, f).Replace(Path.DirectorySeparatorChar, '/');
            if (Excluded(rel)) continue;
            var fi = new FileInfo(f);
            local[rel] = (fi.Length, fi.LastWriteTimeUtc.Ticks);
        }

        var touched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in remote.Keys.Union(local.Keys).Union(state.Keys).Order(StringComparer.Ordinal).ToList())
        {
            ct.ThrowIfCancellationRequested();
            state.TryGetValue(path, out var s);
            remote.TryGetValue(path, out var r);
            bool hasLocal = local.TryGetValue(path, out var l);
            bool remoteChanged = r is not null && (s is null || s.ETag != r.ETag);
            bool localChanged = hasLocal && (s is null || s.Length != l.Length || s.WriteTicks != l.Ticks);
            try
            {
                if (r is null && !hasLocal) { state.Remove(path); continue; }
                if (r is not null && hasLocal && s is null)
                {
                    // Présent des deux côtés sans historique (première synchronisation) : identiques ou conflit.
                    var tmp = await DownloadToTemp(path, ct).ConfigureAwait(false);
                    if (SameContent(tmp, Local(path))) { File.Delete(tmp); Remember(state, path, r.ETag); continue; }
                    File.Move(Local(path), Local(ConflictName(path)));
                    Install(tmp, path);
                    Remember(state, path, r.ETag);
                    conflicts++;
                    continue;
                }
                if (remoteChanged && localChanged)
                {
                    File.Move(Local(path), Local(ConflictName(path)));
                    await Download(path, r!, state, ct).ConfigureAwait(false);
                    conflicts++;
                    continue;
                }
                if (remoteChanged) { await Download(path, r!, state, ct).ConfigureAwait(false); down++; continue; }
                if (r is null && s is not null)
                {
                    // Supprimé chez le fournisseur.
                    if (hasLocal && localChanged) { await Upload(path, null, state, remoteDirs, touched, ct).ConfigureAwait(false); up++; }
                    else if (hasLocal) { File.Delete(Local(path)); state.Remove(path); delHere++; }
                    else state.Remove(path);
                    continue;
                }
                if (!hasLocal && s is not null)
                {
                    // Supprimé ici, inchangé chez le fournisseur.
                    await store.DeleteAsync(path, r!.ETag!.StartsWith("lm:", StringComparison.Ordinal) ? "" : r.ETag, ct).ConfigureAwait(false);
                    state.Remove(path);
                    delThere++;
                    continue;
                }
                if (localChanged)
                {
                    var expected = r is null ? null : r.ETag!.StartsWith("lm:", StringComparison.Ordinal) ? "" : r.ETag;
                    await Upload(path, expected, state, remoteDirs, touched, ct).ConfigureAwait(false);
                    up++;
                }
            }
            catch (RemoteConflictException)
            {
                // Écrit par un autre appareil pendant ce passage : la version locale devient une copie en conflit.
                try
                {
                    if (File.Exists(Local(path))) File.Move(Local(path), Local(ConflictName(path)));
                    state.Remove(path);
                    conflicts++;
                }
                catch (IOException ex) { errors.Add($"{path} : {ex.Message}"); }
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException)
            {
                if (ex is UnauthorizedAccessException) throw;
                errors.Add($"{path} : {ex.Message}");
            }
        }

        // Étiquettes non renvoyées par le serveur à l'envoi : relues dans les dossiers touchés.
        foreach (var dir in touched)
        {
            foreach (var item in await store.ListAsync(dir, ct).ConfigureAwait(false))
                if (!item.IsDirectory && state.TryGetValue(item.Path, out var s) && s.ETag is null)
                    state[item.Path] = s with { ETag = item.ETag ?? $"lm:{item.Modified?.UtcTicks}:{item.Length}" };
        }
        SaveState(state);
        return new MirrorResult(down, up, delHere, delThere, conflicts, errors);
    }

    private async Task Download(string path, RemoteItem r, Dictionary<string, Seen> state, CancellationToken ct)
    {
        var tmp = await DownloadToTemp(path, ct).ConfigureAwait(false);
        Install(tmp, path);
        Remember(state, path, r.ETag);
    }

    private async Task<string> DownloadToTemp(string path, CancellationToken ct)
    {
        var dir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(statePath))!, "telechargements");
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".part");
        try
        {
            await using var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write);
            await store.DownloadAsync(path, fs, ct).ConfigureAwait(false);
        }
        catch { File.Delete(tmp); throw; }
        return tmp;
    }

    private void Install(string tmp, string path)
    {
        var target = Local(path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(tmp, target, overwrite: true);
    }

    private async Task Upload(string path, string? expectedETag, Dictionary<string, Seen> state, HashSet<string> remoteDirs,
        HashSet<string> touched, CancellationToken ct)
    {
        var parent = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
        await EnsureDirectory(parent, remoteDirs, ct).ConfigureAwait(false);
        string? etag;
        await using (var fs = new FileStream(Local(path), FileMode.Open, FileAccess.Read, FileShare.Read))
            etag = await store.UploadAsync(path, fs, expectedETag, ct).ConfigureAwait(false);
        Remember(state, path, etag);
        if (etag is null) touched.Add(parent);
    }

    private async Task EnsureDirectory(string dir, HashSet<string> remoteDirs, CancellationToken ct)
    {
        if (dir.Length == 0 || remoteDirs.Contains(dir)) return;
        var parent = dir.Contains('/') ? dir[..dir.LastIndexOf('/')] : "";
        await EnsureDirectory(parent, remoteDirs, ct).ConfigureAwait(false);
        await store.CreateDirectoryAsync(dir, ct).ConfigureAwait(false);
        remoteDirs.Add(dir);
    }

    private void Remember(Dictionary<string, Seen> state, string path, string? etag)
    {
        var fi = new FileInfo(Local(path));
        state[path] = new Seen(etag, fi.Length, fi.LastWriteTimeUtc.Ticks);
    }

    private static bool SameContent(string a, string b)
    {
        var fa = new FileInfo(a);
        var fb = new FileInfo(b);
        if (fa.Length != fb.Length) return false;
        return Crypto.Primitives.Sha256(File.ReadAllBytes(a)).AsSpan().SequenceEqual(Crypto.Primitives.Sha256(File.ReadAllBytes(b)));
    }

    private Dictionary<string, Seen> LoadState()
    {
        try
        {
            if (File.Exists(statePath))
                return JsonSerializer.Deserialize<Dictionary<string, Seen>>(File.ReadAllBytes(statePath)) ?? new(StringComparer.Ordinal);
        }
        catch (JsonException) { } // état illisible : tout est recomparé (aucune perte, au pire des copies en conflit)
        return new(StringComparer.Ordinal);
    }

    private void SaveState(Dictionary<string, Seen> state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(statePath))!);
        var tmp = statePath + ".tmp";
        File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(state));
        File.Move(tmp, statePath, overwrite: true);
    }
}
