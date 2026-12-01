using System.DirectoryServices;
using System.Security.Principal;
using System.Text;

namespace Algosafe.Agent;

/// <summary>Une personne trouvée dans l'Active Directory.</summary>
internal sealed record DomainPerson(string Sid, string Account, string DisplayName, string? Detail);

/// <summary>
/// Recherche de comptes dans l'Active Directory du poste, avec les droits ordinaires de l'utilisateur (tout compte du
/// domaine peut lire l'annuaire AD par défaut) : nom affiché, prénom, nom ou identifiant de connexion. Comptes désactivés
/// exclus. Sur un poste hors domaine, ou si l'annuaire est injoignable, la recherche ne renvoie rien.
/// </summary>
internal static class DomainDirectory
{
    public const int MaxResults = 40;

    /// <summary>Vrai si le poste est relié à un domaine (sinon inutile d'interroger l'AD).</summary>
    public static bool Available =>
        !string.Equals(Environment.UserDomainName, Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Nombre de comptes lus pour la liste complète du domaine (au-delà, on cherche par nom).</summary>
    public const int MaxListed = 2000;

    private const string EnabledUsers = "(objectCategory=person)(objectClass=user)(!(userAccountControl:1.2.840.113556.1.4.803:=2))";

    /// <summary>
    /// Tous les comptes actifs du domaine, comme la liste du sélecteur Windows, dans la limite de <see cref="MaxListed"/>.
    /// <paramref name="complete"/> est faux si le domaine en compte davantage (la recherche par nom les trouve).
    /// </summary>
    public static IReadOnlyList<DomainPerson> ListAll(out bool complete, CancellationToken cancel = default)
    {
        complete = true;
        if (!Available) return [];
        var list = Query($"(&{EnabledUsers})", MaxListed + 1, pageSize: 500, TimeSpan.FromSeconds(30), cancel);
        if (list.Count <= MaxListed) return list;
        complete = false;
        return list.Take(MaxListed).ToList();
    }

    public static IReadOnlyList<DomainPerson> Search(string text, CancellationToken cancel = default)
    {
        text = text.Trim();
        if (text.Length < 2 || !Available) return [];
        // « DOMAINE\nom » : on cherche le nom de connexion.
        if (text.Contains('\\')) text = text[(text.LastIndexOf('\\') + 1)..];
        if (text.Length < 2) return [];
        var v = Escape(text);
        return Query($"(&{EnabledUsers}(|(sAMAccountName={v}*)(displayName=*{v}*)(givenName={v}*)(sn={v}*)(mail={v}*)))",
            MaxResults, pageSize: 0, TimeSpan.FromSeconds(10), cancel);
    }

    private static IReadOnlyList<DomainPerson> Query(string filter, int sizeLimit, int pageSize, TimeSpan timeout, CancellationToken cancel)
    {
        try
        {
            using var searcher = new DirectorySearcher(filter, ["objectSid", "sAMAccountName", "displayName", "department", "title"])
            {
                SizeLimit = sizeLimit, PageSize = pageSize, ClientTimeout = timeout, ServerTimeLimit = timeout,
            };
            using var results = searcher.FindAll();
            var list = new List<DomainPerson>();
            var domain = Environment.UserDomainName;
            foreach (SearchResult r in results)
            {
                if (cancel.IsCancellationRequested) break;
                if (First(r, "objectSid") is not byte[] sidBytes) continue;
                var sid = new SecurityIdentifier(sidBytes, 0).Value;
                var account = First(r, "sAMAccountName") as string ?? sid;
                var display = First(r, "displayName") as string ?? account;
                var detail = string.Join(" — ", new[] { First(r, "title") as string, First(r, "department") as string }.Where(s => !string.IsNullOrWhiteSpace(s)));
                list.Add(new DomainPerson(sid, $"{domain}\\{account}", display, detail.Length == 0 ? null : detail));
            }
            return list.OrderBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or DirectoryServicesCOMException
                                       or InvalidOperationException or ArgumentException or PlatformNotSupportedException)
        {
            Program.Log("[Recherche AD] " + ex.Message);
            return [];
        }
    }

    private static object? First(SearchResult r, string name) =>
        r.Properties.Contains(name) && r.Properties[name].Count > 0 ? r.Properties[name][0] : null;

    /// <summary>Échappement LDAP (RFC 4515) de la saisie : * ( ) \ et NUL n'ont pas de sens spécial dans la recherche.</summary>
    internal static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            sb.Append(c switch { '*' => @"\2a", '(' => @"\28", ')' => @"\29", '\\' => @"\5c", '\0' => @"\00", _ => c.ToString() });
        return sb.ToString();
    }
}
