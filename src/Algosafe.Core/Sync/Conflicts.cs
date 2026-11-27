using System.Text.RegularExpressions;

namespace Algosafe.Core.Sync;

/// <summary>Un conflit : le fichier du partage et la copie « (conflit Utilisateur date) » enregistrée à côté.</summary>
public sealed record ConflictPair(RemoteEntry Original, RemoteEntry Copy, string User, string When);

/// <summary>
/// Résolution des conflits après coup (écran « Conflits » de la maquette) : garder les deux (rien à faire), garder sa version
/// (la copie remplace le fichier, même identifiant, l'ancienne version va dans l'historique) ou garder celle du partage
/// (la copie part dans la corbeille). Tout se fait sur le partage ; les postes suivent à leur prochain passage.
/// </summary>
public static partial class Conflicts
{
    [GeneratedRegex(@"^(?<stem>.*) \(conflit (?<user>.+) (?<when>\d{4}-\d{2}-\d{2} \d{2}h\d{2})\)(?<ext>\.[^./]*)?$")]
    private static partial Regex CopyName();

    public static List<ConflictPair> Find(IReadOnlyList<RemoteEntry> files)
    {
        var byName = files.GroupBy(f => f.Name, FolderPaths.Comparer).ToDictionary(g => g.Key, g => g.First(), FolderPaths.Comparer);
        var pairs = new List<ConflictPair>();
        foreach (var f in files)
        {
            var m = CopyName().Match(FolderPaths.Leaf(f.Name));
            if (!m.Success) continue;
            var original = FolderPaths.Combine(FolderPaths.Parent(f.Name), m.Groups["stem"].Value + m.Groups["ext"].Value);
            if (byName.TryGetValue(original, out var o)) pairs.Add(new ConflictPair(o, f, m.Groups["user"].Value, m.Groups["when"].Value));
        }
        return pairs.OrderBy(p => p.Original.Name, FolderPaths.Comparer).ToList();
    }

    /// <summary>Garder sa version : le contenu de la copie remplace le fichier (même identifiant), la copie va dans la corbeille.</summary>
    public static RemoteEntry KeepCopy(SecureFolder folder, ConflictPair pair)
    {
        var ms = new MemoryStream();
        var info = folder.DecryptTo(pair.Copy.FileId, ms);
        ms.Position = 0;
        var entry = folder.Write(pair.Original.Name, ms, info.Modified, pair.Original.FileId, pair.Original.VersionTag);
        folder.Delete(pair.Copy.FileId, pair.Copy.VersionTag);
        return entry;
    }

    /// <summary>Garder la version du partage : la copie va dans la corbeille.</summary>
    public static void KeepShared(SecureFolder folder, ConflictPair pair) => folder.Delete(pair.Copy.FileId, pair.Copy.VersionTag);
}
