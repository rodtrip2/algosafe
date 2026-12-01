using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Algosafe.Core.Crypto;
using Algosafe.Core.Files;
using Algosafe.Core.Recovery;
using Algosafe.Core.Signing;
using Konscious.Security.Cryptography;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Updates;

/// <summary>Clé publique de publication, épinglée dans l'agent (fichier publication.pub.json à côté du projet, ou agent.json).</summary>
public sealed record PublisherPublicKey(string Name, byte[] PublicKey)
{
    [System.Text.Json.Serialization.JsonIgnore] public byte[] Fingerprint => SigningPublicKey.FingerprintOf(PublicKey);
}

/// <summary>Clé privée de publication, chiffrée par une phrase secrète (Argon2id puis AES-256-GCM). Elle ne quitte pas le poste de l'éditeur.</summary>
public sealed record PublisherPrivateFile(string Name, byte[] PublicKey, byte[] Salt, Argon2Parameters Argon2, byte[] EncryptedPrivateKey);

public sealed record UpdateFile(string Name, long Size, byte[] Sha256);

/// <summary>Manifeste d'une version publiée : fichiers et empreintes, signé par la clé de publication.</summary>
public sealed record UpdateManifest(
    int Format,
    string Product,
    string Version,
    IReadOnlyList<UpdateFile> Files,
    string Notes,
    DateTimeOffset Timestamp,
    byte[] PublisherKey,
    byte[]? Signature = null)
{
    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Json.Options);
    public static UpdateManifest FromJson(byte[] json) =>
        JsonSerializer.Deserialize<UpdateManifest>(json, Json.Options) ?? throw new InvalidDataException(T("Manifeste vide.", "Empty manifest."));
    public byte[] SignedBytes() => Primitives.Concat("ALGS-mise-a-jour-v1"u8.ToArray(), (this with { Signature = null }).ToJson());
    public Version ParsedVersion => System.Version.Parse(Version);
}

/// <summary>
/// Publication des versions (sur le poste de l'éditeur, avec sa clé) : <c>algosafe publier</c>.
/// Arborescence du dossier des mises à jour : <c>&lt;version&gt;\fichiers + manifeste.json</c> et <c>derniere.json</c>.
/// </summary>
public static class Publisher
{
    public const int CurrentFormat = 1;
    public const string Product = "algosafe";
    public const string LatestFile = "derniere.json";
    public const string ManifestFile = "manifeste.json";
    public const int MinPassphrase = 12;

    public static (PublisherPublicKey Public, PublisherPrivateFile Private) Generate(string name, string passphrase, Argon2Parameters? argon2 = null)
    {
        if (passphrase.Length < MinPassphrase) throw new ArgumentException(T($"La phrase secrète doit comporter au moins {MinPassphrase} caractères.", $"The passphrase must have at least {MinPassphrase} characters."));
        argon2 ??= Argon2Parameters.Default;
        using var key = SigningKey.Generate();
        var salt = RandomNumberGenerator.GetBytes(16);
        var pkcs8 = key.ExportPrivate();
        var kek = Derive(passphrase, salt, argon2);
        try
        {
            return (new PublisherPublicKey(name, key.PublicKey),
                new PublisherPrivateFile(name, key.PublicKey, salt, argon2, Primitives.Seal(kek, pkcs8, Aad(name, key.PublicKey))));
        }
        finally { CryptographicOperations.ZeroMemory(pkcs8); CryptographicOperations.ZeroMemory(kek); }
    }

    public static SigningKey Open(PublisherPrivateFile file, string passphrase)
    {
        var kek = Derive(passphrase, file.Salt, file.Argon2);
        byte[] pkcs8;
        try { pkcs8 = Primitives.Open(kek, file.EncryptedPrivateKey, Aad(file.Name, file.PublicKey)); }
        catch (CryptographicException) { throw new UnauthorizedAccessException(T("Phrase secrète incorrecte.", "Incorrect passphrase.")); }
        finally { CryptographicOperations.ZeroMemory(kek); }
        try { return SigningKey.ImportPrivate(pkcs8); }
        finally { CryptographicOperations.ZeroMemory(pkcs8); }
    }

    /// <summary>Copie les fichiers dans &lt;dossier&gt;\&lt;version&gt;, écrit le manifeste signé, puis désigne cette version comme la dernière.</summary>
    public static UpdateManifest Publish(string updatesDir, string version, IReadOnlyList<string> files, string notes, SigningKey key)
    {
        var v = System.Version.Parse(version).ToString();
        if (files.Count == 0) throw new ArgumentException(T("Aucun fichier à publier.", "No file to publish."));
        if (TryReadLatest(updatesDir) is { } latest && System.Version.Parse(latest.Version) >= System.Version.Parse(v))
            throw new InvalidOperationException(T($"La version {latest.Version} est déjà publiée : choisissez un numéro plus grand.", $"Version {latest.Version} is already published: choose a higher number."));
        var target = Path.Combine(updatesDir, v);
        if (Directory.Exists(target)) throw new InvalidOperationException(T($"Le dossier {target} existe déjà.", $"The folder {target} already exists."));
        var staging = target + ".envoi";
        Directory.CreateDirectory(staging);
        var entries = new List<UpdateFile>();
        foreach (var f in files)
        {
            var name = Path.GetFileName(f);
            Updater.CheckName(name);
            var dest = Path.Combine(staging, name);
            File.Copy(f, dest);
            entries.Add(new UpdateFile(name, new FileInfo(dest).Length, Hash(dest)));
        }
        var manifest = new UpdateManifest(CurrentFormat, Product, v, entries, notes, DateTimeOffset.UtcNow, key.PublicKey);
        manifest = manifest with { Signature = key.Sign(manifest.SignedBytes()) };
        File.WriteAllBytes(Path.Combine(staging, ManifestFile), manifest.ToJson());
        Directory.Move(staging, target);
        var tmp = Path.Combine(updatesDir, LatestFile + ".tmp");
        File.WriteAllBytes(tmp, manifest.ToJson());
        File.Move(tmp, Path.Combine(updatesDir, LatestFile), overwrite: true);
        return manifest;
    }

    internal static UpdateManifest? TryReadLatest(string dir)
    {
        var p = Path.Combine(dir, LatestFile);
        return File.Exists(p) ? UpdateManifest.FromJson(File.ReadAllBytes(p)) : null;
    }

    internal static byte[] Hash(string path)
    {
        using var s = File.OpenRead(path);
        return SHA256.HashData(s);
    }

    private static byte[] Derive(string passphrase, byte[] salt, Argon2Parameters p)
    {
        Files.ShareLimits.Check(p);
        var bytes = Encoding.UTF8.GetBytes(passphrase);
        try
        {
            using var argon = new Argon2id(bytes) { Salt = salt, MemorySize = p.MemoryKiB, Iterations = p.Iterations, DegreeOfParallelism = p.Parallelism };
            return argon.GetBytes(Primitives.KeySize);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static byte[] Aad(string name, byte[] publicKey) =>
        Primitives.Concat("ALGS-publication-v1"u8.ToArray(), Encoding.UTF8.GetBytes(name), publicKey);
}

/// <summary>
/// Côté agent : vérifie la dernière version publiée (signature de la clé épinglée, numéro jamais inférieur à la version
/// installée), la copie sur le poste en vérifiant chaque empreinte, puis l'installe à côté de l'agent.
/// </summary>
public static class Updater
{
    /// <summary>Dernière version publiée, si elle est valide et plus récente que <paramref name="installed"/> ; null sinon.</summary>
    public static UpdateManifest? Check(string updatesDir, byte[] pinnedPublisherKey, Version installed, Action<string>? log = null) =>
        Check(updatesDir, k => k.AsSpan().SequenceEqual(pinnedPublisherKey), installed, log);

    /// <summary>
    /// Idem, avec plusieurs signataires admis : la clé de publication épinglée, ou la clé d'un responsable de la liste des
    /// services épinglée (version publiée sur GitHub puis validée par ce responsable).
    /// </summary>
    /// <param name="requirePublisher">
    /// Clé de publication intégrée à l'agent : une version signée par quelqu'un d'autre (installateur) n'est admise que si
    /// le manifeste de l'éditeur pour les mêmes fichiers est déposé à côté (<see cref="ReleaseRelay.PublisherManifestFile"/>).
    /// </param>
    public static UpdateManifest? Check(string updatesDir, Func<byte[], bool> trusted, Version installed, Action<string>? log = null,
        byte[]? requirePublisher = null)
    {
        var latest = Path.Combine(updatesDir, Publisher.LatestFile);
        if (!File.Exists(latest)) return null;
        var manifest = UpdateManifest.FromJson(File.ReadAllBytes(latest));
        var problem = Problem(manifest, trusted);
        if (problem is not null) { log?.Invoke("Mise à jour refusée : " + problem); return null; }
        if (manifest.ParsedVersion <= installed) return null; // jamais de retour en arrière
        // Le manifeste du dossier de la version doit être identique à derniere.json.
        var own = Path.Combine(updatesDir, manifest.Version, Publisher.ManifestFile);
        if (!File.Exists(own) || !File.ReadAllBytes(own).AsSpan().SequenceEqual(File.ReadAllBytes(latest)))
        { log?.Invoke("Mise à jour refusée : manifeste incohérent."); return null; }
        if (requirePublisher is not null && !manifest.PublisherKey.AsSpan().SequenceEqual(requirePublisher))
        {
            var editor = Path.Combine(updatesDir, manifest.Version, ReleaseRelay.PublisherManifestFile);
            UpdateManifest? signed = null;
            try { if (File.Exists(editor)) signed = UpdateManifest.FromJson(File.ReadAllBytes(editor)); }
            catch (System.Text.Json.JsonException) { }
            if (signed is null || Problem(signed, requirePublisher) is not null || !SameContent(manifest, signed))
            { log?.Invoke("Mise à jour refusée : version non signée par l'éditeur (manifeste de l'éditeur absent ou invalide)."); return null; }
        }
        return manifest;
    }

    /// <summary>Même produit, même numéro et mêmes fichiers (noms, tailles, empreintes) : seules les signatures et les notes diffèrent.</summary>
    public static bool SameContent(UpdateManifest a, UpdateManifest b) =>
        a.Product == b.Product && a.Format == b.Format && a.ParsedVersion == b.ParsedVersion && a.Files.Count == b.Files.Count
        && a.Files.All(f => b.Files.Any(g => string.Equals(f.Name, g.Name, StringComparison.OrdinalIgnoreCase) && f.Size == g.Size && f.Sha256.AsSpan().SequenceEqual(g.Sha256)));

    public static string? Problem(UpdateManifest m, byte[] pinnedPublisherKey) => Problem(m, k => k.AsSpan().SequenceEqual(pinnedPublisherKey));

    public static string? Problem(UpdateManifest m, Func<byte[], bool> trusted)
    {
        if (ContentProblem(m) is { } p) return p;
        if (m.PublisherKey is not { Length: > 0 } || !trusted(m.PublisherKey)) return T("signataire inconnu (ni l'éditeur, ni un installateur des réglages du parc épinglés)", "unknown signer (neither the publisher nor an installer of the pinned fleet settings)");
        if (m.Signature is null || !SigningPublicKey.Verify(m.PublisherKey, m.SignedBytes(), m.Signature)) return T("signature invalide", "invalid signature");
        return null;
    }

    /// <summary>Contenu d'un manifeste (sans la signature) : produit, format, numéro et noms de fichiers.</summary>
    public static string? ContentProblem(UpdateManifest m)
    {
        if (m.Format != Publisher.CurrentFormat || m.Product != Publisher.Product) return T("format ou produit inconnu", "unknown format or product");
        if (!System.Version.TryParse(m.Version, out _)) return T("numéro de version invalide", "invalid version number");
        try { foreach (var f in m.Files) CheckName(f.Name); } catch (InvalidDataException ex) { return ex.Message; }
        if (m.Files.Count == 0 || m.Files.Select(f => f.Name.ToUpperInvariant()).Distinct().Count() != m.Files.Count) return T("liste de fichiers invalide", "invalid file list");
        return null;
    }

    /// <summary>Copie les fichiers de la version sur le poste et vérifie leurs empreintes ; renvoie le dossier local.</summary>
    public static string Stage(string updatesDir, UpdateManifest manifest, string stagingRoot)
    {
        var staging = ReleaseRelay.FreshDirectory(stagingRoot, manifest.Version);
        foreach (var f in manifest.Files)
        {
            var dest = Path.Combine(staging, f.Name);
            BusyFile.Retry(() => File.Copy(Path.Combine(updatesDir, manifest.Version, f.Name), dest, overwrite: true));
            if (new FileInfo(dest).Length != f.Size || !BusyFile.Retry(() => Publisher.Hash(dest)).AsSpan().SequenceEqual(f.Sha256))
            {
                try { Directory.Delete(staging, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                throw new InvalidDataException(T($"Mise à jour refusée : {f.Name} ne correspond pas au manifeste signé.", $"Update refused: {f.Name} does not match the signed manifest."));
            }
        }
        return staging;
    }

    /// <summary>
    /// Installe les fichiers vérifiés dans le dossier de l'agent. Un exécutable en cours d'utilisation ne peut pas être
    /// remplacé mais peut être renommé : l'ancien devient « .ancien » et sera effacé à la mise à jour suivante.
    /// </summary>
    public static void Install(string stagedDir, UpdateManifest manifest, string installDir)
    {
        foreach (var f in manifest.Files)
        {
            var dest = Path.Combine(installDir, f.Name);
            var old = dest + ".ancien";
            if (File.Exists(old)) BusyFile.Retry(() => File.Delete(old));
            if (File.Exists(dest)) BusyFile.Retry(() => File.Move(dest, old));
            BusyFile.Retry(() => File.Copy(Path.Combine(stagedDir, f.Name), dest));
        }
    }

    internal static void CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name.IndexOfAny(['/', '\\', ':']) >= 0 || name is "." or ".."
            || name.Equals(Publisher.ManifestFile, StringComparison.OrdinalIgnoreCase)
            || name.Equals(ReleaseRelay.PublisherManifestFile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(T($"Nom de fichier interdit dans une mise à jour : {name}", $"File name not allowed in an update: {name}"));
    }
}
