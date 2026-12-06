using System.Security.Cryptography;

namespace Algosafe.Core.Sync;

/// <summary>
/// Repère anonyme de ce poste pour ce compte Windows (16 caractères hexadécimaux tirés au hasard, jamais le nom du PC),
/// gardé dans %LOCALAPPDATA%\Algosafe\poste.id. Il distingue les marques « ouvert » d'une même personne connectée
/// sur deux PC à la fois.
/// </summary>
public static class WorkstationTag
{
    private static readonly Lazy<string> Value = new(Load);

    /// <summary>Repère de ce poste (créé au premier appel).</summary>
    public static string Current => Value.Value;

    /// <summary>Forme acceptée : 16 caractères hexadécimaux minuscules.</summary>
    public static bool IsValid(string? tag) => tag is { Length: 16 } && tag.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static string Load()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Algosafe", "poste.id");
        try
        {
            if (File.Exists(path) && File.ReadAllText(path).Trim() is var known && IsValid(known)) return known;
            var tag = New();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, tag);
            return tag;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return New(); } // profil en lecture seule : repère du processus
    }

    public static string New() => Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
}
