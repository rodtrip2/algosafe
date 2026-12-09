using Algosafe.Core.Keys;

namespace Algosafe.Core.Sync;

/// <summary>
/// Dossier Algosafe déplacé sur le partage (0.38.0) : autre dossier parent, autre partage ou autre serveur. Le chemin
/// réseau n'est qu'un réglage du poste (agent.json) ; le dossier est reconnu à son identifiant, écrit dans la première
/// entrée de son journal, puis vérifié en entier à sa réouverture. Rien ne change dans le format.
/// </summary>
public static class ShareMove
{
    /// <summary>Nombre de dossiers examinés au plus par une recherche (un partage lent ne doit pas bloquer l'agent).</summary>
    public const int MaxDirectories = 400;

    /// <summary>
    /// Dossiers Algosafe d'identifiant <paramref name="folderId"/> rangés sous <paramref name="places"/>, jusqu'à
    /// <paramref name="depth"/> niveaux (1 : enfants directs). Les dossiers Algosafe eux-mêmes et les dossiers cachés
    /// (« .algosafe… ») ne sont pas parcourus. Plusieurs résultats : une copie du dossier traîne, il faut choisir.
    /// </summary>
    public static List<string> FindById(IEnumerable<string> places, Guid folderId, int depth = 2, int maxDirectories = MaxDirectories)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int budget = maxDirectories;
        var queue = new Queue<(string Dir, int Level)>();
        foreach (var p in places)
        {
            var full = Normalize(p);
            if (full is not null && seen.Add(full)) queue.Enqueue((full, 0));
        }
        while (queue.Count > 0 && budget > 0)
        {
            var (dir, level) = queue.Dequeue();
            IEnumerable<string> children;
            try
            {
                if (!Directory.Exists(dir)) continue;
                children = Directory.EnumerateDirectories(dir).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }
            foreach (var child in children)
            {
                if (budget-- <= 0) break;
                if (Path.GetFileName(child).StartsWith('.')) continue;
                bool isFolder;
                try { isFolder = FolderJournal.Exists(child); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                if (isFolder)
                {
                    if (FolderJournal.FolderIdOnDisk(child) == folderId && seen.Add(Normalize(child)!)) found.Add(child);
                    continue; // son contenu (sous-dossiers chiffrés) n'est pas à parcourir
                }
                if (level + 1 < depth && seen.Add(Normalize(child)!)) queue.Enqueue((child, level + 1));
            }
        }
        return found;
    }

    /// <summary>
    /// Ce qui a changé entre l'ancien et le nouveau chemin : la partie de tête qui diffère, une fois retirée la fin
    /// commune (ex. <c>\\srv1\partage</c> → <c>\\srv2\donnees</c> pour <c>…\Algosafe\Essai</c>). Null si rien ne change.
    /// </summary>
    public static (string OldPrefix, string NewPrefix)? Prefixes(string oldPath, string newPath)
    {
        var a = Split(oldPath);
        var b = Split(newPath);
        int common = 0;
        while (common < a.Count - 1 && common < b.Count - 1
               && string.Equals(a[a.Count - 1 - common], b[b.Count - 1 - common], StringComparison.OrdinalIgnoreCase)) common++;
        var oldPrefix = Join(oldPath, a.Take(a.Count - common));
        var newPrefix = Join(newPath, b.Take(b.Count - common));
        if (string.Equals(oldPrefix, newPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        return (oldPrefix, newPrefix);
    }

    /// <summary>
    /// Chemin <paramref name="path"/> transposé au nouvel emplacement s'il était sous l'ancien (null sinon). Sert aux
    /// autres dossiers reliés et aux chemins retenus (liste des services, annuaire) qui ont déménagé avec lui.
    /// </summary>
    public static string? Map(string path, (string OldPrefix, string NewPrefix) prefixes)
    {
        var p = Split(path);
        var old = Split(prefixes.OldPrefix);
        if (p.Count < old.Count) return null;
        for (int i = 0; i < old.Count; i++)
            if (!string.Equals(p[i], old[i], StringComparison.OrdinalIgnoreCase)) return null;
        var rest = p.Skip(old.Count).ToList();
        if (rest.Count == 0) return prefixes.NewPrefix;
        var head = prefixes.NewPrefix.TrimEnd('\\', '/');
        if (head.EndsWith(':')) head += Path.DirectorySeparatorChar; // « Y: » seul désignerait le dossier courant du lecteur
        return Path.Combine(rest.Prepend(head).ToArray());
    }

    /// <summary>
    /// Chemin retenu à mettre à jour après un déplacement : seulement s'il n'existe plus à l'ancien endroit et existe au
    /// nouveau (sinon il est gardé tel quel, par prudence). Null : rien à changer.
    /// </summary>
    public static string? Moved(string? path, (string OldPrefix, string NewPrefix) prefixes)
    {
        if (string.IsNullOrEmpty(path) || Map(path, prefixes) is not { } mapped) return null;
        try { return !Exists(path) && Exists(mapped) ? mapped : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool Exists(string path) => Directory.Exists(path) || File.Exists(path);

    private static string? Normalize(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd('\\', '/'); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private static List<string> Split(string path) =>
        path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).ToList();

    /// <summary>Recolle des éléments en gardant le début du chemin d'origine (\\serveur, /, lettre de lecteur).</summary>
    private static string Join(string original, IEnumerable<string> parts)
    {
        var sep = original.Contains('\\') ? '\\' : '/';
        var lead = original.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\" : original.StartsWith('/') || original.StartsWith('\\') ? sep.ToString() : "";
        return lead + string.Join(sep, parts);
    }
}
