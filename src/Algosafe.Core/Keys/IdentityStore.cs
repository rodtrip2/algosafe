using System.Text.Json;
using Algosafe.Core.Signing;

namespace Algosafe.Core.Keys;

/// <summary>Fiche d'identité publiée sur le partage : clé publique de signature + clé privée protégée.</summary>
public sealed record IdentityRecord(string Sid, byte[] PublicKey, byte[] ProtectedPrivateKey);

/// <summary>
/// Annuaire des clés de signature, dans un dossier du partage (un fichier par SID).
/// La clé privée est protégée par DPAPI-NG pour le seul compte concerné : elle suit
/// l'utilisateur d'un poste à l'autre sans dépendre du TPM (choix validé le 26/11).
/// </summary>
public sealed class IdentityStore(string directory)
{
    public string Directory { get; } = directory;

    private string PathFor(string sid) => Path.Combine(Directory, sid + ".json");

    public IdentityRecord? Find(string sid)
    {
        var path = PathFor(sid);
        return File.Exists(path) ? JsonSerializer.Deserialize<IdentityRecord>(File.ReadAllText(path), Json.Options) : null;
    }

    /// <summary>Crée la clé de signature du compte courant (erreur si elle existe déjà).</summary>
    public IdentityRecord Create(IMemberKeyProtector protector)
    {
        var sid = protector.CurrentUserSid;
        if (File.Exists(PathFor(sid))) throw new InvalidOperationException($"Une identité existe déjà pour {sid}.");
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
        var record = Find(protector.CurrentUserSid)
            ?? throw new InvalidOperationException("Aucune clé de signature pour ce compte : créez-la d'abord.");
        var pkcs8 = protector.TryUnprotect(record.ProtectedPrivateKey)
            ?? throw new UnauthorizedAccessException("Impossible d'ouvrir la clé de signature de ce compte.");
        try
        {
            var key = SigningKey.ImportPrivate(pkcs8);
            if (!key.PublicKey.AsSpan().SequenceEqual(record.PublicKey))
                throw new InvalidDataException("Fiche d'identité incohérente.");
            return key;
        }
        finally { Array.Clear(pkcs8); }
    }
}
