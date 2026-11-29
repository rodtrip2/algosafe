using System.Text.Json;
using Algosafe.Core.Crypto;

namespace Algosafe.Core.Fleet;

/// <summary>Parc repéré par un agent : emplacement, empreinte, numéro de version et parc auquel il est rattaché.</summary>
public sealed record SeenFleet(string Path, string Fingerprint, long Sequence, string? MergedInto);

/// <summary>
/// Fiche de présence d'un agent, dans <c>.algosafe-postes/&lt;id&gt;.json</c> à côté des dossiers de chaque partage
/// qu'il utilise. Indicative et non signée : elle sert seulement à repérer les postes et les parcs installés en parallèle.
/// Aucun nom de personne ni de poste : l'identifiant est une empreinte tronquée.
/// </summary>
public sealed record PresenceRecord(
    int Format,
    string Id,
    string AgentVersion,
    string? FleetFingerprint,
    IReadOnlyList<SeenFleet> Fleets,
    DateTimeOffset LastSeen);

public static class Presence
{
    public const string DirectoryName = ".algosafe-postes";
    public static readonly TimeSpan Refresh = TimeSpan.FromHours(20), Forget = TimeSpan.FromDays(90);

    /// <summary>Identifiant masqué d'une personne sur un poste (stable, non réversible sans connaître les deux).</summary>
    public static string IdFor(string personId, string machineName) =>
        Convert.ToHexString(Primitives.Sha256(System.Text.Encoding.UTF8.GetBytes("algosafe-poste\n" + personId.ToUpperInvariant() + "\n" + machineName.ToUpperInvariant())))[..20];

    /// <summary>Parc présent dans le dossier parent d'un partage (lu sans épingle, pour information seulement).</summary>
    public static SeenFleet? Look(string parent)
    {
        var path = System.IO.Path.Combine(parent, FleetDirectory.DefaultName);
        if (!FleetDirectory.Exists(path)) return null;
        var d = FleetDirectory.Load(path);
        return new SeenFleet(path, d.Fingerprint, d.Current.Sequence, d.Current.MergedInto?.Fingerprint);
    }

    /// <summary>Écrit la fiche si elle a changé ou date de plus de 20 heures ; vrai si elle a été écrite.</summary>
    public static bool Publish(string parent, PresenceRecord record)
    {
        var dir = System.IO.Path.Combine(parent, DirectoryName);
        var file = System.IO.Path.Combine(dir, record.Id + ".json");
        if (Read(file) is { } old && record.LastSeen - old.LastSeen < Refresh
            && old.AgentVersion == record.AgentVersion && old.FleetFingerprint == record.FleetFingerprint && old.Fleets.SequenceEqual(record.Fleets))
            return false;
        Directory.CreateDirectory(dir);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(record, Json.Options));
        File.Move(tmp, file, overwrite: true);
        return true;
    }

    private static PresenceRecord? Read(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<PresenceRecord>(File.ReadAllText(file), Json.Options) : null; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Fiches de moins de 90 jours d'un partage (fiches illisibles ignorées).</summary>
    public static IReadOnlyList<PresenceRecord> List(string parent, DateTimeOffset now)
    {
        var dir = System.IO.Path.Combine(parent, DirectoryName);
        if (!Directory.Exists(dir)) return [];
        return Directory.GetFiles(dir, "*.json").Select(Read).OfType<PresenceRecord>()
            .Where(r => now - r.LastSeen < Forget).ToList();
    }
}

/// <summary>Synthèse pour l'installateur : postes qui suivent son parc, sans parc, et autres parcs repérés.</summary>
public sealed record FleetSurvey(int Following, int WithoutFleet, IReadOnlyDictionary<string, string> Versions, IReadOnlyList<(SeenFleet Fleet, int Posts)> Others)
{
    public static FleetSurvey Of(string fingerprint, IEnumerable<PresenceRecord> records)
    {
        var latest = records.GroupBy(r => r.Id).Select(g => g.MaxBy(r => r.LastSeen)!).ToList();
        int following = latest.Count(r => r.FleetFingerprint == fingerprint);
        int none = latest.Count(r => r.FleetFingerprint is null);
        var versions = latest.Where(r => r.FleetFingerprint == fingerprint).GroupBy(r => r.AgentVersion)
            .ToDictionary(g => g.Key, g => g.Count().ToString());
        var others = latest.SelectMany(r => r.Fleets).Where(f => f.Fingerprint != fingerprint)
            .GroupBy(f => f.Fingerprint)
            .Select(g => (g.MaxBy(f => f.Sequence)!, latest.Count(r => r.FleetFingerprint == g.Key)))
            .ToList();
        return new FleetSurvey(following, none, versions, others);
    }
}
