using System.Security.Cryptography;
using System.Text.Json;

namespace Algosafe.Core.Sync;

/// <summary>Un fichier tel que le voit l'utilisateur dans la vue en clair (Explorateur).</summary>
/// <param name="FileId">Identifiant porté par l'espace réservé, null pour un fichier créé par l'utilisateur.</param>
/// <param name="IsHydrated">Contenu présent sur le disque (sinon simple espace réservé).</param>
/// <param name="InUse">Fichier ouvert par une application.</param>
public sealed record LocalFile(string Name, Guid? FileId, bool IsHydrated, DateTimeOffset LastWrite, long Length, bool InUse);

/// <summary>
/// Vue en clair d'un dossier : sous Windows, une racine Cloud Files (fichiers à la demande) ;
/// dans les tests, une vue en mémoire.
/// </summary>
public interface ILocalView
{
    IReadOnlyList<LocalFile> Enumerate();
    /// <summary>Crée un espace réservé (nom, taille, date) sans contenu.</summary>
    void CreatePlaceholder(RemoteEntry entry);
    /// <summary>Remplace le fichier <paramref name="localName"/> par l'espace réservé d'une nouvelle version.</summary>
    void ReplacePlaceholder(string localName, RemoteEntry entry);
    void Remove(string name);
    /// <summary>Libère le contenu local (le fichier redevient un simple espace réservé).</summary>
    void Dehydrate(string name);
    Stream OpenRead(string name);
    /// <summary>Transforme un fichier créé par l'utilisateur en espace réservé synchronisé.</summary>
    void MarkInSync(string name, RemoteEntry entry);
}

/// <summary>Ce que le moteur sait d'un fichier synchronisé.</summary>
public sealed class SyncItem
{
    public Guid FileId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Version du partage sur laquelle se base la vue locale.</summary>
    public string BaseTag { get; set; } = "";
    /// <summary>Empreinte du contenu en clair au moment du téléchargement ou de l'envoi (null si non présent).</summary>
    public string? LocalHash { get; set; }
    public DateTimeOffset? HydratedAt { get; set; }
    public DateTimeOffset? LastSeenInUse { get; set; }
}

/// <summary>État de synchronisation d'un dossier, conservé sur le poste.</summary>
public sealed class SyncState
{
    public Dictionary<Guid, SyncItem> Items { get; set; } = [];

    public static SyncState Load(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<SyncState>(File.ReadAllText(path), Json.Options) ?? new() : new();

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json.Options));
        File.Move(tmp, path, overwrite: true);
    }
}

public enum SyncActionKind { Downloaded, PlaceholderCreated, PlaceholderUpdated, Uploaded, DeletedRemote, DeletedLocal, Conflict, Purged, Skipped, Error }

public sealed record SyncAction(SyncActionKind Kind, string Name, string? Detail = null);

/// <summary>
/// Moteur de synchronisation à trois voies entre un dossier chiffré du partage et sa vue en clair.
/// Règles (conception du 24-26/11) :
/// <list type="bullet">
/// <item>en ligne par défaut : le contenu n'est déchiffré qu'à l'ouverture, puis effacé après <see cref="PurgeDelay"/> ;</item>
/// <item>modification des deux côtés : la version du partage reste sous son nom, la version locale est
///   envoyée en copie « (conflit &lt;utilisateur&gt; &lt;date&gt;) » ; rien n'est perdu ;</item>
/// <item>un fichier ouvert n'est ni envoyé ni remplacé : il est traité au passage suivant.</item>
/// </list>
/// </summary>
public sealed class SyncEngine(SecureFolder folder, ILocalView local, SyncState state, string userLabel,
    TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    /// <summary>Ouvertures survenues pendant un passage, appliquées à l'état au passage suivant.</summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<(Guid Id, RemoteEntry Entry, string Hash, DateTimeOffset At)> _hydrated = new();

    public TimeSpan PurgeDelay { get; init; } = TimeSpan.FromHours(1);
    public SyncState State => state;

    /// <summary>Enregistre l'état sans risquer une modification simultanée par une ouverture de fichier.</summary>
    public void SaveState(string path)
    {
        lock (_gate) state.Save(path);
    }

    private static readonly string[] IgnoredPrefixes = ["~$", ".~", "~WRL"];
    private static readonly string[] IgnoredSuffixes = [".tmp", ".TMP", "~"];
    private static readonly string[] IgnoredNames = ["desktop.ini", "Thumbs.db", ".DS_Store"];

    /// <summary>Fichiers temporaires des applications (Office…) : jamais envoyés.</summary>
    public static bool IsIgnored(string name) =>
        IgnoredNames.Contains(name, StringComparer.OrdinalIgnoreCase)
        || IgnoredPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal))
        || IgnoredSuffixes.Any(s => name.EndsWith(s, StringComparison.Ordinal));

    /// <summary>
    /// Fournit le contenu en clair d'un fichier à l'ouverture (rappel FETCH_DATA de Cloud Files).
    /// La signature est vérifiée avant de livrer le moindre octet.
    /// </summary>
    /// <remarks>
    /// N'attend jamais la fin d'un passage de synchronisation : un passage peut lui-même lire un fichier local, ce qui
    /// déclenche ce rappel ; l'attendre bloquerait les deux jusqu'à l'abandon de la lecture par Windows (60 s).
    /// </remarks>
    public RemoteEntry Hydrate(Guid fileId, Stream output)
    {
        using var hashing = new HashingStream(output);
        var entry = folder.DecryptTo(fileId, hashing);
        _hydrated.Enqueue((fileId, entry, hashing.Hash(), _clock.GetUtcNow()));
        if (Monitor.TryEnter(_gate))
        {
            try { ApplyHydrated(); } finally { Monitor.Exit(_gate); }
        }
        return entry;
    }

    private void ApplyHydrated()
    {
        while (_hydrated.TryDequeue(out var h))
        {
            var item = Item(h.Id, h.Entry.Name);
            if (item.BaseTag == h.Entry.VersionTag || item.BaseTag == "")
            {
                item.BaseTag = h.Entry.VersionTag;
                item.LocalHash = h.Hash;
                item.HydratedAt = h.At;
            }
        }
    }

    /// <summary>Un passage complet de synchronisation. Appelé périodiquement et à chaque changement détecté.</summary>
    public List<SyncAction> Reconcile()
    {
        lock (_gate)
        {
            ApplyHydrated();
            var actions = new List<SyncAction>();
            var errors = new List<string>();
            var remote = folder.List(errors).ToDictionary(e => e.FileId);
            foreach (var e in errors) actions.Add(new(SyncActionKind.Error, e));
            var localFiles = local.Enumerate().Where(f => !IsIgnored(f.Name)).ToList();
            var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var now = _clock.GetUtcNow();

            // 1. Fichiers déjà connus.
            foreach (var item in state.Items.Values.ToList())
            {
                var lf = localFiles.FirstOrDefault(f => f.FileId == item.FileId)
                         ?? localFiles.FirstOrDefault(f => f.FileId is null && Same(f.Name, item.Name));
                if (lf is not null) claimed.Add(lf.Name);
                remote.TryGetValue(item.FileId, out var r);
                try { ReconcileKnown(item, lf, r, actions, now); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException || SecureFolder.IsReadError(ex))
                {
                    actions.Add(new(SyncActionKind.Error, item.Name, ex.Message));
                }
                if (r is not null) remote.Remove(item.FileId);
            }

            // 2. Nouveaux fichiers du partage.
            foreach (var r in remote.Values)
            {
                var clash = localFiles.FirstOrDefault(f => !claimed.Contains(f.Name) && f.FileId is null && Same(f.Name, r.Name));
                try
                {
                    if (clash is not null)
                    {
                        claimed.Add(clash.Name);
                        if (clash.InUse) { actions.Add(new(SyncActionKind.Skipped, clash.Name, "ouvert")); continue; }
                        UploadConflictCopy(clash.Name, actions);
                        local.Remove(clash.Name);
                    }
                    local.CreatePlaceholder(r);
                    state.Items[r.FileId] = new SyncItem { FileId = r.FileId, Name = r.Name, BaseTag = r.VersionTag };
                    actions.Add(new(SyncActionKind.PlaceholderCreated, r.Name));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException || SecureFolder.IsReadError(ex))
                {
                    actions.Add(new(SyncActionKind.Error, r.Name, ex.Message));
                }
            }

            // 3. Nouveaux fichiers créés par l'utilisateur.
            foreach (var lf in localFiles.Where(f => f.FileId is null && !claimed.Contains(f.Name)))
            {
                if (lf.InUse) { actions.Add(new(SyncActionKind.Skipped, lf.Name, "ouvert")); continue; }
                if (!folder.CanWrite) { actions.Add(new(SyncActionKind.Error, lf.Name, "lecture seule : non envoyé")); continue; }
                try
                {
                    string hash;
                    RemoteEntry entry;
                    using (var s = local.OpenRead(lf.Name)) (entry, hash) = Upload(lf.Name, s, lf.LastWrite, null, null);
                    local.MarkInSync(lf.Name, entry);
                    state.Items[entry.FileId] = new SyncItem
                    {
                        FileId = entry.FileId, Name = entry.Name, BaseTag = entry.VersionTag, LocalHash = hash, HydratedAt = now,
                    };
                    actions.Add(new(SyncActionKind.Uploaded, lf.Name, "nouveau"));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    actions.Add(new(SyncActionKind.Error, lf.Name, ex.Message));
                }
            }
            return actions;
        }
    }

    private void ReconcileKnown(SyncItem item, LocalFile? lf, RemoteEntry? r, List<SyncAction> actions, DateTimeOffset now)
    {
        if (lf is { InUse: true })
        {
            item.LastSeenInUse = now;
            actions.Add(new(SyncActionKind.Skipped, lf.Name, "ouvert"));
            return;
        }
        bool remoteChanged = r is null || r.VersionTag != item.BaseTag;
        bool localChanged = lf is not null && LocallyModified(item, lf);

        if (lf is null)
        {
            // Supprimé localement.
            if (r is not null && !remoteChanged && folder.CanWrite)
            {
                folder.Delete(item.FileId, item.BaseTag);
                actions.Add(new(SyncActionKind.DeletedRemote, item.Name));
            }
            else if (r is not null)
            {
                // Modifié ailleurs, ou lecture seule : on remet la version du partage.
                local.CreatePlaceholder(r);
                Reset(item, r);
                actions.Add(new(SyncActionKind.PlaceholderCreated, r.Name, folder.CanWrite ? "modifié ailleurs, restauré" : "lecture seule, restauré"));
                return;
            }
            state.Items.Remove(item.FileId);
            return;
        }

        if (r is null)
        {
            // Supprimé du partage.
            if (localChanged && folder.CanWrite)
            {
                using (var s = local.OpenRead(lf.Name))
                {
                    var (entry, hash) = Upload(lf.Name, s, lf.LastWrite, null, null);
                    state.Items.Remove(item.FileId);
                    local.MarkInSync(lf.Name, entry);
                    state.Items[entry.FileId] = new SyncItem { FileId = entry.FileId, Name = entry.Name, BaseTag = entry.VersionTag, LocalHash = hash, HydratedAt = now };
                }
                actions.Add(new(SyncActionKind.Uploaded, lf.Name, "supprimé ailleurs mais modifié ici : conservé"));
                return;
            }
            local.Remove(lf.Name);
            state.Items.Remove(item.FileId);
            actions.Add(new(SyncActionKind.DeletedLocal, lf.Name));
            return;
        }

        if (remoteChanged)
        {
            if (localChanged)
            {
                UploadConflictCopy(lf.Name, actions);
            }
            local.ReplacePlaceholder(lf.Name, r);
            Reset(item, r);
            actions.Add(new(SyncActionKind.PlaceholderUpdated, r.Name));
            return;
        }

        if (!localChanged && lf.FileId == item.FileId && !Same(lf.Name, item.Name))
        {
            // Renommé localement, contenu inchangé : on rechiffre sous le nouveau nom (même identifiant).
            if (!folder.CanWrite)
            {
                local.ReplacePlaceholder(lf.Name, r);
                Reset(item, r);
                actions.Add(new(SyncActionKind.Error, lf.Name, "lecture seule : renommage annulé"));
                return;
            }
            var plain = new MemoryStream();
            folder.DecryptTo(item.FileId, plain);
            plain.Position = 0;
            var renamed = folder.Write(lf.Name, plain, r.Modified, item.FileId, item.BaseTag);
            item.Name = renamed.Name;
            item.BaseTag = renamed.VersionTag;
            local.MarkInSync(lf.Name, renamed);
            actions.Add(new(SyncActionKind.Uploaded, lf.Name, $"renommé (ancien nom : {r.Name})"));
            return;
        }

        if (localChanged)
        {
            if (!folder.CanWrite)
            {
                actions.Add(new(SyncActionKind.Error, lf.Name, "lecture seule : modification non envoyée"));
                return;
            }
            try
            {
                using var s = local.OpenRead(lf.Name);
                var (entry, hash) = Upload(lf.Name, s, lf.LastWrite, item.FileId, item.BaseTag);
                item.BaseTag = entry.VersionTag;
                item.LocalHash = hash;
                item.Name = entry.Name;
                item.HydratedAt = now;
                local.MarkInSync(lf.Name, entry);
                actions.Add(new(SyncActionKind.Uploaded, lf.Name));
            }
            catch (RemoteChangedException)
            {
                actions.Add(new(SyncActionKind.Skipped, lf.Name, "modifié ailleurs pendant l'envoi : repris au passage suivant"));
            }
            return;
        }

        // Rien n'a changé : effacer la copie en clair après le délai.
        if (lf.IsHydrated)
        {
            var last = new[] { item.HydratedAt, item.LastSeenInUse, lf.LastWrite }.Max() ?? now;
            if (now - last >= PurgeDelay)
            {
                local.Dehydrate(lf.Name);
                item.LocalHash = null;
                item.HydratedAt = null;
                actions.Add(new(SyncActionKind.Purged, lf.Name));
            }
        }
        if (!Same(lf.Name, r.Name)) item.Name = r.Name;
    }

    /// <summary>Un fichier local diffère-t-il de la version téléchargée ? (empreinte du contenu, pas la date).</summary>
    private bool LocallyModified(SyncItem item, LocalFile lf)
    {
        if (lf.FileId is null) return true; // l'application a remplacé l'espace réservé par un nouveau fichier (Office)
        if (!lf.IsHydrated) return false;
        if (item.LocalHash is null) ApplyHydrated(); // ouvert pendant ce passage
        if (item.LocalHash is null) return true;
        using var s = local.OpenRead(lf.Name);
        return HashOf(s) != item.LocalHash;
    }

    private (RemoteEntry Entry, string Hash) Upload(string name, Stream content, DateTimeOffset modified, Guid? id, string? expectedTag)
    {
        var buffer = new MemoryStream();
        content.CopyTo(buffer);
        var hash = Convert.ToHexString(SHA256.HashData(buffer.ToArray()));
        buffer.Position = 0;
        return (folder.Write(name, buffer, modified, id, expectedTag), hash);
    }

    private void UploadConflictCopy(string localName, List<SyncAction> actions)
    {
        if (!folder.CanWrite)
        {
            actions.Add(new(SyncActionKind.Error, localName, "conflit en lecture seule : copie locale non envoyée"));
            return;
        }
        var conflictName = ConflictName(localName, userLabel, _clock.GetLocalNow());
        using var s = local.OpenRead(localName);
        Upload(conflictName, s, _clock.GetUtcNow(), null, null);
        actions.Add(new(SyncActionKind.Conflict, localName, $"votre version est enregistrée sous « {conflictName} »"));
    }

    public static string ConflictName(string name, string user, DateTimeOffset when)
    {
        var ext = Path.GetExtension(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        return $"{stem} (conflit {user} {when:yyyy-MM-dd HH'h'mm}){ext}";
    }

    private SyncItem Item(Guid id, string name)
    {
        if (!state.Items.TryGetValue(id, out var item))
            state.Items[id] = item = new SyncItem { FileId = id, Name = name };
        return item;
    }

    private static void Reset(SyncItem item, RemoteEntry r)
    {
        item.Name = r.Name;
        item.BaseTag = r.VersionTag;
        item.LocalHash = null;
        item.HydratedAt = null;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string HashOf(Stream s) => Convert.ToHexString(SHA256.HashData(s));

    /// <summary>Calcule l'empreinte de ce qui est écrit, au passage.</summary>
    private sealed class HashingStream(Stream inner) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public string Hash() => Convert.ToHexString(_hash.GetHashAndReset());
        public override void Write(byte[] buffer, int offset, int count) { _hash.AppendData(buffer, offset, count); inner.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { _hash.AppendData(buffer); inner.Write(buffer); }
        public override void Flush() => inner.Flush();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _hash.Dispose(); base.Dispose(disposing); }
    }
}
