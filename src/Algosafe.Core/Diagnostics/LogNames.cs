using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Algosafe.Core.Diagnostics;

/// <summary>
/// Noms de fichiers et de sous-dossiers écrits dans le journal de l'agent (audit du 30/11, E4/F6) : le journal reste en
/// clair sur le poste, dans les sauvegardes du profil et dans ce qu'on copie pour demander de l'aide. Chaque nom y est
/// remplacé par une étiquette stable propre au poste (« [nom 3fa2c1b0].docx ») : le déroulé reste suivable (même nom =
/// même étiquette), le nom ne se lit pas.
/// <para>
/// L'étiquette est un HMAC-SHA256 du chemin, avec une clé tirée au hasard et gardée sur le poste. Elle ne protège pas
/// contre quelqu'un qui a déjà accès au profil (il y trouverait la clé, et les copies en clair elles-mêmes) ; elle évite
/// qu'un journal copié ailleurs dise ce que contient le dossier. L'extension courte est gardée (utile au diagnostic :
/// fichiers temporaires d'Office…).
/// </para>
/// </summary>
public sealed partial class LogNames
{
    private readonly byte[] _key;

    public LogNames(byte[] key) => _key = key;

    /// <summary>Clé du poste, créée au premier usage (32 octets aléatoires).</summary>
    public static LogNames Load(string keyPath)
    {
        try
        {
            if (File.Exists(keyPath) && File.ReadAllBytes(keyPath) is { Length: 32 } existing) return new(existing);
            var key = RandomNumberGenerator.GetBytes(32);
            Directory.CreateDirectory(Path.GetDirectoryName(keyPath)!);
            File.WriteAllBytes(keyPath, key);
            return new(key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(RandomNumberGenerator.GetBytes(32)); // clé de la session seulement : les noms restent masqués
        }
    }

    /// <summary>Étiquette d'un chemin logique (« Notes/Janvier.txt » → « [nom 3fa2c1b0].txt »).</summary>
    public string Of(string? logicalPath)
    {
        if (string.IsNullOrEmpty(logicalPath)) return logicalPath ?? "";
        var normalized = logicalPath.Replace('\\', '/').Trim('/').ToUpperInvariant();
        var mac = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(normalized));
        var leaf = logicalPath.Replace('\\', '/').TrimEnd('/');
        leaf = leaf[(leaf.LastIndexOf('/') + 1)..];
        var dot = leaf.LastIndexOf('.');
        var ext = dot > 0 && leaf.Length - dot <= 6 && leaf[(dot + 1)..].All(char.IsAsciiLetterOrDigit) ? leaf[dot..] : "";
        return $"[nom {Convert.ToHexStringLower(mac.AsSpan(0, 4))}]{ext}";
    }

    /// <summary>
    /// Masque les noms cités dans un détail du moteur de synchronisation : « (ancien nom : X) », « … » et "…".
    /// </summary>
    public string InDetail(string? detail)
    {
        if (string.IsNullOrEmpty(detail)) return detail ?? "";
        detail = OldName().Replace(detail, m => m.Groups[1].Value + Of(m.Groups[2].Value) + ")");
        detail = Guillemets().Replace(detail, m => "« " + Of(m.Groups[1].Value) + " »");
        return Quoted().Replace(detail, m => "\"" + Of(m.Groups[1].Value) + "\"");
    }

    [GeneratedRegex(@"(\((?:ancien nom|old name) ?: )(.+)\)\s*$")]
    private static partial Regex OldName();

    [GeneratedRegex(@"« ([^»]+) »")]
    private static partial Regex Guillemets();

    [GeneratedRegex("\"([^\"]+)\"")]
    private static partial Regex Quoted();
}
