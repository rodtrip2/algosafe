namespace Algosafe.Core.Sync;

/// <summary>
/// Versions de fichiers (identifiant + empreinte de version) que ce poste a déjà vues valides dans un dossier, gardées
/// sur le poste, une par ligne, dans <c>%LOCALAPPDATA%\Algosafe\versions-connues\&lt;dossier&gt;.txt</c>.
/// <para>
/// L'état de synchronisation ne retient que la version actuelle de chaque fichier. Après le retrait d'un membre, ses
/// fichiers chiffrés avec l'ancienne clé ne sont lisibles que si le poste les connaissait (<see cref="SecureFolder.CheckAuthorStillAllowed"/>) :
/// sans cette mémoire, ses anciennes versions et ce qu'il a mis à la corbeille restaient illisibles pour toujours, faute de
/// pouvoir être rechiffrés. Une version entre ici quand le poste l'a eue comme version actuelle, ou quand un administrateur
/// de ce poste retire l'accès de quelqu'un (tout ce qui est sur le partage juste avant le retrait).
/// </para>
/// </summary>
public sealed class KnownVersions
{
    private readonly string _path;
    private readonly object _gate = new();
    private HashSet<string>? _set;

    public KnownVersions(string path) => _path = path;

    public static KnownVersions For(Guid folderId) => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Algosafe", "versions-connues", folderId + ".txt"));

    private static string Key(Guid id, string tag) => id.ToString("N") + " " + tag;

    private HashSet<string> Set()
    {
        if (_set is not null) return _set;
        var set = new HashSet<string>(StringComparer.Ordinal);
        try { if (File.Exists(_path)) foreach (var l in File.ReadLines(_path)) if (l.Length > 0) set.Add(l.Trim()); }
        catch (IOException) { }
        return _set = set;
    }

    public bool Contains(Guid id, string tag)
    {
        lock (_gate) return Set().Contains(Key(id, tag));
    }

    /// <summary>Ajoute des versions ; seules les nouvelles sont écrites. Renvoie leur nombre.</summary>
    public int Add(IEnumerable<(Guid Id, string Tag)> versions)
    {
        lock (_gate)
        {
            var set = Set();
            var added = versions.Select(v => Key(v.Id, v.Tag)).Where(set.Add).ToList();
            if (added.Count == 0) return 0;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.AppendAllLines(_path, added);
            }
            catch (IOException) { foreach (var k in added) set.Remove(k); return 0; } // réessayé au prochain passage
            return added.Count;
        }
    }
}
