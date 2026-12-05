namespace Algosafe.Mobile;

/// <summary>
/// Copies en clair des fichiers ouverts, dans le cache privé de l'application : effacées une heure après (comme sur PC),
/// à chaque démarrage ou retour dans l'application.
/// </summary>
public static class PlainCache
{
    public static string Directory => Path.Combine(FileSystem.CacheDirectory, "ouverts");

    /// <summary>Emplacement pour un fichier ouvert (sous-dossier unique : deux fichiers de même nom ne se mélangent pas).</summary>
    public static string NewPath(string name)
    {
        var dir = Path.Combine(Directory, Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    public static void Purge(TimeSpan olderThan)
    {
        try
        {
            if (!System.IO.Directory.Exists(Directory)) return;
            foreach (var d in System.IO.Directory.GetDirectories(Directory))
                if (DateTime.UtcNow - System.IO.Directory.GetCreationTimeUtc(d) > olderThan)
                    System.IO.Directory.Delete(d, recursive: true);
        }
        catch (IOException) { }
    }
}
