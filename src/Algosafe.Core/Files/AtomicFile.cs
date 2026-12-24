namespace Algosafe.Core.Files;

/// <summary>Petit fichier déposé d'un coup : écrit à côté puis renommé, celui qui surveille le dossier ne le voit jamais à moitié écrit.</summary>
public static class AtomicFile
{
    public static void Write(string path, byte[] content)
    {
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                f.Write(content);
                f.Flush(flushToDisk: true);
            }
            BusyFile.Retry(() => File.Move(tmp, path, overwrite: true));
        }
        catch
        {
            try { File.Delete(tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
