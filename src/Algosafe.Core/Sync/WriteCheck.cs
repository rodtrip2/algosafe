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

/// <summary>Ce que donnerait le chiffrement d'un élément, tel que Windows le dit avant toute modification.</summary>
public enum AccessState
{
    Allowed,
    /// <summary>Les droits manquent.</summary>
    Denied,
    /// <summary>Les droits suffisent, mais un programme tient le fichier (sur ce poste ou un autre) : il ne pourrait pas être remplacé.</summary>
    InUse,
}

/// <summary>Résultat du contrôle.</summary>
/// <param name="Denied">Éléments sur lesquels les droits manquent.</param>
/// <param name="InUse">Fichiers ouverts par un programme.</param>
public sealed record AccessReport(List<AccessIssue> Denied, List<AccessItem> InUse);

/// <summary>Droits réels du compte courant sur un élément (Windows : voir WindowsAccess dans l'agent).</summary>
public interface IAccessProbe
{
    /// <summary>L'élément peut-il être remplacé maintenant ? Ne modifie rien.</summary>
    AccessState Check(AccessItem item);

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

    /// <summary>
    /// Éléments sur lesquels les droits manquent, et fichiers ouverts par un programme. Ces derniers sont revus une fois à la
    /// fin : un antivirus ou l'indexation ne tient un fichier qu'un instant.
    /// </summary>
    /// <param name="refused">Éléments (chemins physiques) dont la correction a déjà échoué : plus proposée.</param>
    /// <exception cref="OperationCanceledException">Arrêt demandé.</exception>
    public static AccessReport Run(IReadOnlyList<AccessItem> items, IAccessProbe probe, IReadOnlySet<string>? refused = null,
        IProgress<WorkProgress>? progress = null, CancellationToken cancel = default)
    {
        var issues = new List<AccessIssue>();
        var busy = new List<AccessItem>();
        var counter = new ProgressCounter(progress, items.Count, items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            counter.Begin(i, items[i].Name, 0, 1);
            var state = probe.Check(items[i]);
            if (state == AccessState.Denied)
                issues.Add(new AccessIssue(items[i], refused?.Contains(items[i].PhysicalPath) != true && probe.CanChangeRights(items[i])));
            else if (state == AccessState.InUse) busy.Add(items[i]);
            counter.End();
        }
        if (busy.Count > 0)
        {
            cancel.WaitHandle.WaitOne(Files.BusyFile.Pause);
            cancel.ThrowIfCancellationRequested();
            busy.RemoveAll(i => probe.Check(i) != AccessState.InUse);
        }
        counter.Finish(items.Count);
        return new AccessReport(issues, busy);
    }

    internal static string NameOf(string folder, string path) => Path.GetRelativePath(folder, path).Replace(Path.DirectorySeparatorChar, '/');
}
