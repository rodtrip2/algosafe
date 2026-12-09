using Algosafe.Core.Sync;

namespace Algosafe.Agent;

/// <summary>
/// Emplacement d'un dossier au sens de son journal (0.39.0, <see cref="FolderLocation"/>) vu depuis ce poste : lecteurs
/// réseau ramenés à \\serveur\partage, racines des stockages en ligne et des partages WebDAV de ce poste.
/// </summary>
internal static class Places
{
    /// <summary>Racines supplémentaires (essais).</summary>
    internal static List<string> TestRoots { get; } = [];

    public static IEnumerable<string> Roots()
    {
        var roots = new List<string>(TestRoots);
        try { roots.AddRange(Algosafe.Core.Files.CloudStorage.Roots().Select(r => r.Path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        try { roots.AddRange(RemoteShares.All().Select(RemoteShares.MirrorOf)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        return roots;
    }

    /// <summary>Chemin complet, lecteur réseau remplacé par \\serveur\partage.</summary>
    public static string Resolve(string path)
    {
        try { return InstallKitDialog.UncPath(path).TrimEnd('\\', '/'); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
    }

    /// <summary>Emplacement (null : chemin local ordinaire, non contrôlé).</summary>
    public static string? KeyOf(string path) => FolderLocation.KeyOf(Resolve(path), Roots());

    /// <summary>
    /// <paramref name="path"/> (\\serveur\partage\…) écrit comme <paramref name="reference"/> s'il passe par un lecteur
    /// réseau : un déplacement se fait entre deux chemins de même forme.
    /// </summary>
    public static string SameFormAs(string path, string reference)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(reference));
            if (root is not { Length: >= 2 } || root[1] != ':') return path;
            var unc = Resolve(root).TrimEnd('\\');
            if (unc.Length < 3 || !path.StartsWith(unc + "\\", StringComparison.OrdinalIgnoreCase)) return path;
            return Path.Combine(root, path[(unc.Length + 1)..]);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or IOException) { return path; }
    }
}
