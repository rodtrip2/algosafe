using System.Security.Cryptography;
using System.Text.Json;
using Algosafe.Core.Crypto;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;

namespace Algosafe.Core.Backup;

/// <summary>Un fichier d'un instantané : chemin relatif dans le dossier du partage, empreinte de son contenu (chiffré), taille.</summary>
public sealed record SnapshotEntry(string Path, string Hash, long Size);

/// <summary>Un instantané d'un dossier sur un disque de sauvegarde.</summary>
public sealed record Snapshot(int Format, Guid FolderId, DateTimeOffset Taken, string Machine, string Account, bool Personal,
    IReadOnlyList<SnapshotEntry> Entries);

/// <summary>Enveloppe de la clé de sauvegarde d'un dossier personnel.</summary>
public sealed record BackupEnvelope(string Label, byte[]? RecoveryPublicKey, string? Sid, byte[] Envelope);

/// <summary>Clé de sauvegarde d'un dossier personnel : emballée pour le code personnel et pour les comptes qui sauvegardent, jamais pour la clé de dernier recours.</summary>
public sealed record BackupKeyFile(Guid FolderId, IReadOnlyList<BackupEnvelope> Envelopes);

/// <summary>Résultat d'une sauvegarde de dossier.</summary>
public sealed record BackupResult(Guid FolderId, int Files, int NewObjects, long NewBytes, string SnapshotPath);

/// <summary>
/// Sauvegarde versionnée sur un disque (USB) : <c>Algosafe-sauvegardes\&lt;dossier&gt;\objets</c> (contenu dédoublonné)
/// et <c>instantanes\&lt;date&gt;.json</c>. Les fichiers du partage sont déjà chiffrés et copiés tels quels, avec le journal :
/// le disque ne révèle ni noms ni contenus. Pour un dossier personnel, chaque objet est en plus chiffré par une clé de sauvegarde
/// emballée pour le code personnel et le compte de l'utilisateur, mais pas pour la clé de dernier recours (décision du 26/11).
/// Chacun ne sauvegarde que les dossiers qu'il peut ouvrir ; la restauration combine les disques de plusieurs personnes.
/// </summary>
public static class BackupStore
{
    public const int CurrentFormat = 1;
    public const string RootName = "Algosafe-sauvegardes";
    public const int KeptSnapshots = 30;
    private const string KeyFileName = "cle-sauvegarde.json";

    public static string FolderRoot(string disk, Guid folderId) => Path.Combine(disk, RootName, folderId.ToString());

    /// <summary>
    /// Sauvegarde un dossier du partage. <paramref name="personalKeys"/> : clés de récupération personnelles (dossier personnel),
    /// null pour un dossier de service. <paramref name="protector"/> sert à emballer la clé de sauvegarde pour le compte courant.
    /// </summary>
    public static BackupResult Backup(string disk, string sharedFolder, FolderJournal journal, IMemberKeyProtector protector,
        IReadOnlyList<RecoveryPublicKey>? personalKeys = null, DateTimeOffset? now = null)
    {
        var folderId = journal.Current.FolderId;
        var root = FolderRoot(disk, folderId);
        Directory.CreateDirectory(Path.Combine(root, "objets"));
        Directory.CreateDirectory(Path.Combine(root, "instantanes"));
        byte[]? key = personalKeys is null ? null : PersonalKey(root, folderId, protector, personalKeys);
        // Clé personnelle chiffrée par le code, en clair sur le disque : elle seule permet de rouvrir la sauvegarde avec le code.
        if (key is not null && File.Exists(PersonalFolder.PrivatePath(sharedFolder)))
            File.Copy(PersonalFolder.PrivatePath(sharedFolder), PersonalPrivateCopy(disk, folderId), overwrite: true);
        try
        {
            var entries = new List<SnapshotEntry>();
            int newObjects = 0;
            long newBytes = 0;
            foreach (var file in FilesToSave(sharedFolder))
            {
                var bytes = File.ReadAllBytes(file);
                var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                var rel = Path.GetRelativePath(sharedFolder, file).Replace('\\', '/');
                entries.Add(new SnapshotEntry(rel, hash, bytes.Length));
                var obj = ObjectPath(root, hash);
                if (File.Exists(obj)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(obj)!);
                var stored = key is null ? bytes : Primitives.Seal(key, bytes, Convert.FromHexString(hash));
                var tmp = obj + ".tmp";
                File.WriteAllBytes(tmp, stored);
                File.Move(tmp, obj, overwrite: true);
                newObjects++;
                newBytes += stored.Length;
            }
            var taken = now ?? DateTimeOffset.UtcNow;
            var snapshot = new Snapshot(CurrentFormat, folderId, taken, Environment.MachineName, Environment.UserName, key is not null, entries);
            var path = Path.Combine(root, "instantanes", $"{taken.UtcDateTime:yyyyMMdd-HHmmss}.json");
            File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(snapshot, Json.Options));
            File.Move(path + ".tmp", path, overwrite: true);
            Prune(root);
            return new BackupResult(folderId, entries.Count, newObjects, newBytes, path);
        }
        finally { if (key is not null) CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>Fichiers à sauvegarder : journal, avis, clé personnelle chiffrée, fichiers et sous-dossiers chiffrés (pas les anciennes versions ni la corbeille).</summary>
    public static IEnumerable<string> FilesToSave(string folder)
    {
        var meta = Path.Combine(folder, FolderJournal.MetaDirectory);
        foreach (var f in Directory.EnumerateFiles(Path.Combine(meta, "journal"), "*.json")) yield return f;
        var avis = RecoveryNotices.DirectoryOf(folder);
        if (Directory.Exists(avis)) foreach (var f in Directory.EnumerateFiles(avis, "*.json")) yield return f;
        if (File.Exists(PersonalFolder.PrivatePath(folder))) yield return PersonalFolder.PrivatePath(folder);
        var queue = new Queue<string>([folder]);
        while (queue.Count > 0)
        {
            var dir = queue.Dequeue();
            foreach (var f in Directory.EnumerateFiles(dir, "*.sec")) yield return f;
            var dirMeta = Path.Combine(dir, Sync.SecureFolder.DirectoryMetaFile);
            if (dir != folder && File.Exists(dirMeta)) yield return dirMeta;
            foreach (var sub in Directory.EnumerateDirectories(dir))
                if (Guid.TryParse(Path.GetFileName(sub), out _)) queue.Enqueue(sub);
        }
    }

    /// <summary>Instantanés d'un dossier sur un disque, du plus ancien au plus récent.</summary>
    public static IReadOnlyList<(string Path, Snapshot Snapshot)> Snapshots(string disk, Guid folderId)
    {
        var dir = Path.Combine(FolderRoot(disk, folderId), "instantanes");
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, "*.json").Order(StringComparer.Ordinal)
            .Select(p => (p, JsonSerializer.Deserialize<Snapshot>(File.ReadAllBytes(p), Json.Options)!)).ToList();
    }

    /// <summary>Dossiers présents sur un disque.</summary>
    public static IReadOnlyList<Guid> Folders(string disk)
    {
        var root = Path.Combine(disk, RootName);
        return Directory.Exists(root)
            ? Directory.EnumerateDirectories(root).Select(d => Guid.TryParse(Path.GetFileName(d), out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToList()
            : [];
    }

    /// <summary>
    /// Choisit, pour un dossier, l'instantané le plus récent parmi plusieurs disques (de personnes différentes, faits à des dates
    /// différentes), au plus tard à <paramref name="until"/>.
    /// </summary>
    public static (string Disk, Snapshot Snapshot)? Latest(IEnumerable<string> disks, Guid folderId, DateTimeOffset? until = null) =>
        disks.SelectMany(d => Snapshots(d, folderId).Select(s => (Disk: d, s.Snapshot)))
            .Where(x => until is null || x.Snapshot.Taken <= until)
            .OrderByDescending(x => x.Snapshot.Taken).Cast<(string, Snapshot)?>().FirstOrDefault();

    /// <summary>
    /// Restaure un instantané dans <paramref name="destination"/> (dossier chiffré complet, à replacer sur le partage),
    /// en vérifiant l'empreinte de chaque fichier. Pour un dossier personnel, la clé de sauvegarde est ouverte par le compte
    /// courant (<paramref name="protector"/>) ou par le code personnel (<paramref name="personalCode"/>).
    /// </summary>
    public static int Restore(string disk, Snapshot snapshot, string destination, IMemberKeyProtector? protector = null, RSA? personalCode = null)
    {
        var root = FolderRoot(disk, snapshot.FolderId);
        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
            throw new InvalidOperationException("Le dossier de destination n'est pas vide : " + destination);
        byte[]? key = snapshot.Personal ? OpenPersonalKey(root, protector, personalCode) : null;
        try
        {
            foreach (var e in snapshot.Entries)
            {
                if (e.Path.Split('/').Any(p => p is "" or "." or ".." || p.Contains(':')))
                    throw new InvalidDataException("Chemin interdit dans l'instantané : " + e.Path);
                var stored = File.ReadAllBytes(ObjectPath(root, e.Hash));
                var bytes = key is null ? stored : Primitives.Open(key, stored, Convert.FromHexString(e.Hash));
                if (Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() != e.Hash)
                    throw new InvalidDataException("Fichier de sauvegarde altéré : " + e.Path);
                var dest = Path.Combine(destination, e.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.WriteAllBytes(dest, bytes);
            }
            // Le dossier restauré doit avoir un journal valide.
            var journal = FolderJournal.Load(destination);
            if (journal.Current.FolderId != snapshot.FolderId) throw new InvalidDataException("Le journal restauré concerne un autre dossier.");
            return snapshot.Entries.Count;
        }
        finally { if (key is not null) CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>Copie de la clé personnelle (chiffrée par le code personnel) d'un dossier personnel sauvegardé.</summary>
    public static string PersonalPrivateCopy(string disk, Guid folderId) => Path.Combine(FolderRoot(disk, folderId), PersonalFolder.PrivateFileName);

    private static string ObjectPath(string root, string hash)
    {
        if (hash.Length != 64 || !hash.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'))
            throw new InvalidDataException("Empreinte invalide.");
        return Path.Combine(root, "objets", hash[..2], hash);
    }

    /// <summary>Garde les <see cref="KeptSnapshots"/> derniers instantanés et efface les objets qui ne servent plus.</summary>
    private static void Prune(string root)
    {
        var dir = Path.Combine(root, "instantanes");
        var all = Directory.GetFiles(dir, "*.json").Order(StringComparer.Ordinal).ToList();
        if (all.Count <= KeptSnapshots) return;
        foreach (var old in all.Take(all.Count - KeptSnapshots)) File.Delete(old);
        var used = all.Skip(all.Count - KeptSnapshots)
            .SelectMany(p => JsonSerializer.Deserialize<Snapshot>(File.ReadAllBytes(p), Json.Options)!.Entries.Select(e => e.Hash)).ToHashSet();
        foreach (var obj in Directory.EnumerateFiles(Path.Combine(root, "objets"), "*", SearchOption.AllDirectories).ToList())
            if (!used.Contains(Path.GetFileName(obj))) File.Delete(obj);
    }

    // ---------- Clé de sauvegarde des dossiers personnels ----------

    private static byte[] PersonalKey(string root, Guid folderId, IMemberKeyProtector protector, IReadOnlyList<RecoveryPublicKey> personalKeys)
    {
        if (personalKeys.Count == 0) throw new ArgumentException("Aucune clé personnelle pour ce dossier personnel.");
        var path = Path.Combine(root, KeyFileName);
        byte[] key;
        BackupKeyFile? existing = File.Exists(path) ? JsonSerializer.Deserialize<BackupKeyFile>(File.ReadAllBytes(path), Json.Options) : null;
        if (existing is null) key = Primitives.RandomKey();
        else
        {
            key = existing.Envelopes.Where(e => e.Sid == protector.CurrentUserSid).Select(e => protector.TryUnprotect(e.Envelope)).FirstOrDefault(k => k is not null)
                ?? throw new UnauthorizedAccessException("La clé de sauvegarde de ce dossier personnel a été créée par un autre compte.");
        }
        // Emballée pour le code personnel (actuel) et pour le compte qui sauvegarde ; jamais pour la clé de dernier recours.
        var envelopes = personalKeys.Select(k => new BackupEnvelope(k.Label, k.PublicKey, null, RecoveryKeys.Wrap(k.PublicKey, key))).ToList();
        envelopes.Add(new BackupEnvelope("Compte " + protector.CurrentUserSid, null, protector.CurrentUserSid, protector.Protect(protector.CurrentUserSid, key)));
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(new BackupKeyFile(folderId, envelopes), Json.Options));
        File.Move(tmp, path, overwrite: true);
        return key;
    }

    private static byte[] OpenPersonalKey(string root, IMemberKeyProtector? protector, RSA? personalCode)
    {
        var path = Path.Combine(root, KeyFileName);
        var file = JsonSerializer.Deserialize<BackupKeyFile>(File.ReadAllBytes(path), Json.Options) ?? throw new InvalidDataException("Clé de sauvegarde illisible.");
        if (personalCode is not null)
        {
            var pub = personalCode.ExportSubjectPublicKeyInfo();
            var e = file.Envelopes.FirstOrDefault(x => x.RecoveryPublicKey is not null && x.RecoveryPublicKey.AsSpan().SequenceEqual(pub))
                ?? throw new UnauthorizedAccessException("Ce code personnel n'ouvre pas cette sauvegarde (code remplacé depuis ?).");
            return RecoveryKeys.Unwrap(personalCode, e.Envelope);
        }
        if (protector is not null)
            foreach (var e in file.Envelopes.Where(x => x.Sid == protector.CurrentUserSid))
                if (protector.TryUnprotect(e.Envelope) is { } k) return k;
        throw new UnauthorizedAccessException("Sauvegarde d'un dossier personnel : il faut le compte de son propriétaire ou son code personnel.");
    }

    /// <summary>
    /// Clés personnelles d'un dossier personnel : ses clés de récupération sauf celles de dernier recours (connues par la liste des services),
    /// ou, sans liste, celles dont le nom commence par « Code personnel ».
    /// </summary>
    public static IReadOnlyList<RecoveryPublicKey>? PersonalKeysOf(FolderKeyRecord current, IEnumerable<byte[]>? lastResortKeys)
    {
        if (current.Service is not null) return null;
        var excluded = (lastResortKeys ?? []).Select(Convert.ToBase64String).ToHashSet();
        return current.Recovery
            .Where(r => lastResortKeys is not null ? !excluded.Contains(Convert.ToBase64String(r.PublicKey)) : r.Label.StartsWith("Code personnel", StringComparison.Ordinal))
            .Select(r => new RecoveryPublicKey(r.Label, r.PublicKey)).ToList();
    }
}
