using System.Security.Cryptography;
using System.Text.Json;
using Algosafe.Core.Crypto;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Text;
using static Algosafe.Core.Text.Lang;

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

/// <summary>Sauvegarde arrêtée : trop de fichiers ont changé depuis l'instantané précédent (rançongiciel ?).</summary>
public sealed class SuspiciousChangeException(int changed, int total)
    : IOException(T($"{changed} fichier(s) sur {total} ont changé depuis la dernière sauvegarde (plus de 20 %) : sauvegarde arrêtée par précaution. ", $"{changed} of {total} file(s) changed since the last backup (more than 20%): backup stopped as a precaution. ") +
                  T("Vérifiez que les fichiers s'ouvrent normalement, puis forcez la sauvegarde.", "Check that the files open normally, then force the backup."))
{
    public int Changed { get; } = changed;
    public int Total { get; } = total;
}

/// <summary>Trace laissée sur le partage par chaque sauvegarde (qui, quand), pour prévenir le propriétaire d'un dossier que personne ne sauvegarde.</summary>
public sealed record BackupMarker(string Sid, string Machine, DateTimeOffset Taken);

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
    public const int KeptDaily = 14;
    public const int KeptWeekly = 8;
    /// <summary>Au-delà de cette part de fichiers changés, la sauvegarde s'arrête (sauf si elle est forcée).</summary>
    public const double SuspiciousShare = 0.20;
    private const int SuspiciousMinimum = 10;
    private const string KeyFileName = "cle-sauvegarde.json";

    private static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);

    /// <summary>Écriture qui calcule l'empreinte de ce qui passe.</summary>
    private sealed class HashingWriteStream(Stream inner) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public byte[] Hash() => _hash.GetHashAndReset();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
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

    /// <summary>Coût fixe d'un fichier dans la barre de progression (ouverture, déplacement), compté comme 64 Ko.</summary>
    private const long PerFileCost = 64 * 1024;

    public static string FolderRoot(string disk, Guid folderId) => Path.Combine(disk, RootName, folderId.ToString());

    /// <summary>
    /// Sauvegarde un dossier du partage. <paramref name="personalKeys"/> : clés de récupération personnelles (dossier personnel),
    /// null pour un dossier de service. <paramref name="protector"/> sert à emballer la clé de sauvegarde pour le compte courant.
    /// </summary>
    /// <param name="progress">
    /// Avancement en octets : chaque fichier compte deux fois (lecture pour l'empreinte, puis copie s'il est nouveau ;
    /// un fichier déjà sauvegardé est compté d'un coup après son empreinte).
    /// </param>
    public static BackupResult Backup(string disk, string sharedFolder, FolderJournal journal, IMemberKeyProtector protector,
        IReadOnlyList<RecoveryPublicKey>? personalKeys = null, DateTimeOffset? now = null, bool force = false, IProgress<WorkProgress>? progress = null)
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
            var files = FilesToSave(sharedFolder).ToList();
            var lengths = files.Select(f => { try { return new FileInfo(f).Length; } catch (IOException) { return 0L; } }).ToList();
            var counter = new ProgressCounter(progress, lengths.Sum(l => 2 * l + PerFileCost), files.Count);
            for (int i = 0; i < files.Count; i++)
            {
                var file = files[i];
                // Lu en flux, jamais en entier en mémoire : une première lecture pour l'empreinte (dédoublonnage),
                // une seconde pour copier, vérifiée à l'arrivée (fichier modifié entre-temps : réessayé au prochain passage).
                string hash;
                long size;
                var rel = Path.GetRelativePath(sharedFolder, file).Replace('\\', '/');
                counter.Begin(i, rel, lengths[i], 2 * lengths[i] + PerFileCost);
                using (var fs = OpenShared(file)) { hash = Convert.ToHexString(SHA256.HashData(new ProgressReadStream(fs, counter.Add))).ToLowerInvariant(); size = fs.Length; }
                entries.Add(new SnapshotEntry(rel, hash, size));
                var obj = ObjectPath(root, hash);
                if (File.Exists(obj)) { counter.End(); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(obj)!);
                var tmp = obj + ".tmp";
                try
                {
                    using (var input = new HashingReadStream(new ProgressReadStream(OpenShared(file), counter.Add, leaveOpen: false), leaveOpen: false))
                    using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                    {
                        if (key is null) input.CopyTo(output, 1 << 20);
                        else BackupObject.Seal(key, input, output, Convert.FromHexString(hash));
                        if (Convert.ToHexString(input.Hash()).ToLowerInvariant() != hash)
                            throw new IOException(T($"{rel} a changé pendant la sauvegarde : il sera repris la prochaine fois.", $"{rel} changed during the backup: it will be picked up next time."));
                    }
                    newBytes += new FileInfo(tmp).Length;
                    File.Move(tmp, obj, overwrite: true);
                }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
                newObjects++;
                counter.End();
            }
            counter.Finish(files.Count);
            // Garde-fou rançongiciel : si plus de 20 % des fichiers ont changé, on ne remplace pas les bonnes sauvegardes.
            var previous = Snapshots(disk, folderId).LastOrDefault().Snapshot;
            if (!force && previous is not null && previous.Entries.Count >= SuspiciousMinimum)
            {
                var before = previous.Entries.ToDictionary(e => e.Path, e => e.Hash, StringComparer.OrdinalIgnoreCase);
                var now2 = entries.ToDictionary(e => e.Path, e => e.Hash, StringComparer.OrdinalIgnoreCase);
                int changed = before.Count(b => !now2.TryGetValue(b.Key, out var h) || h != b.Value);
                if (changed > SuspiciousShare * before.Count) throw new SuspiciousChangeException(changed, before.Count);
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
    /// <param name="progress">Avancement en octets restaurés, signalé aussi pendant un gros fichier.</param>
    public static int Restore(string disk, Snapshot snapshot, string destination, IMemberKeyProtector? protector = null, RSA? personalCode = null,
        IProgress<WorkProgress>? progress = null)
    {
        var root = FolderRoot(disk, snapshot.FolderId);
        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
            throw new InvalidOperationException(T("Le dossier de destination n'est pas vide : ", "The destination folder is not empty: ") + destination);
        byte[]? key = snapshot.Personal ? OpenPersonalKey(root, protector, personalCode) : null;
        try
        {
            var counter = new ProgressCounter(progress, snapshot.Entries.Sum(e => Math.Max(0, e.Size) + PerFileCost), snapshot.Entries.Count);
            int index = -1;
            foreach (var e in snapshot.Entries)
            {
                counter.Begin(++index, e.Path, e.Size, Math.Max(0, e.Size) + PerFileCost);
                // L'instantané vient d'un disque USB : un chemin avec « \ » passerait sous Windows pour un séparateur
                // (« a\..\..\x ») et sortirait du dossier de destination.
                if (e.Path.Split('/').Any(p => p is "" or "." or ".." || p.IndexOfAny([':', '\\']) >= 0))
                    throw new InvalidDataException(T("Chemin interdit dans l'instantané : ", "Forbidden path in the snapshot: ") + e.Path);
                var dest = Path.GetFullPath(Path.Combine(destination, e.Path.Replace('/', Path.DirectorySeparatorChar)));
                if (!dest.StartsWith(Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(T("Chemin interdit dans l'instantané : ", "Forbidden path in the snapshot: ") + e.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var partial = dest + ".partiel";
                try
                {
                    using (var input = new FileStream(ObjectPath(root, e.Hash), FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write))
                    using (var hashing = new HashingWriteStream(output))
                    using (var counting = new ProgressWriteStream(hashing, counter.Add))
                    {
                        if (key is null) input.CopyTo(counting, 1 << 20);
                        else BackupObject.Open(key, input, counting, Convert.FromHexString(e.Hash));
                        if (Convert.ToHexString(hashing.Hash()).ToLowerInvariant() != e.Hash)
                            throw new InvalidDataException(T("Fichier de sauvegarde altéré : ", "Altered backup file: ") + e.Path);
                    }
                    File.Move(partial, dest);
                }
                catch (System.Security.Cryptography.CryptographicException) { throw new InvalidDataException(T("Fichier de sauvegarde altéré : ", "Altered backup file: ") + e.Path); }
                finally { if (File.Exists(partial)) File.Delete(partial); }
                counter.End();
            }
            counter.Finish(snapshot.Entries.Count);
            // Le dossier restauré doit avoir un journal valide.
            var journal = FolderJournal.Load(destination);
            if (journal.Current.FolderId != snapshot.FolderId) throw new InvalidDataException(T("Le journal restauré concerne un autre dossier.", "The restored journal belongs to another folder."));
            return snapshot.Entries.Count;
        }
        finally { if (key is not null) CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>Copie de la clé personnelle (chiffrée par le code personnel) d'un dossier personnel sauvegardé.</summary>
    public static string PersonalPrivateCopy(string disk, Guid folderId) => Path.Combine(FolderRoot(disk, folderId), PersonalFolder.PrivateFileName);

    private static string ObjectPath(string root, string hash)
    {
        if (hash.Length != 64 || !hash.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'))
            throw new InvalidDataException(T("Empreinte invalide.", "Invalid fingerprint."));
        return Path.Combine(root, "objets", hash[..2], hash);
    }

    /// <summary>
    /// Garde le dernier instantané de chacun des 14 derniers jours sauvegardés et de chacune des 8 semaines précédentes,
    /// puis efface les objets qui ne servent plus.
    /// </summary>
    private static void Prune(string root)
    {
        var dir = Path.Combine(root, "instantanes");
        var all = Directory.GetFiles(dir, "*.json").Order(StringComparer.Ordinal)
            .Select(p => (Path: p, Snap: JsonSerializer.Deserialize<Snapshot>(File.ReadAllBytes(p), Json.Options)!)).ToList();
        var keep = KeepSet(all.Select(x => (x.Path, x.Snap.Taken)).ToList());
        if (keep.Count == all.Count) return;
        foreach (var x in all.Where(x => !keep.Contains(x.Path))) File.Delete(x.Path);
        var used = all.Where(x => keep.Contains(x.Path)).SelectMany(x => x.Snap.Entries.Select(e => e.Hash)).ToHashSet();
        foreach (var obj in Directory.EnumerateFiles(Path.Combine(root, "objets"), "*", SearchOption.AllDirectories).ToList())
            if (!used.Contains(Path.GetFileName(obj))) File.Delete(obj);
    }

    /// <summary>Instantanés gardés : le plus récent de chaque jour (14 jours), puis de chaque semaine (8 semaines).</summary>
    public static HashSet<string> KeepSet(IReadOnlyList<(string Path, DateTimeOffset Taken)> snapshots)
    {
        var newestFirst = snapshots.OrderByDescending(s => s.Taken).ToList();
        var keep = new HashSet<string>();
        var days = newestFirst.GroupBy(s => s.Taken.UtcDateTime.Date).Take(KeptDaily).ToList();
        foreach (var d in days) keep.Add(d.First().Path);
        var oldestDaily = days.Count == KeptDaily ? days[^1].Key : DateTime.MinValue;
        foreach (var w in newestFirst.Where(s => s.Taken.UtcDateTime.Date < oldestDaily)
                     .GroupBy(s => System.Globalization.ISOWeek.GetYear(s.Taken.UtcDateTime) * 100 + System.Globalization.ISOWeek.GetWeekOfYear(s.Taken.UtcDateTime))
                     .Take(KeptWeekly))
            keep.Add(w.First().Path);
        return keep;
    }

    // ---------- Traces de sauvegarde sur le partage ----------

    public static string MarkerDirectory(string folder) => Path.Combine(folder, FolderJournal.MetaDirectory, "sauvegardes");

    /// <summary>Note sur le partage que ce compte vient de sauvegarder le dossier (un fichier par compte, remplacé à chaque fois).</summary>
    public static void WriteMarker(string folder, string sid, DateTimeOffset? taken = null)
    {
        var dir = MarkerDirectory(folder);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, sid + ".json");
        File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(new BackupMarker(sid, Environment.MachineName, taken ?? DateTimeOffset.UtcNow), Json.Options));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>Dernière sauvegarde du dossier, tous comptes confondus (null : jamais sauvegardé).</summary>
    public static BackupMarker? LatestMarker(string folder)
    {
        var dir = MarkerDirectory(folder);
        if (!Directory.Exists(dir)) return null;
        BackupMarker? latest = null;
        foreach (var f in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                var m = JsonSerializer.Deserialize<BackupMarker>(File.ReadAllBytes(f), Json.Options);
                if (m is not null && (latest is null || m.Taken > latest.Taken)) latest = m;
            }
            catch (Exception ex) when (ex is JsonException or IOException) { }
        }
        return latest;
    }

    // ---------- Clé de sauvegarde des dossiers personnels ----------

    private static byte[] PersonalKey(string root, Guid folderId, IMemberKeyProtector protector, IReadOnlyList<RecoveryPublicKey> personalKeys)
    {
        if (personalKeys.Count == 0) throw new ArgumentException(T("Aucune clé personnelle pour ce dossier personnel.", "No personal key for this personal folder."));
        var path = Path.Combine(root, KeyFileName);
        byte[] key;
        BackupKeyFile? existing = File.Exists(path) ? JsonSerializer.Deserialize<BackupKeyFile>(File.ReadAllBytes(path), Json.Options) : null;
        if (existing is null) key = Primitives.RandomKey();
        else
        {
            key = existing.Envelopes.Where(e => e.Sid == protector.CurrentUserSid).Select(e => protector.TryUnprotect(e.Envelope)).FirstOrDefault(k => k is not null)
                ?? throw new UnauthorizedAccessException(T("La clé de sauvegarde de ce dossier personnel a été créée par un autre compte.", "The backup key of this personal folder was created by another account."));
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
        var file = JsonSerializer.Deserialize<BackupKeyFile>(File.ReadAllBytes(path), Json.Options) ?? throw new InvalidDataException(T("Clé de sauvegarde illisible.", "Unreadable backup key."));
        if (personalCode is not null)
        {
            var pub = personalCode.ExportSubjectPublicKeyInfo();
            var e = file.Envelopes.FirstOrDefault(x => x.RecoveryPublicKey is not null && x.RecoveryPublicKey.AsSpan().SequenceEqual(pub))
                ?? throw new UnauthorizedAccessException(T("Ce code personnel n'ouvre pas cette sauvegarde (code remplacé depuis ?).", "This personal code does not open this backup (code replaced since?)."));
            return RecoveryKeys.Unwrap(personalCode, e.Envelope);
        }
        if (protector is not null)
            foreach (var e in file.Envelopes.Where(x => x.Sid == protector.CurrentUserSid))
                if (protector.TryUnprotect(e.Envelope) is { } k) return k;
        throw new UnauthorizedAccessException(T("Sauvegarde d'un dossier personnel : il faut le compte de son propriétaire ou son code personnel.", "Backup of a personal folder: it needs its owner's account or personal code."));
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
