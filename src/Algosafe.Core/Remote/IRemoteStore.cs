namespace Algosafe.Core.Remote;

/// <summary>Élément d'un stockage distant (chemin relatif avec « / », sans « / » final).</summary>
public sealed record RemoteItem(string Path, bool IsDirectory, string? ETag, long Length, DateTimeOffset? Modified);

/// <summary>Le contenu distant a changé depuis la dernière lecture (écriture conditionnelle refusée).</summary>
public sealed class RemoteConflictException(string path) : IOException(Text.Lang.T(
    $"« {path} » a été modifié par ailleurs entre-temps.", $"\"{path}\" was changed elsewhere in the meantime."))
{
    public string Path { get; } = path;
}

/// <summary>
/// Stockage distant de fichiers chiffrés, sans application du fournisseur (0.27.0) : WebDAV (kDrive, Nextcloud, ownCloud,
/// pCloud…) aujourd'hui ; d'autres API plus tard (voir docs/FUTUR.md). Le fournisseur ne voit que des fichiers chiffrés.
/// </summary>
public interface IRemoteStore
{
    /// <summary>Contenu direct d'un dossier ("" : la racine). Vide si le dossier n'existe pas.</summary>
    Task<IReadOnlyList<RemoteItem>> ListAsync(string directory, CancellationToken ct = default);

    /// <summary>Copie le fichier dans <paramref name="destination"/> ; renvoie son étiquette de version.</summary>
    Task<string?> DownloadAsync(string path, Stream destination, CancellationToken ct = default);

    /// <summary>
    /// Écrit le fichier. <paramref name="expectedETag"/> : null = création seulement (refusée s'il existe déjà) ;
    /// "" = sans condition (serveur sans étiquettes) ; sinon remplacement seulement si la version distante est encore
    /// celle-là. Renvoie la nouvelle étiquette si le serveur la donne.
    /// </summary>
    /// <exception cref="RemoteConflictException">Le fichier a changé (ou existe déjà) entre-temps.</exception>
    Task<string?> UploadAsync(string path, Stream content, string? expectedETag, CancellationToken ct = default);

    Task CreateDirectoryAsync(string path, CancellationToken ct = default);

    /// <summary>
    /// Supprime un fichier, seulement s'il est encore à la version <paramref name="expectedETag"/> ("" : sans condition),
    /// ou un dossier vide (<paramref name="expectedETag"/> null).
    /// </summary>
    Task DeleteAsync(string path, string? expectedETag, CancellationToken ct = default);
}
