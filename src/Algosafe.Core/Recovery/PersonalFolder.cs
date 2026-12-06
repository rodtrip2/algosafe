using System.Text.Json;
using Algosafe.Core.Keys;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Recovery;

/// <summary>
/// Dossier personnel : rattaché à aucun service, récupérable par son propriétaire seul grâce à un code papier
/// personnel (décision du 25/11), et par la clé de dernier recours de la direction si elle existe
/// (son usage est signalé à l'utilisateur ; le service informatique doit en plus ouvrir l'accès au dossier sur le partage).
/// La clé privée personnelle, chiffrée par le code, est rangée dans le dossier lui-même.
/// </summary>
public static class PersonalFolder
{
    public const string PrivateFileName = "recuperation-personnelle.prive.json";

    public static string PrivatePath(string folder) => Path.Combine(folder, FolderJournal.MetaDirectory, PrivateFileName);

    /// <summary>Nouvelle clé personnelle ; le code papier n'est montré qu'une fois.</summary>
    public static (RecoveryPublicKey Public, RecoveryPrivateFile Private, string Code) NewKey(string owner, Argon2Parameters? argon2 = null) =>
        RecoveryKeys.Generate($"Code personnel de {owner}", argon2, Keys.PostQuantumPolicy.NewKeysHybrid);

    public static void SavePrivate(string folder, RecoveryPrivateFile file)
    {
        Directory.CreateDirectory(Path.Combine(folder, FolderJournal.MetaDirectory));
        var path = PrivatePath(folder);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(file, Json.Options));
        File.Move(tmp, path, overwrite: true);
    }

    public static RecoveryPrivateFile LoadPrivate(string folder)
    {
        var path = PrivatePath(folder);
        if (!File.Exists(path)) throw new FileNotFoundException(T("Ce dossier n'a pas de code personnel : ", "This folder has no personal code: ") + path);
        return JsonSerializer.Deserialize<RecoveryPrivateFile>(File.ReadAllBytes(path), Json.Options)
            ?? throw new InvalidDataException(T("Clé personnelle illisible.", "Unreadable personal key."));
    }

    /// <summary>Clés de récupération d'un dossier personnel : le code personnel, plus la clé de dernier recours.</summary>
    public static IReadOnlyList<RecoveryPublicKey> Recovery(RecoveryPublicKey personal, RecoveryPublicKey? lastResort) =>
        lastResort is null ? [personal] : [personal, lastResort];
}
