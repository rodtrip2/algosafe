using System.Text.RegularExpressions;
using Algosafe.Core.Keys;

namespace Algosafe.Core.Services;

/// <summary>
/// Règle « comptes du domaine seulement » (0.24.0), signée par le responsable des services dans la liste des services :
/// seuls les comptes du domaine Active Directory épinglé peuvent être membres des dossiers rattachés à un service, et
/// des services eux-mêmes. Les comptes locaux, ceux d'un autre domaine et les identités sans domaine (K-) sont refusés à
/// l'ajout ; ceux qui étaient déjà membres sont retirés par l'agent d'un administrateur du domaine après <see cref="Grace"/>.
/// Les dossiers personnels (rattachés à aucun service) restent couverts par les réglages du parc et la stratégie Windows.
/// </summary>
/// <param name="DomainSid">Identifiant du domaine : S-1-5-21-x-y-z (sans le numéro de compte).</param>
/// <param name="Since">Moment où la règle a été posée : point de départ du préavis.</param>
public sealed record DomainRule(string DomainSid, DateTimeOffset Since)
{
    /// <summary>Préavis avant le retrait des membres hors domaine présents quand la règle est posée (décision du 05/12).</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromDays(14);

    public DateTimeOffset RemovalDate => Since + Grace;

    public bool Allows(string sid) => DomainAccounts.InDomain(DomainSid, sid);
}

/// <summary>Reconnaissance des comptes d'un domaine Active Directory à partir de leur SID.</summary>
public static partial class DomainAccounts
{
    [GeneratedRegex(@"^S-1-5-21-\d{1,10}-\d{1,10}-\d{1,10}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DomainPattern();

    [GeneratedRegex(@"^(S-1-5-21-\d{1,10}-\d{1,10}-\d{1,10})-\d{1,10}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AccountPattern();

    /// <summary>Le texte est-il un identifiant de domaine (S-1-5-21-x-y-z) ?</summary>
    public static bool IsDomainSid(string? sid) => sid is not null && DomainPattern().IsMatch(sid);

    /// <summary>Domaine d'un compte (S-1-5-21-x-y-z-RID → S-1-5-21-x-y-z) ; null pour une identité sans domaine ou un SID bien connu.</summary>
    public static string? DomainOf(string sid)
    {
        if (OffDomainIdentity.IsKeyId(sid)) return null;
        var m = AccountPattern().Match(sid);
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }

    /// <summary>
    /// Le compte appartient-il à ce domaine ? Un compte local a la même forme qu'un compte de domaine, mais l'identifiant de
    /// sa machine diffère de celui du domaine : il est donc refusé, comme les comptes d'un autre domaine.
    /// </summary>
    public static bool InDomain(string domainSid, string sid) =>
        DomainOf(sid) is { } d && string.Equals(d, domainSid, StringComparison.OrdinalIgnoreCase);
}
