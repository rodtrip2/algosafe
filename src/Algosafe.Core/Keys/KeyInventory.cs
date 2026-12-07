using System.Text.Json;
using Algosafe.Core.Fleet;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Keys;

/// <summary>Sorte de clé possédée par la personne.</summary>
public enum OwnedKeyKind { Signing, OffDomainIdentity, Recovery }

/// <summary>Un fichier d'une clé à exporter : son contenu vient d'un fichier existant, ou est écrit (clé publique tirée de la liste).</summary>
public sealed record KeyFile(string FileName, string? Source, byte[]? Content);

/// <summary>
/// Une clé que la personne possède (0.22.0) : clé de signature, identité hors domaine, clé de récupération d'un de ses rôles
/// ou trouvée sur une clé USB. <paramref name="Missing"/> dit ce qui manque (fichier privé introuvable…).
/// </summary>
public sealed record OwnedKey(OwnedKeyKind Kind, string Label, string Fingerprint, string Protection, IReadOnlyList<string> Uses,
    IReadOnlyList<KeyFile> Files, string? Missing)
{
    /// <summary>Le secret de la clé est-il dans les fichiers à exporter (et pas seulement sa partie publique) ?</summary>
    public bool HasPrivatePart => Kind != OwnedKeyKind.Recovery || Files.Any(f => f.FileName.EndsWith(".prive.json", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Liste des clés qu'une personne possède, et leur export (0.22.0). Rien n'est déchiffré : chaque fichier exporté reste protégé
/// comme il l'est déjà (clé de signature : DPAPI-NG pour le seul compte Windows ; clé de récupération : code papier ;
/// identité hors domaine : protection de ce poste). L'export sert de sauvegarde, à ranger hors du partage.
/// </summary>
public static class KeyInventory
{
    /// <summary>Dossiers où chercher des clés de récupération : « Algosafe-cles » des clés USB branchées, et des dossiers donnés.</summary>
    public static IEnumerable<string> DefaultSearchFolders(IEnumerable<string> extra)
    {
        foreach (var d in DriveInfo.GetDrives())
        {
            string? root = null;
            try { if (d.DriveType == DriveType.Removable && d.IsReady) root = d.RootDirectory.FullName; }
            catch (IOException) { }
            if (root is not null) { yield return Path.Combine(root, "Algosafe-cles"); yield return root; }
        }
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Algosafe-cles");
        foreach (var e in extra) yield return e;
    }

    /// <summary>Clés privées de récupération (.prive.json) trouvées dans ces dossiers (sans descendre dans les sous-dossiers).</summary>
    public static IReadOnlyList<(string Path, RecoveryPrivateFile Key)> FindRecoveryFiles(IEnumerable<string> folders)
    {
        var found = new List<(string, RecoveryPrivateFile)>();
        foreach (var dir in folders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string[] files;
            try { files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.prive.json") : []; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in files)
            {
                try { found.Add((f, RecoveryKeyFiles.ReadPrivate(f))); }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { }
            }
        }
        return found;
    }

    /// <summary>Rôles de la personne qui ont une clé de récupération dans la liste des services.</summary>
    public static IEnumerable<(string Role, RecoveryPublicKey Key)> RecoveryRoles(ServiceListRecord list, string sid)
    {
        if (list.PoleSid == sid) yield return (T("responsable des services", "departments manager"), list.PoleRecovery);
        foreach (var p in list.PoleList.Where(p => p.CadreSid == sid)) yield return (T($"responsable du pôle « {p.Name} »", $"manager of the \"{p.Name}\" pole"), p.CadreRecovery);
        foreach (var s in list.Services.Where(s => s.CadreSid == sid)) yield return (T($"responsable du service « {s.Name} »", $"manager of the \"{s.Name}\" department"), s.CadreRecovery);
    }

    /// <summary>Clés que possède la personne <paramref name="sid"/>.</summary>
    /// <param name="store">Annuaire (null : aucun).</param>
    /// <param name="offDomainFile">Fichier de l'identité hors domaine de ce poste, s'il existe.</param>
    /// <param name="folders">Dossiers où chercher les clés de récupération (voir <see cref="DefaultSearchFolders"/>).</param>
    public static IReadOnlyList<OwnedKey> Gather(IdentityStore? store, string sid, ServiceListRecord? list, FleetRecord? fleet,
        string? offDomainFile, IEnumerable<string> folders)
    {
        var keys = new List<OwnedKey>();
        IdentityRecord? record = null;
        try { record = store?.Find(sid); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        if (record is not null && !OffDomainIdentity.IsKeyId(sid))
        {
            var uses = new List<string>();
            if (list is not null)
            {
                if (list.PoleSid == sid && list.PoleSigningKey.AsSpan().SequenceEqual(record.PublicKey)) uses.Add(T("responsable des services", "departments manager"));
                uses.AddRange(list.PoleList.Where(p => p.CadreSid == sid && p.CadreSigningKey.AsSpan().SequenceEqual(record.PublicKey)).Select(p => T($"responsable du pôle « {p.Name} »", $"manager of the \"{p.Name}\" pole")));
                uses.AddRange(list.Services.Where(s => s.CadreSid == sid && s.CadreSigningKey.AsSpan().SequenceEqual(record.PublicKey)).Select(s => T($"responsable du service « {s.Name} »", $"manager of the \"{s.Name}\" department")));
            }
            if (fleet?.Installer(sid) is { } i && i.SigningKey.AsSpan().SequenceEqual(record.PublicKey)) uses.Add(T("installateur du parc", "fleet installer"));
            uses.Add(T("signatures dans les dossiers que vous administrez", "signatures in the folders you administer"));
            keys.Add(new OwnedKey(OwnedKeyKind.Signing, T("Ma clé de signature", "My signing key"), FolderAccess.Fingerprint(record.PublicKey),
                T("DPAPI-NG : seul votre compte Windows l'ouvre, sur n'importe quel poste du domaine", "DPAPI-NG: only your Windows account opens it, on any PC of the domain"),
                uses, [new KeyFile($"cle-de-signature-{sid}.json", Path.Combine(store!.Directory, sid + ".json"), null)], null));
        }
        if (offDomainFile is not null && File.Exists(offDomainFile))
        {
            var fp = record is not null && OffDomainIdentity.IsKeyId(sid) ? FolderAccess.Fingerprint(record.PublicKey) : sid;
            keys.Add(new OwnedKey(OwnedKeyKind.OffDomainIdentity, T("Mon identité Algosafe (poste hors domaine)", "My Algosafe identity (PC outside a domain)"), fp,
                T("Protégée pour ce poste (compte Windows, TPM ou clé de sécurité) ; ailleurs, elle se retrouve avec votre code papier", "Protected for this PC (Windows account, TPM or security key); elsewhere, it is restored with your paper code"),
                [T("signature et ouverture de vos dossiers", "signing and opening your folders")],
                [new KeyFile("identite-sans-domaine.json", offDomainFile, null)], null));
        }

        var privates = FindRecoveryFiles(folders);
        var roles = list is null ? [] : RecoveryRoles(list, sid).ToList();
        var seen = new HashSet<string>();
        foreach (var group in roles.GroupBy(r => Convert.ToHexString(r.Key.Fingerprint)))
        {
            seen.Add(group.Key);
            var key = group.First().Key;
            var priv = privates.FirstOrDefault(p => p.Key.PublicKey.AsSpan().SequenceEqual(key.PublicKey));
            keys.Add(RecoveryEntry(key.Label, key.PublicKey, group.Select(g => g.Role).ToList(), priv.Path, priv.Key?.SecurityKeys?.Count ?? 0,
                priv.Path is null ? T("Fichier .prive.json introuvable : branchez la clé USB où vous l'avez rangé, ou « Chercher dans un dossier… ».",
                                      ".prive.json file not found: plug in the USB drive where you stored it, or \"Search a folder…\".") : null));
        }
        foreach (var (path, key) in privates)
        {
            var fp = Convert.ToHexString(new RecoveryPublicKey(key.Label, key.PublicKey).Fingerprint);
            if (!seen.Add(fp)) continue;
            keys.Add(RecoveryEntry(key.Label, key.PublicKey, [T("aucun rôle dans la liste des services de ce poste", "no role in this PC's department list")], path, key.SecurityKeys?.Count ?? 0, null));
        }
        return keys;
    }

    private static OwnedKey RecoveryEntry(string label, byte[] publicKey, IReadOnlyList<string> uses, string? privatePath, int securityKeys, string? missing)
    {
        var name = SafeName(label);
        var pubJson = JsonSerializer.SerializeToUtf8Bytes(new RecoveryPublicKey(label, publicKey), Json.Options);
        var files = new List<KeyFile> { new($"{name}.pub.json", null, pubJson) };
        if (privatePath is not null) files.Add(new KeyFile($"{name}.prive.json", privatePath, null));
        return new OwnedKey(OwnedKeyKind.Recovery, T($"Clé de récupération « {label} »", $"Recovery key \"{label}\""),
            Convert.ToHexString(Crypto.Primitives.Sha256(publicKey))[..16],
            T("Partie privée chiffrée par votre code papier (48 chiffres)", "Private part encrypted with your paper code (48 digits)")
            + (securityKeys > 0 ? T($", et ouvrable par {securityKeys} YubiKey(s)", $", and openable by {securityKeys} YubiKey(s)") : ""), uses, files, missing);
    }

    private static string SafeName(string name)
    {
        var clean = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '\\' or '/' or ':' ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(clean) || clean is "." or ".." ? "cle" : clean;
    }

    /// <summary>
    /// Exporte les clés dans un nouveau dossier daté sous <paramref name="target"/> (jamais par-dessus un fichier), avec un
    /// LISEZMOI.txt qui dit ce qu'est chaque fichier et comment il est protégé. Renvoie le dossier créé.
    /// </summary>
    public static string Export(IReadOnlyList<OwnedKey> keys, string target, DateTime now)
    {
        if (keys.Count == 0) throw new ArgumentException(T("Aucune clé à exporter.", "No key to export."));
        var dir = Path.Combine(target, "Algosafe-cles-" + now.ToString("yyyyMMdd-HHmmss"));
        if (Directory.Exists(dir)) throw new IOException(T("Ce dossier d'export existe déjà : réessayez dans une seconde.", "This export folder already exists: try again in a second."));
        Directory.CreateDirectory(dir);
        var readme = new List<string>
        {
            T("Clés Algosafe exportées le ", "Algosafe keys exported on ") + now.ToString("dd/MM/yyyy HH:mm"),
            T("Rangez ce dossier hors du partage (clé USB sous clé). Aucun fichier n'est en clair :", "Keep this folder away from the share (locked-away USB drive). No file is in plain text:"),
            "",
        };
        foreach (var k in keys)
        {
            readme.Add($"- {k.Label} ({k.Fingerprint})");
            readme.Add("  " + T("Protection : ", "Protection: ") + k.Protection);
            readme.Add("  " + T("Sert à : ", "Used for: ") + string.Join(", ", k.Uses));
            foreach (var f in k.Files)
            {
                var path = Unique(Path.Combine(dir, f.FileName));
                if (f.Content is not null) File.WriteAllBytes(path, f.Content);
                else File.Copy(f.Source!, path);
                readme.Add("  " + T("Fichier : ", "File: ") + Path.GetFileName(path));
            }
            if (k.Missing is not null) readme.Add("  " + T("Manque : ", "Missing: ") + k.Missing);
            readme.Add("");
        }
        readme.Add(T("Clé de signature : « Mes clés… » > « Importer ma clé de signature… » la remet dans l'annuaire (même compte Windows).",
                     "Signing key: \"My keys…\" > \"Import my signing key…\" puts it back in the directory (same Windows account)."));
        readme.Add(T("Clé de récupération : utilisée avec son code papier dans « Récupérer des fichiers… ».",
                     "Recovery key: used with its paper code in \"Recover files…\"."));
        File.WriteAllLines(Path.Combine(dir, T("LISEZMOI.txt", "README.txt")), readme);
        return dir;
    }

    private static string Unique(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileName(path);
        var dot = name.IndexOf('.');
        var (stem, ext) = dot > 0 ? (name[..dot], name[dot..]) : (name, "");
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }
}
