using System.Net;
using System.Net.Sockets;

namespace Algosafe.Core.Sync;

/// <summary>
/// Partage désigné par l'adresse IP de son serveur (<c>\\192.168.1.10\partage</c>) : retrouver le nom du serveur et écrire
/// le chemin avec lui (0.56.0). Le nom annoncé par le réseau n'est jamais cru sur parole : il doit mener à la même adresse,
/// puis au même dossier. Seuls des chemins retenus par le poste changent, rien sur le partage.
/// </summary>
public static class ServerName
{
    /// <summary>Adresse IPv4 du serveur d'un chemin \\serveur\partage\… (null : nom, chemin local…).</summary>
    public static string? AddressOf(string path)
    {
        if (Host(path) is not { } host) return null;
        // IPAddress accepte aussi « 10 » ou « 10.1 » : seule l'écriture complète est une adresse ici.
        return IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && ip.ToString() == host ? host : null;
    }

    /// <summary>Le même chemin, avec un autre serveur.</summary>
    public static string WithServer(string path, string server)
    {
        var host = Host(path) ?? throw new ArgumentException("Pas un chemin réseau.", nameof(path));
        return @"\\" + server + path[(2 + host.Length)..];
    }

    /// <summary>Même chemin, l'un écrit avec une adresse IP et l'autre avec un nom : très probablement le même dossier.</summary>
    public static bool SameButForServer(string a, string b)
    {
        if (Host(a) is not { } ha || Host(b) is not { } hb || (AddressOf(a) is null) == (AddressOf(b) is null)) return false;
        return string.Equals(a[(2 + ha.Length)..].TrimEnd('\\'), b[(2 + hb.Length)..].TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Noms à essayer, dans l'ordre : les noms courts d'abord (Windows les classe d'office en zone intranet), puis les noms
    /// complets. Les réponses qui ne sont pas des noms de machine (adresse, caractères inattendus) sont écartées.
    /// </summary>
    public static IReadOnlyList<string> Candidates(IEnumerable<string?> announced)
    {
        var names = announced.OfType<string>().Select(n => n.Trim().TrimStart('\\').TrimEnd('.')).Where(IsName).ToList();
        return names.Select(n => n.Split('.')[0]).Concat(names.Where(n => n.Contains('.')))
            .Where(n => !string.Equals(n, "localhost", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Noms qui mènent bien à <paramref name="address"/>. <paramref name="resolve"/> donne les adresses d'un nom : un
    /// nom périmé, ou celui d'une autre machine, est écarté avant toute connexion à cette machine.
    /// </summary>
    public static IReadOnlyList<string> Confirmed(string address, IEnumerable<string?> announced, Func<string, IEnumerable<IPAddress>> resolve)
    {
        var wanted = IPAddress.Parse(address);
        return Candidates(announced).Where(n => resolve(n).Any(a => (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).Equals(wanted))).ToList();
    }

    private static bool IsName(string n) =>
        n.Length is > 0 and <= 253 && !IPAddress.TryParse(n, out _) && !n.StartsWith('.') && !n.Contains("..", StringComparison.Ordinal)
        && n.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.');

    private static string? Host(string path)
    {
        if (!path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal)) return null;
        var end = path.IndexOf('\\', 2);
        var host = end < 0 ? path[2..] : path[2..end];
        return host.Length == 0 ? null : host;
    }
}
