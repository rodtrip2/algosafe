using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Keys;

/// <summary>
/// Fiche d'identité publiée sur le partage : clé publique de signature + clé privée protégée (compte du domaine).
/// Une personne sans domaine (« K-… ») n'y met pas sa clé privée (ProtectedPrivateKey vide) mais son nom, sa clé
/// d'échange signée et la copie de secours chiffrée par son code papier. Ces champs sont absents des fiches du domaine.
/// </summary>
public sealed record IdentityRecord(string Sid, byte[] PublicKey, byte[] ProtectedPrivateKey)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Name { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public byte[]? AgreementPublicKey { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public byte[]? AgreementSignature { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public PaperBackup? Backup { get; init; }
}

/// <summary>
/// Annuaire des clés de signature, dans un dossier du partage (un fichier par SID).
/// La clé privée est protégée par DPAPI-NG pour le seul compte concerné : elle suit
/// l'utilisateur d'un poste à l'autre sans dépendre du TPM (choix validé le 26/11).
/// </summary>
public sealed class IdentityStore(string directory)
{
    public string Directory { get; } = directory;

    private string PathFor(string sid)
    {
        if (sid.Length is 0 or > 200 || sid.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-')))
            throw new ArgumentException(T("Identifiant invalide.", "Invalid identifier."), nameof(sid));
        return Path.Combine(Directory, sid + ".json");
    }

    /// <summary>
    /// Publie la fiche d'une personne sans domaine, après vérification (identifiant tiré de la clé, clé d'échange signée).
    /// Une fiche existante n'est remplacée que par une fiche de la même clé de signature.
    /// </summary>
    public void PublishOffDomain(IdentityRecord record)
    {
        OffDomainIdentity.Verify(record);
        var existing = Find(record.Sid);
        if (existing is not null && !existing.PublicKey.AsSpan().SequenceEqual(record.PublicKey))
            throw new InvalidOperationException(T($"Une autre fiche existe déjà pour {record.Sid}.", $"Another record already exists for {record.Sid}."));
        System.IO.Directory.CreateDirectory(Directory);
        var path = PathFor(record.Sid);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(record, Json.Options));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Fiches des personnes sans domaine valides de l'annuaire (les fiches invalides sont ignorées).</summary>
    public IReadOnlyList<IdentityRecord> ListOffDomain()
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        var list = new List<IdentityRecord>();
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, OffDomainIdentity.Prefix + "*.json"))
        {
            try
            {
                var record = JsonSerializer.Deserialize<IdentityRecord>(File.ReadAllText(file), Json.Options);
                if (record is null || Path.GetFileNameWithoutExtension(file) != record.Sid) continue;
                OffDomainIdentity.Verify(record);
                list.Add(record);
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or CryptographicException or IOException) { }
        }
        return list.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>SID des comptes du domaine qui ont une fiche dans l'annuaire (ils ont déjà une clé Algosafe).</summary>
    public IReadOnlyList<string> ListDomainSids()
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        return System.IO.Directory.EnumerateFiles(Directory, "S-1-*.json")
            .Select(Path.GetFileNameWithoutExtension).OfType<string>()
            .Where(s => s.All(c => char.IsAsciiDigit(c) || c is '-' or 'S'))
            .Order(StringComparer.Ordinal).ToList();
    }

    public IdentityRecord? Find(string sid)
    {
        var path = PathFor(sid);
        return File.Exists(path) ? JsonSerializer.Deserialize<IdentityRecord>(File.ReadAllText(path), Json.Options) : null;
    }

    /// <summary>Crée la clé de signature du compte courant (erreur si elle existe déjà).</summary>
    public IdentityRecord Create(IMemberKeyProtector protector)
    {
        var sid = protector.CurrentUserSid;
        if (OffDomainIdentity.IsKeyId(sid)) throw new InvalidOperationException(T("Une identité sans domaine se crée avec OffDomainIdentity.Create.", "A no-domain identity is created with OffDomainIdentity.Create."));
        if (File.Exists(PathFor(sid))) throw new InvalidOperationException(T($"Une identité existe déjà pour {sid}.", $"An identity already exists for {sid}."));
        using var key = SigningKey.Generate();
        var pkcs8 = key.ExportPrivate();
        var record = new IdentityRecord(sid, key.PublicKey, protector.Protect(sid, pkcs8));
        Array.Clear(pkcs8);
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllText(PathFor(sid), JsonSerializer.Serialize(record, Json.Options));
        return record;
    }

    /// <summary>Ouvre la clé de signature du compte courant.</summary>
    public SigningKey OpenOwn(IMemberKeyProtector protector)
    {
        // Identité sans domaine : la clé est déjà ouverte sur ce poste ; l'appelant libère sa propre copie.
        if (protector is IdentityProtector { Own: { } own })
        {
            var copy = own.Signing.ExportPrivate();
            try { return SigningKey.ImportPrivate(copy); }
            finally { Array.Clear(copy); }
        }
        var record = Find(protector.CurrentUserSid)
            ?? throw new InvalidOperationException(T("Aucune clé de signature pour ce compte : créez-la d'abord.", "No signing key for this account: create it first."));
        var pkcs8 = protector.TryUnprotect(record.ProtectedPrivateKey)
            ?? throw new UnauthorizedAccessException(T("Impossible d'ouvrir la clé de signature de ce compte.", "Cannot open this account's signing key."));
        try
        {
            var key = SigningKey.ImportPrivate(pkcs8);
            if (!key.PublicKey.AsSpan().SequenceEqual(record.PublicKey))
                throw new InvalidDataException(T("Fiche d'identité incohérente.", "Inconsistent identity record."));
            return key;
        }
        finally { Array.Clear(pkcs8); }
    }
}
