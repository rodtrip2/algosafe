using Algosafe.Core.Fleet;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Licensing;

/// <summary>Place de ce poste dans le nombre de postes d'une licence.</summary>
public sealed record SeatStatus(int Active, int Allowed, bool Admitted)
{
    /// <summary>Licence sans limite de postes (ou aucune licence) : rien n'est compté.</summary>
    public static readonly SeatStatus Unlimited = new(0, 0, true);

    public bool Blocked => !Admitted;

    public string Describe() => Allowed == 0
        ? ""
        : T($"{Active} poste(s) actif(s) sur {Allowed} prévu(s) par la licence.", $"{Active} active seat(s) out of {Allowed} allowed by the licence.")
          + (Admitted ? "" : T(" Ce poste n'a pas de place : il est en lecture seule.", " This device has no seat: it is read-only."));
}

/// <summary>
/// Nombre de postes d'une licence. Les postes actifs sont comptés d'après les fiches de présence anonymes
/// (<c>.algosafe-postes</c>, moins de 90 jours) déjà déposées par chaque agent et chaque téléphone, sans changer leur format.
/// <para>
/// Un poste qui trouve une place libre est <b>admis</b> et le reste (mémoire locale, par titulaire de licence : un
/// renouvellement garde les postes admis). Un nouveau poste au-delà du nombre prévu passe en lecture seule. Une place se
/// libère quand un poste n'a plus déposé de fiche depuis 90 jours. Le compte est approximatif : une personne sur deux
/// postes compte deux fois, et deux postes arrivés au même instant peuvent dépasser d'une place.
/// </para>
/// </summary>
public static class Seats
{
    /// <summary>Dossier local des admissions (une ligne par titulaire de licence).</summary>
    public static string AdmissionsFile => Path.Combine(Licences.LocalFolder, "places.txt");

    public static SeatStatus Check(LicenceTerms? terms, string ownPresenceId, IEnumerable<string?> parents, DateTimeOffset now, string? admissionsFile = null)
    {
        if (terms is null || terms.Seats == 0) return SeatStatus.Unlimited;
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parent in parents.Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { foreach (var r in Presence.List(parent!, now)) active.Add(r.Id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        var file = admissionsFile ?? AdmissionsFile;
        var key = Key(terms, ownPresenceId);
        var admitted = Admitted(file).Contains(key);
        var others = active.Count(id => !string.Equals(id, ownPresenceId, StringComparison.OrdinalIgnoreCase));
        if (!admitted && others < terms.Seats)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.AppendAllLines(file, [key]);
                admitted = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { admitted = true; } // place libre : on ne bloque pas faute de pouvoir le noter
        }
        return new SeatStatus(others + 1, terms.Seats, admitted);
    }

    private static string Key(LicenceTerms terms, string presenceId) =>
        Convert.ToHexString(Crypto.Primitives.Sha256(System.Text.Encoding.UTF8.GetBytes(terms.Licensee.Trim().ToUpperInvariant())))[..16] + " " + presenceId.ToUpperInvariant();

    private static HashSet<string> Admitted(string file)
    {
        try { return File.Exists(file) ? File.ReadAllLines(file).Select(l => l.Trim().ToUpperInvariant()).ToHashSet() : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
