using Algosafe.Core.Keys;
using Algosafe.Core.Text;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Sync;

/// <summary>
/// Réparation d'un dossier Algosafe rangé dans un dossier chiffré ensuite (jusqu'à la 0.50.0) : le chiffrement du dossier
/// englobant prenait les fichiers du dossier rangé dedans (ses .sec, son journal .algosafe, ses sous-dossiers) pour des
/// fichiers en clair, les chiffrait une seconde fois dans le dossier englobant puis les retirait de leur place. Le dossier
/// rangé dedans devenait injoignable, mais rien n'était perdu : chaque fichier est intact, déchiffrable dans le dossier
/// englobant. <see cref="Restore"/> remet ces fichiers, octet pour octet, à leur place sur le partage, puis met leur copie
/// du dossier englobant à la corbeille de celui-ci.
/// </summary>
public static class NestedFolderRepair
{
    /// <summary>Dossier Algosafe retrouvé dans le dossier englobant : son chemin, son nombre de fichiers et leur taille.</summary>
    public sealed record Nested(string LogicalPath, int Files, long Bytes);

    /// <summary>Fichiers remis en place, ceux qui ont échoué (raison) ; <paramref name="Trashed"/> : copie du dossier englobant mise à la corbeille.</summary>
    public sealed record Result(int Restored, long Bytes, List<(string Path, string Reason)> Failed, bool Trashed);

    private static readonly string Marker = "/" + FolderJournal.MetaDirectory + "/journal/";

    /// <summary>Extension des copies en cours d'écriture, renommées une fois complètes.</summary>
    private const string Partial = ".algosafe-remise";

    /// <summary>
    /// Dossiers Algosafe chiffrés par erreur dans <paramref name="entries"/> (les fichiers d'un dossier englobant) : un
    /// chemin « X/.algosafe/journal/… » désigne le dossier « X ». Seuls les plus hauts sont gardés.
    /// </summary>
    public static List<Nested> Find(IEnumerable<RemoteEntry> entries)
    {
        var list = entries.ToList();
        var prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in list)
        {
            var i = e.Name.IndexOf(Marker, StringComparison.OrdinalIgnoreCase);
            if (i > 0) prefixes.Add(e.Name[..i]);
        }
        return prefixes
            .Where(p => !prefixes.Any(q => !FolderPaths.Same(p, q) && FolderPaths.IsUnder(p, q)))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Select(p =>
            {
                var under = list.Where(e => FolderPaths.IsUnder(e.Name, p)).ToList();
                return new Nested(p, under.Count, under.Sum(e => e.Length));
            })
            .ToList();
    }

    /// <summary>Emplacement d'origine sur le partage du dossier <paramref name="logicalPath"/> rangé dans <paramref name="folder"/>.</summary>
    public static string TargetOf(SecureFolder folder, string logicalPath) => TargetOf(folder.Path, logicalPath);

    /// <summary>Emplacement d'origine sur le partage du dossier <paramref name="logicalPath"/> rangé dans le dossier du partage <paramref name="sharePath"/>.</summary>
    public static string TargetOf(string sharePath, string logicalPath) =>
        Path.Combine(new[] { sharePath }.Concat(logicalPath.Split('/', StringSplitOptions.RemoveEmptyEntries)).ToArray());

    /// <summary>
    /// Remet le dossier <paramref name="nested"/> à sa place. Le journal passe en premier : dès qu'il est en place, le
    /// dossier est reconnu comme dossier Algosafe et l'agent ne prend plus ses fichiers pour des fichiers en clair. Un
    /// fichier déjà présent à l'arrivée est gardé s'il est identique, sinon il n'est pas écrasé (échec signalé). La copie
    /// du dossier englobant n'est mise à la corbeille que si tout est en place ; on peut relancer après un échec.
    /// </summary>
    public static Result Restore(SecureFolder folder, Nested nested, IProgress<WorkProgress>? progress = null, CancellationToken cancel = default)
    {
        var parts = nested.LogicalPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p is "." or ".." || p.Contains('\\') || p.Contains(':'))
            || Guid.TryParse(parts[0], out _) || parts[0].Equals(FolderJournal.MetaDirectory, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(T($"Emplacement impossible : {nested.LogicalPath}", $"Impossible location: {nested.LogicalPath}"));
        var root = TargetOf(folder, nested.LogicalPath);
        var entries = folder.List().Where(e => FolderPaths.IsUnder(e.Name, nested.LogicalPath) && !FolderPaths.Same(e.Name, nested.LogicalPath))
            .OrderBy(e => e.Name.StartsWith(nested.LogicalPath + Marker, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var failed = new List<(string, string)>();
        int done = 0;
        long bytes = 0;
        var counter = new ProgressCounter(progress, entries.Sum(e => e.Length + 64 * 1024), entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            if (cancel.IsCancellationRequested) break;
            var e = entries[i];
            counter.Begin(i, e.Name, e.Length, e.Length + 64 * 1024);
            var rel = e.Name[(nested.LogicalPath.Length + 1)..].Split('/', StringSplitOptions.RemoveEmptyEntries);
            var dest = Path.Combine(new[] { root }.Concat(rel).ToArray());
            var tmp = dest + Partial;
            try
            {
                if (rel.Any(p => p is "." or ".." || p.Contains('\\') || p.Contains(':')))
                    throw new InvalidDataException(T("Nom impossible.", "Impossible name."));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                using (var output = new FileStream(tmp, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                {
                    folder.DecryptTo(e.FileId, output);
                    output.Flush(true);
                }
                if (File.Exists(dest))
                {
                    if (!SameContent(dest, tmp))
                        throw new IOException(T("Un autre fichier occupe déjà cette place : il n'est pas écrasé.", "Another file is already in this place: it is not overwritten."));
                    File.Delete(tmp);
                }
                else
                {
                    File.SetLastWriteTimeUtc(tmp, e.Modified.UtcDateTime);
                    File.Move(tmp, dest);
                }
                done++;
                bytes += e.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
                failed.Add((e.Name, ex.Message));
            }
            counter.End();
        }
        bool trashed = false;
        if (!cancel.IsCancellationRequested && failed.Count == 0 && done == entries.Count && FolderJournal.Exists(root))
        {
            counter.Finish(entries.Count);
            if (folder.FindDirectory(nested.LogicalPath) is { } dir)
            {
                folder.DeleteDirectory(dir.DirId);
                trashed = true;
            }
        }
        return new Result(done, bytes, failed, trashed);
    }

    private static bool SameContent(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var fa = File.OpenRead(a);
        using var fb = File.OpenRead(b);
        return System.Security.Cryptography.SHA256.HashData(fa).AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(fb));
    }
}
