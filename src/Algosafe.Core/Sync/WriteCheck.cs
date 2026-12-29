using Algosafe.Core.Text;

namespace Algosafe.Core.Sync;

/// <summary>Nature d'un élément contrôlé avant chiffrement : elle décide des droits nécessaires.</summary>
public enum AccessItemKind
{
    /// <summary>Le dossier à chiffrer : il faut pouvoir y créer des fichiers et des sous-dossiers.</summary>
    Root,
    /// <summary>Un sous-dossier : il faut pouvoir lister son contenu.</summary>
    Directory,
    /// <summary>Un fichier en clair : il faut pouvoir le lire, le modifier et le supprimer.</summary>
    File,
}

/// <param name="Name">Chemin relatif au dossier, séparé par « / » (vide pour le dossier lui-même).</param>
public sealed record AccessItem(string PhysicalPath, string Name, AccessItemKind Kind);

/// <summary>Un élément sur lequel les droits manquent.</summary>
/// <param name="CanFix">La personne peut changer les droits de cet élément (propriétaire, contrôle total).</param>
public sealed record AccessIssue(AccessItem Item, bool CanFix);

/// <summary>Droits réels du compte courant sur un élément (Windows : voir WindowsAccess dans l'agent).</summary>
public interface IAccessProbe
{
    /// <summary>Les droits nécessaires sont-ils accordés ? Ne modifie rien. Un fichier ouvert ailleurs n'est pas un défaut de droits.</summary>
    bool IsAllowed(AccessItem item);

    /// <summary>Le compte peut-il changer les autorisations de cet élément ?</summary>
    bool CanChangeRights(AccessItem item);
}

/// <summary>
/// Contrôle des droits AVANT de chiffrer (0.57.0) : chaque original doit pouvoir être remplacé par sa version chiffrée.
/// Sans ce contrôle, les refus n'apparaissaient qu'à la fin, une fois le dossier à moitié chiffré.
/// </summary>
public static class WriteCheck
{
    /// <summary>Tout ce qu'il faut contrôler pour chiffrer sur place <paramref name="folder"/>.</summary>
    public static List<AccessItem> Items(string folder, IEnumerable<string> files, IEnumerable<string> unreadable) =>
        [new AccessItem(folder, "", AccessItemKind.Root),
         .. unreadable.Select(d => new AccessItem(d, NameOf(folder, d), AccessItemKind.Directory)),
         .. files.Select(f => new AccessItem(f, NameOf(folder, f), AccessItemKind.File))];

    /// <summary>Éléments sur lesquels les droits manquent.</summary>
    /// <param name="refused">Éléments (chemins physiques) dont la correction a déjà échoué : plus proposée.</param>
    /// <exception cref="OperationCanceledException">Arrêt demandé.</exception>
    public static List<AccessIssue> Run(IReadOnlyList<AccessItem> items, IAccessProbe probe, IReadOnlySet<string>? refused = null,
        IProgress<WorkProgress>? progress = null, CancellationToken cancel = default)
    {
        var issues = new List<AccessIssue>();
        var counter = new ProgressCounter(progress, items.Count, items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            counter.Begin(i, items[i].Name, 0, 1);
            if (!probe.IsAllowed(items[i]))
                issues.Add(new AccessIssue(items[i], refused?.Contains(items[i].PhysicalPath) != true && probe.CanChangeRights(items[i])));
            counter.End();
        }
        counter.Finish(items.Count);
        return issues;
    }

    internal static string NameOf(string folder, string path) => Path.GetRelativePath(folder, path).Replace(Path.DirectorySeparatorChar, '/');
}
