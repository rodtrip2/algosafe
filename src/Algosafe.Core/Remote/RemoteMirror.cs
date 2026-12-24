using System.Security.Cryptography;
using System.Text.Json;
using static Algosafe.Core.Text.Lang;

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
/// <para>
/// Un stockage distant qui paraît soudain vide (dossier renommé, disque externe du serveur non monté) et une copie locale
/// effacée ne sont jamais pris pour des suppressions. Les noms donnés par le serveur ne sont pas de confiance : un chemin
/// qui sortirait de la copie est ignoré.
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

    /// <summary>
    /// Chemin relatif sans danger pour la copie locale : ni « .. », ni barre oblique inverse, ni « : » (autre lecteur, flux
    /// NTFS), ni caractère interdit. Le serveur choisit les noms : sans ce contrôle, il pourrait faire écrire n'importe où.
    /// </summary>
    public static bool SafePath(string path) =>
        path.Length > 0 && path.Split('/').All(part => part.Length > 0 && part.Trim(' ', '.').Length > 0 && !part.EndsWith(' ') && !part.EndsWith('.')
            && !part.Any(c => c < ' ' || c is '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|'));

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

    /// <exception cref="IOException">
    /// Stockage injoignable, dossier distant introuvable, ou stockage qui paraît vide alors qu'il ne l'était pas : rien n'est
    /// changé d'un côté ni de l'autre.
    /// </exception>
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
                if (!SafePath(item.Path)) { errors.Add(T($"nom refusé, ignoré : {item.Path}", $"name refused, ignored: {item.Path}")); continue; }
                if (item.IsDirectory) { if (remoteDirs.Add(item.Path)) queue.Enqueue(item.Path); }
                else remote[item.Path] = item with { ETag = TagOf(item) };
            }
        }
        if (remote.Count == 0 && state.Count > 0)
            throw new IOException(T("Le stockage distant paraît vide alors qu'il contenait des fichiers (dossier renommé ou déplacé, disque du serveur absent ?). Rien n'est effacé sur ce poste.",
                "The remote storage looks empty although it held files (folder renamed or moved, server disk missing?). Nothing is deleted on this PC."));

        var local = new Dictionary<string, (long Length, long Ticks)>(StringComparer.Ordinal);
        foreach (var f in Directory.EnumerateFiles(LocalRoot, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(LocalRoot, f).Replace(Path.DirectorySeparatorChar, '/');
            if (Excluded(rel)) continue;
            if (Stat(rel) is { } now) local[rel] = now;
        }
        // Copie locale effacée (nettoyage du profil, antivirus…) : tout est repris du stockage, rien n'y est supprimé.
        if (local.Count == 0) state.Clear();

        var touched = new HashSet<string>(StringComparer.Ordinal);
        try
        {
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
                    if (remoteChanged && localChanged)
                    {
                        // Changé des deux côtés, ou présent des deux côtés sans historique : identiques, ou conflit.
                        if (await TakeRemote(path, r!.ETag, l, state, keepLocal: true, ct).ConfigureAwait(false)) conflicts++;
                        continue;
                    }
                    if (remoteChanged)
                    {
                        if (await TakeRemote(path, r!.ETag, hasLocal ? l : null, state, keepLocal: false, ct).ConfigureAwait(false)) down++;
                        continue;
                    }
                    if (r is null && s is not null)
                    {
                        // Supprimé chez le fournisseur.
                        if (localChanged) { await Upload(path, null, state, remoteDirs, touched, ct).ConfigureAwait(false); up++; }
                        else if (Stat(path) == l) { File.Delete(Local(path)); state.Remove(path); delHere++; }
                        continue;
                    }
                    if (!hasLocal && s is not null)
                    {
                        if (File.Exists(Local(path))) continue; // recréé depuis le début du passage : au suivant
                        // Supprimé ici, inchangé chez le fournisseur.
                        await store.DeleteAsync(path, await Condition(path, r!.ETag!, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                        state.Remove(path);
                        delThere++;
                        continue;
                    }
                    if (localChanged)
                    {
                        var expected = r is null ? null : await Condition(path, r.ETag!, ct).ConfigureAwait(false);
                        await Upload(path, expected, state, remoteDirs, touched, ct).ConfigureAwait(false);
                        up++;
                    }
                }
                catch (RemoteConflictException)
                {
                    // Écrit par un autre appareil pendant ce passage : sa version est reprise tout de suite, la locale devient
                    // une copie en conflit (le fichier ne manque jamais ici).
                    try
                    {
                        if (await Current(path, ct).ConfigureAwait(false) is { } now && Stat(path) is { } mine
                            && await TakeRemote(path, now, mine, state, keepLocal: true, ct).ConfigureAwait(false)) conflicts++;
                    }
                    catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException) { errors.Add($"{path} : {ex.Message}"); }
                }
                catch (FileNotFoundException) when (Stat(path) is null) { } // remplacé ou effacé ici pendant le passage : au suivant
                // Un refus pour un seul fichier (partage en lecture seule, fichier tenu) n'arrête pas les autres. Des
                // identifiants refusés arrêtent déjà la lecture du dossier, plus haut.
                catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException)
                {
                    errors.Add($"{path} : {ex.Message}");
                }
            }

            // Étiquettes non renvoyées par le serveur à l'envoi : relues dans les dossiers touchés. Une autre taille est la
            // version d'un autre appareil : laissée sans étiquette, elle sera reçue au passage suivant.
            foreach (var dir in touched)
                foreach (var item in await store.ListAsync(dir, ct).ConfigureAwait(false))
                    if (!item.IsDirectory && state.TryGetValue(item.Path, out var s) && s.ETag is null && s.Length == item.Length)
                        state[item.Path] = s with { ETag = TagOf(item) };
        }
        finally { SaveState(state); } // passage interrompu : ce qui est fait n'est pas à refaire (ni pris pour un conflit)
        return new MirrorResult(down, up, delHere, delThere, conflicts, errors);
    }

    private static string TagOf(RemoteItem item) => item.ETag ?? $"lm:{item.Modified?.UtcTicks}:{item.Length}";

    /// <summary>Taille et date du fichier de la copie locale (null : absent).</summary>
    private (long Length, long Ticks)? Stat(string path)
    {
        var fi = new FileInfo(Local(path));
        return fi.Exists ? (fi.Length, fi.LastWriteTimeUtc.Ticks) : null;
    }

    /// <summary>Étiquette actuelle du fichier distant (null : absent).</summary>
    private async Task<string?> Current(string path, CancellationToken ct)
    {
        var parent = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
        var item = (await store.ListAsync(parent, ct).ConfigureAwait(false)).FirstOrDefault(i => !i.IsDirectory && i.Path == path);
        return item is null ? null : TagOf(item);
    }

    /// <summary>
    /// Condition d'écriture pour une version connue. Le serveur ne sait pas comparer une date, ni une étiquette faible
    /// (« W/… » : If-Match échoue toujours, RFC 9110) : la version distante est alors relue juste avant, puis l'écriture se
    /// fait sans condition.
    /// </summary>
    private async Task<string> Condition(string path, string known, CancellationToken ct)
    {
        if (!known.StartsWith("lm:", StringComparison.Ordinal) && !known.StartsWith("W/", StringComparison.Ordinal)) return known;
        if (await Current(path, ct).ConfigureAwait(false) != known) throw new RemoteConflictException(path);
        return "";
    }

    /// <summary>
    /// Met la version distante à la place de la locale, vue à <paramref name="seen"/>. Avec <paramref name="keepLocal"/>, une
    /// version locale différente est gardée en copie en conflit. Modifiée pendant le téléchargement, elle est laissée pour le
    /// passage suivant. Renvoie vrai si quelque chose a changé ici.
    /// </summary>
    private async Task<bool> TakeRemote(string path, string? etag, (long Length, long Ticks)? seen, Dictionary<string, Seen> state, bool keepLocal, CancellationToken ct)
    {
        var tmp = await DownloadToTemp(path, ct).ConfigureAwait(false);
        try
        {
            if (Stat(path) != seen) return false;
            if (keepLocal && seen is not null)
            {
                if (SameContent(tmp, Local(path))) { Remember(state, path, etag, seen.Value); return false; }
                // Le nom d'un sous-dossier n'a pas de copie à garder : la version du stockage l'emporte, rien d'autre n'y est écrit.
                if (path[(path.LastIndexOf('/') + 1)..] != Sync.SecureFolder.DirectoryMetaFile) File.Move(Local(path), Local(ConflictName(path)));
            }
            var fi = new FileInfo(tmp);
            var installed = (fi.Length, fi.LastWriteTimeUtc.Ticks);
            var target = Local(path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(tmp, target, overwrite: true);
            Remember(state, path, etag, installed);
            return true;
        }
        finally { File.Delete(tmp); }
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

    private async Task Upload(string path, string? expectedETag, Dictionary<string, Seen> state,
        HashSet<string> remoteDirs, HashSet<string> touched, CancellationToken ct)
    {
        var parent = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
        await EnsureDirectory(parent, remoteDirs, ct).ConfigureAwait(false);
        string? etag;
        (long Length, long Ticks) sent;
        await using (var fs = new FileStream(Local(path), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            // Date et taille du fichier réellement envoyé : s'il est remplacé pendant l'envoi, la nouvelle version partira ensuite.
            sent = (fs.Length, File.GetLastWriteTimeUtc(fs.SafeFileHandle).Ticks);
            etag = await store.UploadAsync(path, fs, expectedETag, ct).ConfigureAwait(false);
        }
        Remember(state, path, etag, sent);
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

    private static void Remember(Dictionary<string, Seen> state, string path, string? etag, (long Length, long Ticks) file) =>
        state[path] = new Seen(etag, file.Length, file.Ticks);

    private static bool SameContent(string a, string b)
    {
        using var fa = File.OpenRead(a);
        using var fb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return fa.Length == fb.Length && SHA256.HashData(fa).AsSpan().SequenceEqual(SHA256.HashData(fb));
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
