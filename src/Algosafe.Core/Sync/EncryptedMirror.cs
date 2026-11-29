using Algosafe.Core.Keys;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Sync;

/// <summary>
/// Copie chiffrée d'un dossier du partage sur le poste, pour le mode parano « disponible hors ligne » : au lieu de garder
/// les fichiers déchiffrés, l'agent garde leurs .sec tels quels (chiffrés et signés), avec le journal de clés et les
/// en-têtes des sous-dossiers. Sans partage, un fichier est déchiffré depuis cette copie à l'ouverture, puis effacé
/// après sa fermeture. Ni la corbeille ni les versions précédentes ne sont copiées.
/// </summary>
/// <remarks>
/// La copie a la même organisation que le partage : <see cref="SecureFolder"/> l'ouvre en lecture seule, avec les mêmes
/// vérifications (journal épinglé, signatures, emplacements signés). Ce n'est pas une sauvegarde.
/// </remarks>
public static class EncryptedMirror
{
    /// <summary>Met la copie à jour : fichiers nouveaux ou changés copiés, disparus retirés. Renvoie les nombres.</summary>
    public static (int Copied, int Removed) Refresh(string share, string mirror)
    {
        if (!Directory.Exists(FolderJournal.JournalDirectory(share)) || !Directory.EnumerateFiles(FolderJournal.JournalDirectory(share)).Any())
            throw new InvalidDataException(T("Pas de journal de clés sur le partage.", "No key journal on the share."));
        int copied = 0, removed = 0;
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Journal de clés : nécessaire pour ouvrir la copie sans partage.
        var journal = FolderJournal.JournalDirectory(share);
        var journalCopy = FolderJournal.JournalDirectory(mirror);
        Directory.CreateDirectory(journalCopy);
        kept.Add(Path.GetFullPath(journalCopy));
        foreach (var f in Directory.GetFiles(journal))
            copied += Copy(f, Path.Combine(journalCopy, Path.GetFileName(f)), kept);

        // Arborescence chiffrée.
        var queue = new Queue<(string Src, string Dst)>();
        queue.Enqueue((share, mirror));
        while (queue.Count > 0)
        {
            var (src, dst) = queue.Dequeue();
            Directory.CreateDirectory(dst);
            kept.Add(Path.GetFullPath(dst));
            foreach (var f in Directory.EnumerateFiles(src))
            {
                var name = Path.GetFileName(f);
                bool isSec = name.EndsWith(".sec", StringComparison.OrdinalIgnoreCase) && Guid.TryParse(Path.GetFileNameWithoutExtension(name), out _);
                if (isSec || (src != share && name.Equals(SecureFolder.DirectoryMetaFile, StringComparison.OrdinalIgnoreCase)))
                    copied += Copy(f, Path.Combine(dst, name), kept);
            }
            foreach (var d in Directory.EnumerateDirectories(src))
                if (Guid.TryParse(Path.GetFileName(d), out _)) queue.Enqueue((d, Path.Combine(dst, Path.GetFileName(d))));
        }

        // Ce qui n'est plus sur le partage.
        foreach (var f in Directory.EnumerateFiles(mirror, "*", SearchOption.AllDirectories).ToList())
            if (!kept.Contains(Path.GetFullPath(f))) { File.Delete(f); removed++; }
        foreach (var d in Directory.EnumerateDirectories(mirror, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).ToList())
            if (!kept.Contains(Path.GetFullPath(d)) && !IsUnderKept(d, journalCopy)) Directory.Delete(d, recursive: true);
        return (copied, removed);
    }

    /// <summary>Efface la copie (mode parano désactivé, dossier retiré, ou trop longtemps sans partage).</summary>
    public static bool Delete(string mirror)
    {
        if (!Directory.Exists(mirror)) return false;
        Directory.Delete(mirror, recursive: true);
        return true;
    }

    /// <summary>Taille de la copie, en octets.</summary>
    public static long Size(string mirror) =>
        Directory.Exists(mirror) ? Directory.EnumerateFiles(mirror, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;

    private static bool IsUnderKept(string dir, string journalCopy)
    {
        var full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar);
        var meta = Path.GetDirectoryName(Path.GetFullPath(journalCopy))!; // …\.algosafe
        return full.Equals(meta, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Copie si absent ou différent (taille ou date) ; écrit à côté puis remplace, pour ne jamais laisser de fichier tronqué.</summary>
    private static int Copy(string src, string dst, HashSet<string> kept)
    {
        kept.Add(Path.GetFullPath(dst));
        var s = new FileInfo(src);
        var d = new FileInfo(dst);
        if (d.Exists && d.Length == s.Length && d.LastWriteTimeUtc == s.LastWriteTimeUtc) return 0;
        var tmp = dst + ".copie";
        File.Copy(src, tmp, overwrite: true);
        File.SetLastWriteTimeUtc(tmp, s.LastWriteTimeUtc);
        File.Move(tmp, dst, overwrite: true);
        return 1;
    }
}
