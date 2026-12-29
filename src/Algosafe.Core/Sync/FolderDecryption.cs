using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Algosafe.Core.Keys;
using Algosafe.Core.Text;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Sync;

/// <summary>Marque signée « chiffrement retiré » d'un dossier, vérifiée avec son journal de clés.</summary>
/// <param name="Finished">Faux pendant l'opération (les postes des membres attendent), vrai une fois les fichiers en clair.</param>
public sealed record DecryptionMark(Guid FolderId, string Sid, DateTimeOffset At, bool Finished);

/// <summary>
/// Retirer le chiffrement d'un dossier (l'inverse de <see cref="FolderImport"/>) : réservé aux administrateurs du dossier.
/// <list type="number">
/// <item>Une marque signée <c>.algosafe\dechiffrement.json</c> prévient les postes des membres, qui cessent de synchroniser.</item>
/// <item>Chaque fichier est déchiffré (signature vérifiée) dans <c>.algosafe\en-clair\&lt;chemin réel&gt;</c>, puis son .sec est effacé.
/// On peut arrêter et reprendre : ce qui est déjà en clair n'est pas refait.</item>
/// <item>Quand il ne reste plus aucun fichier chiffré, les répertoires chiffrés sont retirés, l'arborescence en clair prend leur place,
/// les versions précédentes, la corbeille et le journal d'activité (chiffrés) sont effacés, et <c>.algosafe</c> devient
/// <c>.algosafe-dechiffre</c> : il ne garde que le journal de clés et la marque, pour que les postes restés hors ligne
/// sachent, à leur retour, que la disparition des fichiers chiffrés est voulue.</item>
/// </list>
/// Le chemin du dossier sur le partage ne change pas.
/// </summary>
public static class FolderDecryption
{
    /// <summary>Ce qui reste d'Algosafe dans un dossier dont le chiffrement a été retiré (journal de clés et marque).</summary>
    public const string ArchiveDirectory = ".algosafe-dechiffre";
    private const string MarkerFile = "dechiffrement.json";
    private const string StagingDirectory = "en-clair";
    private const string TempSuffix = ".algosafe-tmp";

    /// <param name="Blockers">Raisons de refuser (vide : on peut y aller).</param>
    /// <param name="Versions">Versions précédentes chiffrées, effacées à la fin.</param>
    /// <param name="TrashItems">Éléments de la corbeille d'Algosafe, effacés à la fin.</param>
    public sealed record Survey(int Files, long Bytes, int Directories, int Versions, int TrashItems, int OtherMembers, bool Resuming, List<string> Blockers);

    /// <summary>Résultat d'un passage. <paramref name="Finished"/> : plus rien de chiffré, le dossier n'est plus un dossier Algosafe.</summary>
    public sealed record Result(int Decrypted, long Bytes, List<(string Path, string Reason)> Failed, int NotDone, bool Finished);

    private sealed record MarkerFileContent(Guid FolderId, string Sid, long At, bool Finished, byte[] Signature);

    private static string Meta(string folder) => Path.Combine(folder, FolderJournal.MetaDirectory);
    private static string Staging(string folder) => Path.Combine(Meta(folder), StagingDirectory);

    /// <summary>Inventaire avant l'opération, avec les raisons de refuser.</summary>
    public static Survey Inspect(SecureFolder folder)
    {
        var blockers = new List<string>();
        var me = folder.Journal.Current.Member(folder.MySid);
        if (me is null || !me.Role.IsAdmin())
            blockers.Add(T("Seuls le propriétaire et les co-administrateurs du dossier peuvent retirer son chiffrement.",
                           "Only the folder's owner and co-administrators can remove its encryption."));
        else if (!folder.CanWrite)
            blockers.Add(T("Votre clé de signature n'est pas disponible sur ce poste.", "Your signing key is not available on this PC."));
        var errors = new List<string>();
        var (dirs, files) = folder.Scan(errors);
        if (errors.Count > 0)
            blockers.Add(T($"{errors.Count} élément(s) illisible(s) ; ils seraient perdus. Réglez-les d'abord (menu « Vérifier ») : ",
                           $"{errors.Count} unreadable item(s); they would be lost. Fix them first (\"Verify\" menu): ")
                         + string.Join(" ; ", errors.Take(3)) + (errors.Count > 3 ? "…" : ""));
        int versions = Count(Path.Combine(Meta(folder.Path), "versions"), "*.sec");
        int trash = Directory.Exists(Path.Combine(Meta(folder.Path), "corbeille"))
            ? Directory.EnumerateFileSystemEntries(Path.Combine(Meta(folder.Path), "corbeille")).Count() : 0;
        return new Survey(files.Count, files.Sum(f => f.Length), dirs.Count, versions, trash,
            folder.Journal.Current.Members.Count(m => m.Sid != folder.MySid), File.Exists(Path.Combine(Meta(folder.Path), MarkerFile)), blockers);
    }

    private static int Count(string dir, string pattern) =>
        Directory.Exists(dir) ? Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories).Count() : 0;

    /// <summary>
    /// Déchiffre tout le dossier sur place. Un fichier refusé (signature invalide, modifié pendant l'opération) reste chiffré
    /// et figure dans <see cref="Result.Failed"/> : rien n'est alors finalisé, on peut relancer. Un arrêt demandé par
    /// <paramref name="cancel"/> prend effet entre deux fichiers.
    /// </summary>
    /// <param name="progress">Avancement en octets déchiffrés, signalé aussi pendant un gros fichier.</param>
    /// <exception cref="UnauthorizedAccessException">L'utilisateur n'est pas administrateur du dossier.</exception>
    public static Result Run(SecureFolder folder, IProgress<WorkProgress>? progress = null, CancellationToken cancel = default)
    {
        if (folder.Journal.Current.Member(folder.MySid) is not { } me || !me.Role.IsAdmin())
            throw new UnauthorizedAccessException(T("Seuls le propriétaire et les co-administrateurs du dossier peuvent retirer son chiffrement.",
                                                    "Only the folder's owner and co-administrators can remove its encryption."));
        folder.RequireAccess();
        WriteMarker(folder, finished: false);
        var staging = Staging(folder.Path);
        Directory.CreateDirectory(staging);
        int decrypted = 0;
        long bytes = 0;
        var failed = new List<(string, string)>();
        // Un membre a pu écrire juste avant de voir la marque : on repasse tant qu'il reste des fichiers chiffrés (3 fois au plus).
        for (int pass = 0; pass < 3; pass++)
        {
            failed.Clear();
            var errors = new List<string>();
            var (dirs, files) = folder.Scan(errors);
            failed.AddRange(errors.Select(e => (e, T("illisible", "unreadable"))));
            foreach (var d in dirs) Directory.CreateDirectory(StagedPath(staging, d.Path));
            MovePlainFiles(folder, staging);
            var counter = new ProgressCounter(progress, files.Sum(Weight), files.Count);
            for (int i = 0; i < files.Count; i++)
            {
                var e = files[i];
                counter.Begin(i, e.Name, e.Length, Weight(e));
                if (cancel.IsCancellationRequested)
                    return new Result(decrypted, bytes, failed, files.Count - i, Finished: false);
                try
                {
                    DecryptOne(folder, staging, e, counter.Add);
                    decrypted++;
                    bytes += e.Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
                                               or System.Security.Cryptography.CryptographicException)
                {
                    failed.Add((e.Name, ex.Message));
                }
                counter.End();
            }
            counter.Finish(files.Count);
            if (failed.Count > 0) return new Result(decrypted, bytes, failed, 0, Finished: false);
            var (leftDirs, leftFiles) = folder.Scan();
            if (leftFiles.Count > 0) continue;
            Finish(folder, leftDirs);
            return new Result(decrypted, bytes, failed, 0, Finished: true);
        }
        return new Result(decrypted, bytes, [(T("(dossier)", "(folder)"), T("des fichiers chiffrés continuent d'arriver : relancez dans quelques minutes", "encrypted files keep arriving: try again in a few minutes"))], 0, Finished: false);
    }

    private static string StagedPath(string staging, string logical) =>
        logical.Length == 0 ? staging : Path.Combine(staging, logical.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Poids d'un fichier dans la barre : sa taille, plus un forfait pour l'ouverture et le déplacement sur le partage.</summary>
    private static long Weight(RemoteEntry e) => e.Length + FolderImport.PerFileCost;

    private static void DecryptOne(SecureFolder folder, string staging, RemoteEntry e, Action<long>? progress = null)
    {
        var sec = folder.Locate(e.FileId) ?? throw new FileNotFoundException(T("Fichier absent du partage.", "File missing from the share."));
        var tag = SecureFolder.TagOf(sec);
        var target = StagedPath(staging, e.Name);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var tmp = target + TempSuffix;
        try
        {
            RemoteEntry written;
            using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                written = folder.DecryptTo(e.FileId, progress is null ? output : new ProgressWriteStream(output, progress));
            File.SetLastWriteTimeUtc(tmp, written.Modified.UtcDateTime);
            // Remplacé sur le partage pendant le déchiffrement : la version en clair serait déjà dépassée.
            if (!File.Exists(sec) || SecureFolder.TagOf(sec) != tag)
                throw new IOException(T("modifié pendant le déchiffrement : relancez", "modified during decryption: try again"));
            File.Move(tmp, target, overwrite: true);
            Files.FileMarking.Apply(target, written.Marks);
        }
        finally { try { File.Delete(tmp); } catch (IOException) { } }
        File.Delete(sec);
    }

    /// <summary>Fichiers déposés en clair dans un sous-dossier chiffré : rangés avec les autres, à leur chemin réel.</summary>
    private static void MovePlainFiles(SecureFolder folder, string staging)
    {
        foreach (var p in folder.FindPlainFiles())
        {
            if (!p.LogicalPath.Contains('/') && string.Equals(Path.GetDirectoryName(p.PhysicalPath)?.TrimEnd('\\', '/'), folder.Path.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                continue; // déjà à la racine, à sa place
            var target = FreeName(StagedPath(staging, p.LogicalPath));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(p.PhysicalPath, target);
        }
    }

    /// <summary>Plus rien de chiffré : l'arborescence en clair prend la place des répertoires chiffrés.</summary>
    private static void Finish(SecureFolder folder, List<RemoteDirectory> dirs)
    {
        // Répertoires chiffrés (identifiant + .algosafe-dossier), les plus profonds d'abord.
        foreach (var d in dirs.OrderByDescending(d => d.PhysicalPath.Length))
        {
            if (!Directory.Exists(d.PhysicalPath)) continue;
            foreach (var name in new[] { SecureFolder.DirectoryMetaFile, "desktop.ini", "thumbs.db" })
            {
                var f = Path.Combine(d.PhysicalPath, name);
                if (File.Exists(f)) { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
            }
            if (!Directory.EnumerateFileSystemEntries(d.PhysicalPath).Any()) Directory.Delete(d.PhysicalPath);
        }
        // Les fichiers redeviennent ordinaires : l'avis « Fichiers chiffrés par Algosafe » n'a plus lieu d'être.
        Files.ShareView.RemoveNotice(folder.Path);
        var staging = Staging(folder.Path);
        MoveInto(staging, folder.Path);
        Directory.Delete(staging, recursive: true);

        // Métadonnées chiffrées devenues inutiles : versions, corbeille, activité, marques… Seuls restent le journal et la marque.
        var meta = Meta(folder.Path);
        foreach (var sub in Directory.GetDirectories(meta))
            if (!Path.GetFileName(sub).Equals("journal", StringComparison.OrdinalIgnoreCase)) DeleteTree(sub);
        foreach (var f in Directory.GetFiles(meta))
            if (!Path.GetFileName(f).Equals(MarkerFile, StringComparison.OrdinalIgnoreCase)) { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
        WriteMarker(folder, finished: true);
        var archive = Path.Combine(folder.Path, ArchiveDirectory);
        if (Directory.Exists(archive)) DeleteTree(archive); // reste d'un retrait plus ancien
        Directory.Move(meta, archive);
        try { new DirectoryInfo(archive).Attributes |= FileAttributes.Hidden; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void DeleteTree(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, recursive: true);
    }

    /// <summary>Déplace le contenu de <paramref name="source"/> dans <paramref name="dest"/> ; un nom déjà pris reçoit un suffixe.</summary>
    private static void MoveInto(string source, string dest)
    {
        foreach (var dir in Directory.GetDirectories(source))
        {
            var target = Path.Combine(dest, Path.GetFileName(dir));
            if (Directory.Exists(target)) { MoveInto(dir, target); Directory.Delete(dir); }
            else Directory.Move(dir, FreeName(target));
        }
        foreach (var file in Directory.GetFiles(source))
            File.Move(file, FreeName(Path.Combine(dest, Path.GetFileName(file))));
    }

    private static string FreeName(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    // ---------- Marque signée ----------

    private static byte[] MarkerBytes(Guid folderId, string sid, long at, bool finished)
    {
        var sidBytes = Encoding.UTF8.GetBytes(sid);
        using var ms = new MemoryStream();
        ms.Write("ALGS-dechiffrement-v1"u8);
        ms.Write(folderId.ToByteArray());
        Span<byte> n = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(n, sidBytes.Length);
        ms.Write(n[..4]);
        ms.Write(sidBytes);
        BinaryPrimitives.WriteInt64BigEndian(n, at);
        ms.Write(n);
        ms.WriteByte(finished ? (byte)1 : (byte)0);
        return ms.ToArray();
    }

    private static void WriteMarker(SecureFolder folder, bool finished)
    {
        var id = folder.Journal.Current.FolderId;
        long at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var content = new MarkerFileContent(id, folder.MySid, at, finished, folder.SignAsMe(MarkerBytes(id, folder.MySid, at, finished)));
        var path = Path.Combine(Meta(folder.Path), MarkerFile);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(content));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>La marque est-elle signée par un administrateur du dossier d'après ce journal ?</summary>
    public static DecryptionMark? Verify(string markerPath, FolderJournal journal)
    {
        try
        {
            var m = JsonSerializer.Deserialize<MarkerFileContent>(Files.ShareLimits.ReadAllBytes(markerPath, 64 * 1024));
            if (m?.Sid is null || m.Signature is null || m.FolderId != journal.Current.FolderId) return null;
            var member = journal.Current.Member(m.Sid);
            if (member is null || !member.Role.IsAdmin()) return null;
            if (!Signing.SigningPublicKey.Verify(member.SigningPublicKey, MarkerBytes(m.FolderId, m.Sid, m.At, m.Finished), m.Signature)) return null;
            return new DecryptionMark(m.FolderId, m.Sid, DateTimeOffset.FromUnixTimeMilliseconds(m.At), m.Finished);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { return null; }
    }

    /// <summary>
    /// Le chiffrement du dossier <paramref name="folderId"/> est-il en cours de retrait, ou retiré ? Le journal (dans
    /// <c>.algosafe</c> ou, une fois fini, <c>.algosafe-dechiffre</c>) doit être celui épinglé sur ce poste, sans retour en
    /// arrière, et la marque signée par l'un de ses administrateurs. Null : pas de marque valide.
    /// </summary>
    public static DecryptionMark? Check(string folder, PinStore pins, Guid folderId, Func<long, Services.ServiceListRecord?>? services = null)
    {
        foreach (var metaName in new[] { FolderJournal.MetaDirectory, ArchiveDirectory })
        {
            var meta = Path.Combine(folder, metaName);
            var marker = Path.Combine(meta, MarkerFile);
            try
            {
                if (!File.Exists(marker)) continue;
                var pinned = pins.Get(folderId);
                if (pinned is null) return null; // jamais ouvert ici : rien pour vérifier le journal
                var journal = FolderJournal.Load(folder, pinned, services, Path.Combine(meta, "journal"));
                if (journal.Current.FolderId != folderId) return null;
                pins.CheckLatest(folderId.ToString(), journal.Entries.Select(e => e.Hash()).ToList());
                return Verify(marker, journal);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
                                           or System.Security.Cryptography.CryptographicException or ArgumentException)
            {
                return null;
            }
        }
        return null;
    }

    /// <summary>Reste d'un retrait du chiffrement (journal et marque) : effacé quand le dossier est de nouveau chiffré.</summary>
    public static void DeleteArchive(string folder)
    {
        var archive = Path.Combine(folder, ArchiveDirectory);
        if (Directory.Exists(archive)) DeleteTree(archive);
    }
}
