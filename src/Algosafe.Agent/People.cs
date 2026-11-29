using System.Collections.Concurrent;
using System.Security.Principal;
using Algosafe.Core.Keys;

using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Noms affichés des membres : DOMAINE\nom pour un compte du domaine, nom de la fiche (vérifiée) pour une personne
/// sans domaine. Les fiches sont lues dans les annuaires des partages ouverts.
/// </summary>
internal static class People
{
    private static readonly ConcurrentDictionary<string, string> Names = new();
    private static volatile HashSet<string> _shared = [];

    /// <summary>Comptes marqués « compte partagé » par les réglages du parc suivis.</summary>
    public static void SetShared(IEnumerable<string> sids) => _shared = sids.ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsShared(string sid) => _shared.Contains(sid);

    /// <summary>Apprend les noms des personnes sans domaine d'un annuaire (fiches falsifiées ignorées).</summary>
    public static void Learn(IdentityStore store)
    {
        try { Learn(store.ListOffDomain()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Apprend les noms de fiches déjà vérifiées.</summary>
    public static void Learn(IEnumerable<IdentityRecord> verified)
    {
        foreach (var r in verified) if (r.Name is not null) Names[r.Sid] = r.Name;
    }

    public static string Name(string sid) =>
        IsShared(sid) ? BaseName(sid) + T(" (compte partagé)", " (shared account)") : BaseName(sid);

    private static string BaseName(string sid)
    {
        if (OffDomainIdentity.IsKeyId(sid))
            return Names.TryGetValue(sid, out var n) ? $"{n} (sans domaine)" : sid[..Math.Min(sid.Length, 12)] + "…";
        return Names.GetOrAdd(sid, static s =>
        {
            try { return new SecurityIdentifier(s).Translate(typeof(NTAccount)).Value; }
            catch (Exception ex) when (ex is IdentityNotMappedException or SystemException) { return s; }
        });
    }
}
