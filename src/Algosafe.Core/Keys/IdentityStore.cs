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

    /// <summary>
    /// Garde de la fiche du compte courant (null : aucune, dans les essais). L'agent et l'outil la fixent au démarrage :
    /// n'importe quel compte du domaine peut chiffrer par DPAPI-NG pour le SID d'un autre, donc fabriquer une fiche que
    /// l'agent de la victime ouvrirait sans erreur (voir <see cref="OwnIdentityGuard"/>).
    /// </summary>
    public static OwnIdentityGuard? Guard { get; set; }

    /// <summary>Garde utilisée par cet annuaire (celle fixée au démarrage, par défaut).</summary>
    public OwnIdentityGuard? OwnGuard { get; init; } = Guard;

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
                var record = JsonSerializer.Deserialize<IdentityRecord>(Files.ShareLimits.ReadAllText(file, Files.ShareLimits.IdentityRecord), Json.Options);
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
        return File.Exists(path) ? JsonSerializer.Deserialize<IdentityRecord>(Files.ShareLimits.ReadAllText(path, Files.ShareLimits.IdentityRecord), Json.Options) : null;
    }

    /// <summary>
    /// Ajoute à la fiche d'un compte du domaine sa clé post-quantique (voir <see cref="DomainPostQuantum"/>) : la clé de
    /// signature et la clé privée protégée restent celles de la fiche en place, la clé ajoutée doit être signée par elle.
    /// </summary>
    public void PublishPostQuantum(IdentityRecord record)
    {
        var existing = Find(record.Sid) ?? throw new InvalidOperationException(T($"Aucune fiche pour {record.Sid}.", $"No record for {record.Sid}."));
        if (!existing.PublicKey.AsSpan().SequenceEqual(record.PublicKey) || !existing.ProtectedPrivateKey.AsSpan().SequenceEqual(record.ProtectedPrivateKey))
            throw new InvalidOperationException(T("La fiche a changé entre-temps : recommencez.", "The record changed in the meantime: try again."));
        if (DomainPostQuantum.VerifiedPublicKey(record) is null)
            throw new InvalidDataException(T("Clé post-quantique non signée par la clé de signature de la fiche.", "Post-quantum key not signed by the record's signing key."));
        var path = PathFor(record.Sid);
        var json = JsonSerializer.Serialize(record, Json.Options);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
        OwnGuard?.Created(record.Sid, path, record, json);
    }

    /// <summary>Crée la clé de signature du compte courant (erreur si elle existe déjà).</summary>
    public IdentityRecord Create(IMemberKeyProtector protector)
    {
        var sid = protector.CurrentUserSid;
        if (OffDomainIdentity.IsKeyId(sid)) throw new InvalidOperationException(T("Une identité sans domaine se crée avec OffDomainIdentity.Create.", "A no-domain identity is created with OffDomainIdentity.Create."));
        if (File.Exists(PathFor(sid))) throw new InvalidOperationException(T($"Une identité existe déjà pour {sid}.", $"An identity already exists for {sid}."));
        using var key = PostQuantumPolicy.NewKeysHybrid ? SigningKey.GenerateHybrid() : SigningKey.Generate();
        var pkcs8 = key.ExportPrivate();
        var record = new IdentityRecord(sid, key.PublicKey, protector.Protect(sid, pkcs8));
        Array.Clear(pkcs8);
        System.IO.Directory.CreateDirectory(Directory);
        var json = JsonSerializer.Serialize(record, Json.Options);
        File.WriteAllText(PathFor(sid), json);
        OwnGuard?.Created(sid, PathFor(sid), record, json);
        return record;
    }

    /// <summary>
    /// Clé de signature du compte courant pour cet annuaire : si ce poste garde la copie d'une fiche que ce compte avait déjà
    /// (annuaire supprimé, ou nouvel annuaire ailleurs sur le partage), cette fiche est remise et la même clé resservira ;
    /// sinon une nouvelle clé est créée (0.20.0). Sans cela, supprimer l'annuaire faisait perdre ses rôles : la liste des
    /// services et les dossiers connaissent l'ancienne clé, plus la nouvelle. Renvoie la fiche et si elle a été remise.
    /// </summary>
    public (IdentityRecord Record, bool Restored) CreateOrRestore(IMemberKeyProtector protector)
    {
        var sid = protector.CurrentUserSid;
        if (Find(sid) is { } existing) return (existing, false);
        if (RestoreFromCopy(protector, sid) is { } restored) return (restored, true);
        return (Create(protector), false);
    }

    /// <summary>
    /// Fiche du compte courant disparue de l'annuaire (annuaire supprimé avec les dossiers, ou recréé vide) : la remet depuis
    /// la copie que ce poste garde, sans jamais créer de nouvelle clé (0.40.0). Appelé à chaque ouverture de l'identité,
    /// comme la fiche sans domaine est republiée : les autres retrouvent la personne dans l'annuaire sans qu'elle ait rien
    /// à refaire. Rien n'est remis après une réinitialisation complète (copies oubliées). Renvoie vrai si la fiche a été remise.
    /// </summary>
    public bool RestoreOwnIfMissing(IMemberKeyProtector protector)
    {
        var sid = protector.CurrentUserSid;
        if (OffDomainIdentity.IsKeyId(sid) || OwnGuard is null || File.Exists(PathFor(sid))) return false;
        // Partage injoignable : on ne recrée pas l'annuaire à côté de rien.
        var parent = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Directory).TrimEnd('\\', '/'));
        if (parent is null || !System.IO.Directory.Exists(parent)) return false;
        try { return RestoreFromCopy(protector, sid) is not null; }
        catch (IOException) { return File.Exists(PathFor(sid)); } // remise en même temps par un autre processus
    }

    /// <summary>
    /// Inscrit aussi dans cet annuaire la fiche que le compte courant a dans un autre (0.52.2) : même clé, et sa clé
    /// post-quantique si elle a été ajoutée depuis. À n'appeler qu'avec une fiche dont ce compte vient d'ouvrir la clé
    /// (<see cref="OpenOwn"/>). Une autre clé déjà inscrite ici n'est jamais remplacée. Renvoie vrai si la fiche a été écrite.
    /// </summary>
    public bool PublishCopy(IdentityRecord own)
    {
        if (Find(own.Sid) is { } existing)
        {
            if (!existing.PublicKey.AsSpan().SequenceEqual(own.PublicKey))
                throw new InvalidOperationException(T($"Une autre clé est déjà inscrite pour ce compte dans {Directory} : elle est gardée.", $"Another key is already registered for this account in {Directory}: it is kept."));
            if (DomainPostQuantum.VerifiedPublicKey(own) is null || DomainPostQuantum.VerifiedPublicKey(existing) is not null
                || !existing.ProtectedPrivateKey.AsSpan().SequenceEqual(own.ProtectedPrivateKey)) return false;
            PublishPostQuantum(own);
            return true;
        }
        var parent = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Directory).TrimEnd('\\', '/'));
        if (parent is null || !System.IO.Directory.Exists(parent)) throw new IOException(T($"Annuaire injoignable : {Directory}.", $"Directory unreachable: {Directory}."));
        System.IO.Directory.CreateDirectory(Directory);
        var path = PathFor(own.Sid);
        var json = JsonSerializer.Serialize(own, Json.Options);
        using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) fs.Write(System.Text.Encoding.UTF8.GetBytes(json));
        OwnGuard?.Created(own.Sid, path, own, json);
        return true;
    }

    /// <summary>
    /// Annuaire déplacé (0.54.0) : la fiche de ce compte y a été copiée par l'installateur, qui en est donc propriétaire. Elle
    /// est réécrite à l'identique par son titulaire, une fois sa clé ouverte et vérifiée : ses autres postes l'acceptent
    /// alors dès la première ouverture. Renvoie vrai si elle a été réécrite.
    /// </summary>
    public bool TakeBackOwn(IMemberKeyProtector protector)
    {
        var sid = protector.CurrentUserSid;
        if (OffDomainIdentity.IsKeyId(sid) || OwnGuard is not { } guard || Find(sid) is not { } record) return false;
        var path = PathFor(sid);
        if (!guard.OwnedByAnother(sid, path)) return false;
        using (var key = OpenOwn(protector))
            if (!key.PublicKey.AsSpan().SequenceEqual(record.PublicKey)) return false;
        var json = JsonSerializer.Serialize(record, Json.Options);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
        guard.Created(sid, path, record, json);
        return true;
    }

    /// <summary>Remet la fiche de ce compte depuis la copie du poste que ce compte sait ouvrir ; null si aucune.</summary>
    private IdentityRecord? RestoreFromCopy(IMemberKeyProtector protector, string sid)
    {
        if (OffDomainIdentity.IsKeyId(sid) || OwnGuard is not { } guard) return null;
        foreach (var copy in guard.SavedCopies(sid))
        {
            var pkcs8 = protector.TryUnprotect(copy.Record.ProtectedPrivateKey);
            if (pkcs8 is null) continue; // fiche d'un autre poste ou compte : ce compte ne l'ouvre pas
            try
            {
                using var key = SigningKey.ImportPrivate(pkcs8);
                if (!key.PublicKey.AsSpan().SequenceEqual(copy.Record.PublicKey)) continue;
            }
            catch (CryptographicException) { continue; }
            finally { Array.Clear(pkcs8); }
            System.IO.Directory.CreateDirectory(Directory);
            var path = PathFor(sid);
            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) fs.Write(System.Text.Encoding.UTF8.GetBytes(copy.Json));
            guard.Created(sid, path, copy.Record, copy.Json);
            return copy.Record;
        }
        return null;
    }

    /// <summary>
    /// Clé de ce compte dont la clé publique est <paramref name="wanted"/>, prise dans les copies de fiches que ce poste garde
    /// (0.36.5) : une clé d'installateur reste utilisable après la recréation de la fiche dans l'annuaire (nouvel annuaire,
    /// réinitialisation partielle…). Seul ce compte sait ouvrir ces copies. Null si aucune ne correspond.
    /// </summary>
    public SigningKey? OpenSavedCopy(IMemberKeyProtector protector, byte[] wanted)
    {
        var sid = protector.CurrentUserSid;
        if (OffDomainIdentity.IsKeyId(sid) || OwnGuard is not { } guard) return null;
        foreach (var copy in guard.SavedCopies(sid))
        {
            if (!copy.Record.PublicKey.AsSpan().SequenceEqual(wanted)) continue;
            var pkcs8 = protector.TryUnprotect(copy.Record.ProtectedPrivateKey);
            if (pkcs8 is null) continue;
            try
            {
                var key = SigningKey.ImportPrivate(pkcs8);
                if (key.PublicKey.AsSpan().SequenceEqual(wanted)) return key;
                key.Dispose();
            }
            catch (CryptographicException) { }
            finally { Array.Clear(pkcs8); }
        }
        return null;
    }

    /// <summary>
    /// Remet dans cet annuaire une clé de signature exportée (0.22.0) : la fiche doit être celle du compte courant et ce compte
    /// doit savoir l'ouvrir. Refusé si l'annuaire contient déjà une autre clé pour ce compte (réinitialiser d'abord).
    /// Renvoie faux si la même fiche y était déjà.
    /// </summary>
    public bool ImportOwn(IMemberKeyProtector protector, string json)
    {
        var sid = protector.CurrentUserSid;
        if (OffDomainIdentity.IsKeyId(sid)) throw new InvalidOperationException(T("Une identité sans domaine se retrouve avec son code papier.", "A no-domain identity is restored with its paper code."));
        IdentityRecord record;
        try { record = JsonSerializer.Deserialize<IdentityRecord>(json, Json.Options) ?? throw new InvalidDataException(T("Fiche vide.", "Empty record.")); }
        catch (JsonException) { throw new InvalidDataException(T("Ce fichier n'est pas une clé de signature Algosafe.", "This file is not an Algosafe signing key.")); }
        if (record.Sid != sid) throw new InvalidDataException(T("Cette clé de signature appartient à un autre compte.", "This signing key belongs to another account."));
        var pkcs8 = protector.TryUnprotect(record.ProtectedPrivateKey)
            ?? throw new UnauthorizedAccessException(T("Ce compte Windows n'ouvre pas cette clé de signature.", "This Windows account cannot open this signing key."));
        try
        {
            using var key = SigningKey.ImportPrivate(pkcs8);
            if (!key.PublicKey.AsSpan().SequenceEqual(record.PublicKey)) throw new InvalidDataException(T("Fiche d'identité incohérente.", "Inconsistent identity record."));
        }
        finally { Array.Clear(pkcs8); }
        if (Find(sid) is { } existing)
        {
            if (existing.PublicKey.AsSpan().SequenceEqual(record.PublicKey)) return false;
            throw new InvalidOperationException(T("L'annuaire contient déjà une autre clé pour votre compte : réinitialisez d'abord les réglages en effaçant votre clé.",
                                                  "The directory already holds another key for your account: first reset the settings, erasing your key."));
        }
        System.IO.Directory.CreateDirectory(Directory);
        var path = PathFor(sid);
        using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) fs.Write(System.Text.Encoding.UTF8.GetBytes(json));
        OwnGuard?.Forget(sid); // l'ancienne clé mémorisée ne doit pas faire refuser celle qu'on remet
        OwnGuard?.Created(sid, path, record, json);
        return true;
    }

    /// <summary>
    /// Réinitialisation complète demandée par la personne (0.21.0) : efface SA fiche de cet annuaire et les copies que ce poste
    /// en garde. Sans retour : les rôles et dossiers signés avec cette clé ne peuvent plus l'être par elle. Renvoie vrai si
    /// une fiche a été effacée.
    /// </summary>
    public bool DeleteOwn(string sid)
    {
        var path = PathFor(sid);
        bool deleted = File.Exists(path);
        if (deleted) File.Delete(path);
        OwnGuard?.Forget(sid);
        return deleted;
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
        OwnGuard?.Check(protector.CurrentUserSid, PathFor(protector.CurrentUserSid), record);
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

/// <summary>
/// Protège la fiche d'identité du compte courant contre une fiche fabriquée ou remplacée dans l'annuaire du partage.
/// La clé publique de sa fiche est mémorisée sur le poste (avec une copie de la fiche) à sa création ou à sa première
/// ouverture ; ensuite, une fiche différente est refusée. À la première ouverture sur un poste, une fiche dont le
/// propriétaire NTFS est un autre compte est refusée aussi (fiche déposée par quelqu'un d'autre avant la première utilisation).
/// </summary>
/// <param name="pins">Mémoire du poste (dossier des épingles).</param>
/// <param name="ownerOf">SID du propriétaire d'un fichier (null : inconnu, pas de contrôle).</param>
/// <param name="harden">Retire aux autres comptes le droit de modifier la fiche qui vient d'être créée (au mieux).</param>
public sealed class OwnIdentityGuard(PinStore pins, Func<string, string?>? ownerOf = null, Action<string>? harden = null)
{
    /// <summary>Mémoire propre au compte et à l'annuaire (deux partages ont chacun leur annuaire et leurs fiches).</summary>
    private static string PinName(string sid, string path) => "identite-" + sid + "-" + Convert.ToHexString(Crypto.Primitives.Sha256(
        System.Text.Encoding.UTF8.GetBytes((System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) ?? "").TrimEnd('\\', '/').ToUpperInvariant())))[..16];

    /// <summary>Groupe local « Administrateurs ».</summary>
    public const string AdministratorsSid = "S-1-5-32-544";

    private readonly List<string> _administratorsOwned = [];

    /// <summary>
    /// Fiches de ce compte adoptées à la première ouverture alors que leur propriétaire est le groupe des administrateurs
    /// (revue du 12/12, F2) : l'utilisateur doit vérifier son empreinte avec une personne qui l'a ajouté.
    /// </summary>
    public IReadOnlyList<string> AdministratorsOwnedRecords { get { lock (_administratorsOwned) return [.. _administratorsOwned]; } }

    /// <summary>Levé à chaque fiche adoptée dont le propriétaire est le groupe des administrateurs (chemin de la fiche).</summary>
    public event Action<string>? AdministratorsOwned;

    /// <summary>La fiche appartient-elle à un autre compte, d'après son propriétaire NTFS (inconnu : non) ?</summary>
    public bool OwnedByAnother(string sid, string path) => Owner(path) is { } owner && owner != sid;

    private string? Owner(string path)
    {
        try { return ownerOf?.Invoke(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException or InvalidOperationException) { return null; }
    }

    /// <summary>Fiche créée par ce poste : sa clé est mémorisée, et la fiche protégée sur le partage.</summary>
    public void Created(string sid, string path, IdentityRecord record, string json)
    {
        pins.SetNamed(PinName(sid, path), SigningPublicKey.FingerprintOf(record.PublicKey));
        pins.SaveText(PinName(sid, path) + ".json", json);
        try { harden?.Invoke(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException or InvalidOperationException) { }
    }

    /// <summary>
    /// Copies des fiches de ce compte gardées par ce poste (une par annuaire où il a eu une clé), de la plus récente à la plus
    /// ancienne. Seule la fiche dont la clé publique est celle mémorisée avec elle est rendue.
    /// </summary>
    public IReadOnlyList<(IdentityRecord Record, string Json)> SavedCopies(string sid)
    {
        var list = new List<(IdentityRecord, string, DateTime)>();
        foreach (var file in pins.Find("identite-" + sid + "-*.json"))
        {
            try
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(file);
                var json = File.ReadAllText(file);
                var record = JsonSerializer.Deserialize<IdentityRecord>(json, Json.Options);
                if (record is null || record.Sid != sid || pins.GetNamed(name) is not { } known
                    || !known.AsSpan().SequenceEqual(SigningPublicKey.FingerprintOf(record.PublicKey))) continue;
                list.Add((record, json, File.GetLastWriteTimeUtc(file)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or ArgumentException) { }
        }
        return list.OrderByDescending(x => x.Item3).Select(x => (x.Item1, x.Item2)).ToList();
    }

    /// <summary>Oublie la clé mémorisée de ce compte et les copies de ses fiches (réinitialisation complète).</summary>
    public void Forget(string sid)
    {
        foreach (var f in pins.Find("identite-" + sid + "-*")) File.Delete(f);
    }

    /// <summary>Vérifie la fiche du compte courant avant d'en ouvrir la clé.</summary>
    /// <exception cref="IdentityTamperedException">Fiche remplacée, ou déposée par un autre compte.</exception>
    public void Check(string sid, string path, IdentityRecord record)
    {
        if (OffDomainIdentity.IsKeyId(sid)) return; // identifiant lié à la clé, clé privée gardée sur le poste
        var fingerprint = SigningPublicKey.FingerprintOf(record.PublicKey);
        var known = pins.GetNamed(PinName(sid, path));
        if (known is not null)
        {
            if (known.AsSpan().SequenceEqual(fingerprint)) return;
            throw new IdentityTamperedException(T(
                $"Votre fiche d'identité dans l'annuaire ({path}) ne correspond plus à la clé mémorisée par ce poste : quelqu'un a pu la remplacer. " +
                $"Algosafe ne signe plus rien avec elle. Prévenez le responsable de service ; une copie de votre fiche d'origine est gardée dans {pins.PathOf(PinName(sid, path) + ".json")}.",
                $"Your identity record in the directory ({path}) no longer matches the key remembered by this PC: someone may have replaced it. " +
                $"Algosafe no longer signs anything with it. Tell the department manager; a copy of your original record is kept in {pins.PathOf(PinName(sid, path) + ".json")}."));
        }
        // Annuaire déplacé (0.54.0) : la fiche copiée par l'installateur a changé de propriétaire, mais ce poste connaît déjà
        // cette clé publique par un autre annuaire. L'ouverture vérifie ensuite que la clé privée est bien la sienne.
        bool sameKey = SavedCopies(sid).Any(c => c.Record.PublicKey.AsSpan().SequenceEqual(record.PublicKey));
        var owner = sameKey ? null : Owner(path);
        // Propriétaire inconnu : pas de contrôle. Groupe des administrateurs (fichiers copiés par le service informatique) :
        // adoptée, mais un administrateur du poste ou du serveur a pu la fabriquer : l'agent demande de vérifier l'empreinte.
        if (owner == AdministratorsSid)
        {
            lock (_administratorsOwned) _administratorsOwned.Add(path);
            AdministratorsOwned?.Invoke(path);
        }
        else if (owner is not null && owner != sid)
            throw new IdentityTamperedException(T(
                $"Une fiche d'identité à votre nom existe dans l'annuaire ({path}), mais elle a été déposée par un autre compte ({owner}). " +
                "Algosafe ne l'utilise pas : elle a pu être fabriquée pour signer à votre place. Prévenez le responsable de service, qui la supprimera ; votre clé sera alors créée.",
                $"An identity record in your name exists in the directory ({path}), but it was placed there by another account ({owner}). " +
                "Algosafe does not use it: it may have been forged to sign in your name. Tell the department manager, who will delete it; your key will then be created."));
        pins.SetNamed(PinName(sid, path), fingerprint);
        try { pins.SaveText(PinName(sid, path) + ".json", JsonSerializer.Serialize(record, Json.Options)); } catch (IOException) { }
    }
}

/// <summary>La fiche d'identité du compte courant a été remplacée, ou déposée par un autre compte.</summary>
public sealed class IdentityTamperedException(string message) : UnauthorizedAccessException(message);
