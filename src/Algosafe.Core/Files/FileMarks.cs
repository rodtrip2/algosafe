namespace Algosafe.Core.Files;

/// <summary>
/// Attributs Windows d'un fichier gardés dans ses métadonnées chiffrées (0.58.0), avec les mêmes valeurs que Windows. Les
/// autres (archive, compression, indexation, états Cloud Files…) dépendent du disque ou du poste : ils ne voyagent pas.
/// </summary>
[Flags]
public enum FileMarks : byte
{
    None = 0,
    ReadOnly = (byte)FileAttributes.ReadOnly,
    Hidden = (byte)FileAttributes.Hidden,
    System = (byte)FileAttributes.System,
    All = ReadOnly | Hidden | System,
}

public static class FileMarking
{
    /// <summary>Attributs de <paramref name="attributes"/> qui font partie des marques.</summary>
    public static FileMarks From(FileAttributes attributes) => (FileMarks)((int)attributes & (int)FileMarks.All);

    /// <summary>Remplace les marques de <paramref name="attributes"/>, sans toucher aux autres attributs.</summary>
    public static FileAttributes With(FileAttributes attributes, FileMarks marks) => (attributes & ~(FileAttributes)FileMarks.All) | (FileAttributes)marks;

    /// <summary>
    /// Pose les marques sur un fichier en clair qui vient d'être déchiffré (rien si elles sont inconnues). Un disque qui les
    /// refuse n'empêche pas de rendre le fichier.
    /// </summary>
    public static void Apply(string path, FileMarks? marks)
    {
        if (marks is not { } m || m == FileMarks.None) return;
        try { File.SetAttributes(path, With(File.GetAttributes(path), m)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }
}
