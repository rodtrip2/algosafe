using System.Text;
using System.Text.Json;
using Algosafe.Core.Crypto;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Settings;

/// <summary>Dossier relié sur un poste, tel qu'il est retenu dans les réglages personnels (sans identifiant propre au poste).</summary>
public sealed record RoamingFolder(string SharePath, string LocalName, bool Offline = false, int? OfflineDays = null, bool Paranoid = false,
    string? Services = null, string? Directory = null);

/// <summary>
/// Réglages d'un poste de la personne : son nom (lisible seulement par la personne, le fichier étant chiffré pour elle),
/// la date, les dossiers reliés et les préférences personnelles (icônes, langue, démarrage…, en texte).
/// </summary>
public sealed record PcSettings(string Pc, string PcName, DateTimeOffset Saved, List<RoamingFolder> Folders, Dictionary<string, string> Preferences);

/// <summary>
/// Réglages personnels qui suivent la personne d'un poste à l'autre (0.32.0) : un fichier par personne dans l'annuaire du
/// partage (<c>&lt;SID&gt;.reglages</c>), chiffré pour elle seule (enveloppe de la même protection que ses clés de dossier :
/// DPAPI-NG du compte du domaine, ou clé d'échange de l'identité sans domaine) et signé de sa clé de signature. Chaque poste
/// n'y écrit que sa propre section ; un nouveau poste y retrouve les dossiers et les préférences des autres.
/// </summary>
public static class PersonalSettings
{
    public const string Extension = ".reglages";
    private const int Format = 1;
    /// <summary>Sections des postes plus utilisés depuis ce délai : retirées à la prochaine écriture.</summary>
    public static readonly TimeSpan Forgotten = TimeSpan.FromDays(180);

    private sealed record Payload(int Format, string Sid, List<PcSettings> Pcs);
    private sealed record Envelope(int Format, string Sid, byte[] Key, byte[] Data, byte[] Signature);

    public static string PathFor(string directory, string sid)
    {
        if (sid.Length is 0 or > 200 || sid.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-')))
            throw new ArgumentException(T("Identifiant invalide.", "Invalid identifier."), nameof(sid));
        return Path.Combine(directory, sid + Extension);
    }

    private static byte[] Aad(string sid) => Primitives.Concat("ALGS-reglages-v1"u8.ToArray(), Encoding.UTF8.GetBytes(sid));
    private static byte[] Signed(string sid, byte[] key, byte[] data) =>
        Primitives.Concat(Aad(sid), [0], Primitives.UInt32BE((uint)key.Length), key, data);

    /// <summary>
    /// Sections de tous les postes de la personne, ou null si l'annuaire n'a pas de réglages pour elle.
    /// </summary>
    /// <exception cref="InvalidDataException">Fichier altéré, signé par une autre clé ou chiffré pour quelqu'un d'autre.</exception>
    public static List<PcSettings>? Read(string directory, IMemberKeyProtector protector, SigningKey me)
    {
        var sid = protector.CurrentUserSid;
        var path = PathFor(directory, sid);
        if (!File.Exists(path)) return null;
        var envelope = JsonSerializer.Deserialize<Envelope>(File.ReadAllBytes(path), Json.Options)
            ?? throw new InvalidDataException(T("Réglages personnels illisibles.", "Personal settings unreadable."));
        if (envelope.Format != Format || envelope.Sid != sid || envelope.Key is null || envelope.Data is null || envelope.Signature is null)
            throw new InvalidDataException(T("Réglages personnels d'un format inconnu.", "Personal settings in an unknown format."));
        if (!SigningPublicKey.Verify(me.PublicKey, Signed(sid, envelope.Key, envelope.Data), envelope.Signature))
            throw new InvalidDataException(T("Réglages personnels non signés par votre clé : ignorés.", "Personal settings not signed by your key: ignored."));
        var key = protector.TryUnprotect(envelope.Key)
            ?? throw new InvalidDataException(T("Réglages personnels chiffrés pour un autre compte.", "Personal settings encrypted for another account."));
        try
        {
            var payload = JsonSerializer.Deserialize<Payload>(Primitives.Open(key, envelope.Data, Aad(sid)), Json.Options);
            if (payload is null || payload.Format != Format || payload.Sid != sid)
                throw new InvalidDataException(T("Réglages personnels incohérents.", "Inconsistent personal settings."));
            return payload.Pcs ?? [];
        }
        finally { Array.Clear(key); }
    }

    /// <summary>
    /// Écrit la section de ce poste (remplace l'ancienne, garde celles des autres postes, oublie les postes trop anciens).
    /// Des réglages illisibles (altérés) sont remplacés : seule la section de ce poste reste alors.
    /// </summary>
    public static void Write(string directory, IMemberKeyProtector protector, SigningKey me, PcSettings mine, DateTimeOffset? now = null)
    {
        var sid = protector.CurrentUserSid;
        List<PcSettings> pcs;
        try { pcs = Read(directory, protector, me) ?? []; }
        catch (Exception e) when (e is InvalidDataException or JsonException or System.Security.Cryptography.CryptographicException) { pcs = []; }
        var limit = (now ?? DateTimeOffset.UtcNow) - Forgotten;
        pcs = pcs.Where(p => p.Pc != mine.Pc && p.Saved >= limit).Append(mine).OrderBy(p => p.Saved).ToList();
        var key = Primitives.RandomKey();
        try
        {
            var data = Primitives.Seal(key, JsonSerializer.SerializeToUtf8Bytes(new Payload(Format, sid, pcs), Json.Options), Aad(sid));
            var wrapped = protector.Protect(sid, key, me.PublicKey);
            var envelope = new Envelope(Format, sid, wrapped, data, me.Sign(Signed(sid, wrapped, data)));
            var path = PathFor(directory, sid);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(envelope, Json.Options));
            File.Move(tmp, path, overwrite: true);
        }
        finally { Array.Clear(key); }
    }

    /// <summary>Dossiers des autres postes qui ne sont pas encore reliés ici (même partage), du plus récent au plus ancien.</summary>
    public static List<(RoamingFolder Folder, PcSettings From)> MissingHere(IEnumerable<PcSettings> pcs, string thisPc, IEnumerable<string> linkedShares)
    {
        static string Norm(string p) => p.Replace('/', '\\').TrimEnd('\\').ToUpperInvariant();
        var linked = linkedShares.Select(Norm).ToHashSet();
        // Un poste relié par l'adresse IP du serveur, l'autre par son nom (0.56.0) : même dossier, rien à proposer.
        bool Known(string p) => linked.Any(l => Sync.ServerName.SameButForServer(l, p));
        var found = new List<(RoamingFolder, PcSettings)>();
        foreach (var pc in pcs.Where(p => p.Pc != thisPc).OrderByDescending(p => p.Saved))
            foreach (var f in pc.Folders)
                if (!Known(Norm(f.SharePath)) && linked.Add(Norm(f.SharePath))) found.Add((f, pc));
        return found;
    }

    /// <summary>Préférences du poste le plus récemment enregistré (autre que celui-ci), ou null.</summary>
    public static PcSettings? LatestOther(IEnumerable<PcSettings> pcs, string thisPc) =>
        pcs.Where(p => p.Pc != thisPc).OrderByDescending(p => p.Saved).FirstOrDefault();
}
