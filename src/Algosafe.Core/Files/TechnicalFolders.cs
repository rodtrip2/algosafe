using Algosafe.Core.Fleet;
using Algosafe.Core.Services;

namespace Algosafe.Core.Files;

/// <summary>
/// Dossiers techniques d'Algosafe à côté des dossiers chiffrés d'un partage : annuaire, liste des services, réglages du
/// parc, fiches de présence. Ils ne contiennent rien de secret (clés privées chiffrées, données publiques signées), mais
/// n'ont pas à encombrer l'Explorateur : ils sont marqués « cachés ». Seul l'attribut change, pas le contenu ni le format.
/// </summary>
public static class TechnicalFolders
{
    public const string Directory = ".algosafe-annuaire";

    public static readonly string[] Names = [Directory, ServiceDirectory.DefaultName, FleetDirectory.DefaultName, Presence.DirectoryName];

    /// <summary>
    /// Nom d'un dossier technique (comparaison sans tenir compte de la casse). Ces dossiers ne sont jamais chiffrés comme
    /// des fichiers en clair : les agents des autres postes doivent pouvoir les lire sur le partage.
    /// </summary>
    public static bool IsTechnical(string name) => Names.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Marque cachés les dossiers techniques présents dans <paramref name="parent"/> ; renvoie le nombre de dossiers changés.</summary>
    public static int Hide(string parent)
    {
        int changed = 0;
        foreach (var name in Names)
        {
            var path = Path.Combine(parent, name);
            try
            {
                var info = new DirectoryInfo(path);
                if (!info.Exists || info.Attributes.HasFlag(FileAttributes.Hidden)) continue;
                info.Attributes |= FileAttributes.Hidden;
                changed++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // droits insuffisants : sans gravité
        }
        return changed;
    }
}
