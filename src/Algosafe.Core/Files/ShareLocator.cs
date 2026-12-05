using Algosafe.Core.Keys;
using Algosafe.Core.Services;

namespace Algosafe.Core.Files;

/// <summary>
/// Retrouve la liste des services et l'annuaire d'un dossier du partage. Avant la 0.19.3, ils n'étaient cherchés que
/// juste à côté du dossier : un dossier créé plus bas dans l'arborescence (par exemple « Services\Psychiatrie\Équipe »)
/// ne voyait pas la liste créée plus haut ou à côté d'un autre dossier relié. Rien ne change dans les fichiers : seul
/// l'endroit où l'agent regarde change, et une liste trouvée doit toujours être épinglée (empreinte) sur le poste.
/// </summary>
public static class ShareLocator
{
    /// <summary>
    /// Emplacements « &lt;dossier parent&gt;\<paramref name="name"/> » qui existent, du plus proche (à côté du dossier)
    /// au plus lointain (racine du partage).
    /// </summary>
    public static IEnumerable<string> Up(string folder, string name, Func<string, bool> exists)
    {
        var full = Path.GetFullPath(folder);
        var trimmed = full.TrimEnd('\\', '/');
        if (trimmed.Length == 0) yield break;
        for (var dir = Path.GetDirectoryName(trimmed); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, name);
            if (exists(candidate)) yield return candidate;
        }
    }

    /// <summary>
    /// Liste des services d'un dossier, ou null si aucune n'est trouvée. Ordre : la plus proche des dossiers parents si elle
    /// est déjà épinglée sur ce poste ; sinon une liste épinglée déjà utilisée par un autre dossier relié
    /// (<paramref name="known"/>) ; sinon la plus proche des dossiers parents (son empreinte sera demandée avant usage).
    /// Une liste déposée par n'importe qui plus près du dossier ne remplace donc pas celle que le poste a déjà vérifiée.
    /// </summary>
    public static string? Services(string folder, IEnumerable<string> known, PinStore pins)
    {
        var nearest = Up(folder, ServiceDirectory.DefaultName, ServiceDirectory.Exists).FirstOrDefault();
        if (nearest is not null && ServiceDirectory.IsPinned(nearest, pins)) return nearest;
        foreach (var k in known)
            if (ServiceDirectory.Exists(k) && ServiceDirectory.IsPinned(k, pins)) return k;
        return nearest;
    }

    /// <summary>
    /// Annuaire d'un dossier, ou null si aucun n'est trouvé : celui qui est à côté de la liste des services retenue,
    /// sinon le plus proche des dossiers parents, sinon celui d'un autre dossier relié.
    /// </summary>
    public static string? Directory(string folder, string? servicesPath, IEnumerable<string> known)
    {
        if (servicesPath is not null && Path.GetDirectoryName(Path.GetFullPath(servicesPath).TrimEnd('\\', '/')) is { Length: > 0 } parent)
        {
            var beside = Path.Combine(parent, TechnicalFolders.Directory);
            if (System.IO.Directory.Exists(beside)) return beside;
        }
        return Up(folder, TechnicalFolders.Directory, System.IO.Directory.Exists).FirstOrDefault()
            ?? known.FirstOrDefault(System.IO.Directory.Exists);
    }
}
