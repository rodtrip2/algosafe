using System.Text;

namespace Algosafe.Core.Files;

/// <summary>
/// Personne qui a ouvert un document, d'après le petit fichier que Word, Excel, PowerPoint ou LibreOffice pose à côté
/// (« ~$budget.xlsx », « .~lock.budget.ods# »). C'est la seule indication disponible sans être administrateur du serveur.
/// Le nom est celui saisi dans la suite bureautique : il sert à savoir qui appeler, jamais à décider d'un droit.
/// </summary>
public static class DocumentOwner
{
    /// <summary>Longueur du nom, puis le nom sur 53 caractères au plus (page de code du poste).</summary>
    private const int MaxName = 53;

    /// <summary>Le fichier est-il lui-même un de ces fichiers temporaires ?</summary>
    public static bool IsMarker(string path)
    {
        var name = Path.GetFileName(path);
        return name.StartsWith("~$", StringComparison.Ordinal) || (name.StartsWith(".~lock.", StringComparison.Ordinal) && name.EndsWith('#'));
    }

    /// <summary>Nom de la personne, ou null s'il n'est pas connu.</summary>
    public static string? Of(string path)
    {
        if (Path.GetDirectoryName(path) is not { } dir) return null;
        var name = Path.GetFileName(path);
        // Word remplace le début d'un nom long (« ~$pport.docx » pour « rapport.docx ») ; Excel et PowerPoint le gardent entier.
        for (int cut = 0; cut <= 2 && cut < name.Length; cut++)
            if (Read(Path.Combine(dir, "~$" + name[cut..])) is { } office && OfficeName(office) is { } who) return who;
        return Read(Path.Combine(dir, $".~lock.{name}#")) is { } libre ? LibreOfficeName(libre) : null;
    }

    private static byte[]? Read(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[1024];
            return buffer[..f.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; } // absent, ou tenu par le programme
    }

    private static string? OfficeName(byte[] data) =>
        data.Length > 1 && data[0] is > 0 and <= MaxName && data.Length > data[0] ? Clean(Encoding.Latin1.GetString(data, 1, data[0])) : null;

    /// <summary>« Nom,DOMAINE/compte,POSTE,date,profil; » : le nom, sinon le compte.</summary>
    private static string? LibreOfficeName(byte[] data)
    {
        var parts = Encoding.UTF8.GetString(data).Split(',');
        return parts.Length < 3 ? null : Clean(parts[0]) ?? Clean(parts[1]);
    }

    /// <summary>Ce texte vient du partage, où n'importe qui peut écrire : pas de caractère de contrôle, longueur bornée.</summary>
    private static string? Clean(string name)
    {
        name = name.Trim();
        return name.Length is 0 or > 100 || name.Any(char.IsControl) ? null : name;
    }
}
