using System.Text.Json;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Recovery;

/// <summary>
/// Fichiers d'une clé de récupération, comme les écrit <c>algosafe recuperation creer</c> : <c>&lt;nom&gt;.pub.json</c>
/// (à donner) et <c>&lt;nom&gt;.prive.json</c> (inutilisable sans le code papier, reste chez le détenteur).
/// </summary>
public static class RecoveryKeyFiles
{
    /// <summary>Crée la clé dans <paramref name="directory"/> ; renvoie les deux chemins et le code papier (affiché une seule fois).</summary>
    public static (string PublicPath, string PrivatePath, string Code) Create(string name, string directory, Argon2Parameters? argon2 = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException(T("Donnez un nom à la clé.", "Give the key a name."));
        Directory.CreateDirectory(directory);
        var baseName = Path.Combine(directory, SafeFileName(name.Trim()));
        if (File.Exists(baseName + ".pub.json") || File.Exists(baseName + ".prive.json"))
            throw new IOException(T($"Une clé « {name} » existe déjà à cet emplacement : choisissez un autre nom ou un autre dossier.", $"A key \"{name}\" already exists in this location: choose another name or folder."));
        var (pub, priv, code) = RecoveryKeys.Generate(name.Trim(), argon2, Keys.PostQuantumPolicy.NewKeysHybrid);
        File.WriteAllText(baseName + ".pub.json", JsonSerializer.Serialize(pub, Json.Options));
        File.WriteAllText(baseName + ".prive.json", JsonSerializer.Serialize(priv, Json.Options));
        return (baseName + ".pub.json", baseName + ".prive.json", code);
    }

    /// <summary>Lit une clé publique de récupération (<c>.pub.json</c>).</summary>
    public static RecoveryPublicKey ReadPublic(string path)
    {
        try
        {
            var key = JsonSerializer.Deserialize<RecoveryPublicKey>(File.ReadAllText(path), Json.Options);
            if (key is { Label: not null, PublicKey.Length: > 0 }) return key;
        }
        catch (JsonException) { }
        throw new InvalidDataException(T("Clé publique de récupération illisible : ", "Unreadable recovery public key: ") + path);
    }

    /// <summary>Lit une clé privée de récupération (<c>.prive.json</c>), encore fermée par son code papier.</summary>
    public static RecoveryPrivateFile ReadPrivate(string path)
    {
        try
        {
            var key = JsonSerializer.Deserialize<RecoveryPrivateFile>(File.ReadAllText(path), Json.Options);
            if (key is { Label: not null, PublicKey.Length: > 0 }) return key;
        }
        catch (JsonException) { }
        throw new InvalidDataException(T("Clé privée de récupération illisible (choisissez le fichier .prive.json) : ", "Unreadable recovery private key (choose the .prive.json file): ") + path);
    }

    private static string SafeFileName(string name)
    {
        var clean = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '\\' or '/' or ':' ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(clean) || clean is "." or ".." ? "cle" : clean;
    }
}
