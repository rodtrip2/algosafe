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

/// <summary>
/// Emplacement d'un dossier tel qu'il est signé dans son journal (0.39.0, <see cref="Keys.FolderKeyRecord.Location"/>) :
/// son dossier parent, sans le serveur (le même partage peut être atteint par son nom ou son adresse, ou avoir changé de
/// serveur) ni la racine d'un stockage en ligne (différente sur chaque poste). Éléments séparés par « / ».
/// </summary>
public static class FolderLocation
{
    /// <summary>
    /// Emplacement du dossier <paramref name="sharePath"/> (chemin \\serveur\partage\… déjà résolu, ou sous l'une des
    /// <paramref name="roots"/>). Null : chemin local ordinaire, dont l'emplacement n'est pas contrôlé.
    /// </summary>
    public static string? KeyOf(string sharePath, IEnumerable<string> roots)
    {
        var parts = Split(sharePath);
        if (IsUnc(sharePath)) return parts.Count >= 3 ? string.Join('/', parts.Skip(1).Take(parts.Count - 2)) : null;
        if (RootOf(parts, roots) is not { } root || parts.Count <= root.Count) return null;
        return string.Join('/', parts.Skip(root.Count).Take(parts.Count - root.Count - 1));
    }

    /// <summary>
    /// Chemin du dossier s'il était à l'emplacement <paramref name="location"/> (même serveur ou même stockage que
    /// <paramref name="sharePath"/>, même nom de dossier), ou dans le dossier parent <paramref name="parentPath"/>.
    /// Null si l'emplacement ne se calcule pas ici.
    /// </summary>
    public static string? PathFor(string sharePath, string location, IEnumerable<string> roots)
    {
        var parts = Split(sharePath);
        if (parts.Count == 0) return null;
        var leaf = parts[^1];
        var rel = location.Length == 0 ? Array.Empty<string>() : location.Split('/');
        if (IsUnc(sharePath))
            return parts.Count >= 3 && rel.Length >= 1 ? @"\\" + string.Join('\\', new[] { parts[0] }.Concat(rel).Append(leaf)) : null;
        if (RootOf(parts, roots) is not { } root) return null;
        var head = Join(sharePath, root);
        return Path.Combine(rel.Prepend(head).Append(leaf).ToArray());
    }

    /// <summary>Même emplacement (sans tenir compte des majuscules, comme Windows) ?</summary>
    public static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsUnc(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith(@"\\?\", StringComparison.Ordinal);

    private static List<string> Split(string path) => path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).ToList();

    /// <summary>La plus longue racine qui contient le chemin (éléments comparés sans majuscules).</summary>
    private static List<string>? RootOf(List<string> parts, IEnumerable<string> roots)
    {
        List<string>? best = null;
        foreach (var r in roots)
        {
            var rp = Split(r);
            if (rp.Count == 0 || rp.Count > parts.Count) continue;
            if (!rp.Select((x, i) => string.Equals(x, parts[i], StringComparison.OrdinalIgnoreCase)).All(b => b)) continue;
            if (best is null || rp.Count > best.Count) best = rp;
        }
        return best;
    }

    private static string Join(string original, List<string> root)
    {
        var head = (original.StartsWith('/') ? "/" : "") + string.Join(Path.DirectorySeparatorChar, root);
        return head.EndsWith(':') ? head + Path.DirectorySeparatorChar : head; // « C: » seul désignerait le dossier courant
    }
}
