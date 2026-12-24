using System.Security.Cryptography;
using System.Text.Json;
using Algosafe.Core.Crypto;
using Algosafe.Core.Files;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Updates;

public sealed record UpdateFile(string Name, long Size, byte[] Sha256);

/// <summary>
/// Manifeste d'une version publiée : fichiers et empreintes. Produit par la CI sans signature, puis signé par
/// l'installateur qui la valide (sa clé de signature). La signature de l'éditeur est à part (<see cref="EditorSignature"/>).
/// </summary>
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
/// Dépôt d'une version dans un dossier des mises à jour, signée par une clé de signature donnée (essais). Arborescence :
/// <c>&lt;version&gt;\fichiers + manifeste.json</c> et <c>derniere.json</c>, comme <see cref="ReleaseRelay.Deploy"/>.
/// </summary>
public static class Publisher
{
    public const int CurrentFormat = 1;
    public const string Product = "algosafe";
    public const string LatestFile = "derniere.json";
    public const string ManifestFile = "manifeste.json";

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
        Prune(updatesDir);
        return manifest;
    }

    /// <summary>Versions gardées dans le dossier des mises à jour : la dernière et la précédente.</summary>
    public const int KeptVersions = 2;

    /// <summary>
    /// Efface les anciennes versions du dossier des mises à jour : garde celle de <c>derniere.json</c> et la précédente
    /// (un agent qui avait lu l'ancien <c>derniere.json</c> juste avant le dépôt peut finir sa copie). Appelé par celui qui
    /// vient de déposer une version, donc qui a le droit d'écrire là ; les agents des postes ne suppriment rien sur le partage.
    /// Seuls les dossiers nommés par un numéro de version plus petit que la dernière sont touchés (et leurs restes
    /// « .envoi »). Rien ne change pour les agents : ils ne lisent que <c>derniere.json</c> et le dossier de cette version,
    /// et leur anti-retour arrière tient à la version notée sur le poste, pas aux anciens dossiers.
    /// Un dossier encore ouvert ailleurs est laissé pour le prochain dépôt.
    /// </summary>
    /// <returns>Les versions effacées.</returns>
    public static IReadOnlyList<string> Prune(string updatesDir, int keep = KeptVersions)
    {
        var removed = new List<string>();
        if (keep < 1 || TryReadLatest(updatesDir) is not { } latest || !System.Version.TryParse(latest.Version, out var newest)) return removed;
        var older = new List<(System.Version V, string Dir)>();
        var leftovers = new List<(System.Version V, string Dir)>();
        foreach (var dir in Directory.EnumerateDirectories(updatesDir))
        {
            var name = Path.GetFileName(dir);
            var staging = name.EndsWith(".envoi", StringComparison.OrdinalIgnoreCase);
            if (staging) name = name[..^".envoi".Length];
            if (!System.Version.TryParse(name, out var v) || v >= newest) continue;
            (staging ? leftovers : older).Add((v, dir));
        }
        var kept = older.OrderByDescending(o => o.V).Take(keep - 1).Select(o => o.V).ToHashSet();
        foreach (var (v, dir) in older.Where(o => !kept.Contains(o.V)).Concat(leftovers))
        {
            try
            {
                Directory.Delete(dir, recursive: true);
                if (!removed.Contains(v.ToString())) removed.Add(v.ToString());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return removed;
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
    /// Idem, avec plusieurs signataires admis : les installateurs des réglages du parc épinglés, qui valident les versions
    /// publiées sur GitHub.
    /// </summary>
    /// <param name="editor">
    /// Clés de sécurité de l'éditeur épinglées dans l'agent : la version validée par l'installateur n'est admise que si le
    /// manifeste de la CI et sa signature par l'éditeur, pour les mêmes fichiers, sont déposés à côté
    /// (<see cref="EditorSignature.CiManifestFile"/>, <see cref="EditorSignature.FileName"/>).
    /// </param>
    public static UpdateManifest? Check(string updatesDir, Func<byte[], bool> trusted, Version installed, Action<string>? log = null,
        EditorKeys? editor = null)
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
        if (editor is not null)
        {
            var dir = Path.Combine(updatesDir, manifest.Version);
            string? problem2;
            try
            {
                var raw = Path.Combine(dir, EditorSignature.CiManifestFile);
                var sig = Path.Combine(dir, EditorSignature.FileName);
                problem2 = !File.Exists(raw) || !File.Exists(sig)
                    ? T("version non signée par l'éditeur (signature absente)", "version not signed by the publisher (signature missing)")
                    : new EditorProof(File.ReadAllBytes(raw), File.ReadAllBytes(sig)).Problem(editor, manifest);
            }
            catch (System.Text.Json.JsonException) { problem2 = T("manifeste de la CI illisible", "unreadable CI manifest"); }
            if (problem2 is not null) { log?.Invoke("Mise à jour refusée : " + problem2 + "."); return null; }
        }
        return manifest;
    }

    /// <summary>Même produit, même numéro et mêmes fichiers (noms, tailles, empreintes) : seules les signatures et les notes diffèrent.</summary>
    public static bool SameContent(UpdateManifest a, UpdateManifest b) =>
        ContentProblem(a) is null && ContentProblem(b) is null
        && a.Product == b.Product && a.Format == b.Format && a.ParsedVersion == b.ParsedVersion && a.Files.Count == b.Files.Count
        && a.Files.All(f => b.Files.Any(g => string.Equals(f.Name, g.Name, StringComparison.OrdinalIgnoreCase) && f.Size == g.Size && f.Sha256.AsSpan().SequenceEqual(g.Sha256)));

    public static string? Problem(UpdateManifest m, byte[] pinnedPublisherKey) => Problem(m, k => k.AsSpan().SequenceEqual(pinnedPublisherKey));

    public static string? Problem(UpdateManifest m, Func<byte[], bool> trusted)
    {
        if (ContentProblem(m) is { } p) return p;
        if (m.PublisherKey is not { Length: > 0 } || !trusted(m.PublisherKey)) return T("signataire inconnu (pas un installateur des réglages du parc épinglés)", "unknown signer (not an installer of the pinned fleet settings)");
        if (m.Signature is null || !SigningPublicKey.Verify(m.PublisherKey, m.SignedBytes(), m.Signature)) return T("signature invalide", "invalid signature");
        return null;
    }

    /// <summary>Contenu d'un manifeste (sans la signature) : produit, format, numéro et noms de fichiers.</summary>
    public static string? ContentProblem(UpdateManifest m)
    {
        if (m.Format != Publisher.CurrentFormat || m.Product != Publisher.Product) return T("format ou produit inconnu", "unknown format or product");
        if (!System.Version.TryParse(m.Version, out _)) return T("numéro de version invalide", "invalid version number");
        // Le fichier vient du partage ou d'Internet : rien ne garantit que ses champs soient là.
        if (m.Files is null || m.Files.Any(f => f is not { Name: not null, Sha256.Length: 32, Size: >= 0 })) return T("liste de fichiers invalide", "invalid file list");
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
    /// remplacé mais peut être renommé : l'ancien devient « .ancien », effacé au redémarrage (<see cref="ClearReplaced"/>).
    /// Tout est d'abord copié à côté (« .nouveau ») : disque plein ou copie refusée ne laissent jamais le poste sans agent, et
    /// un échange qui échoue en route remet les anciens fichiers.
    /// </summary>
    public static void Install(string stagedDir, UpdateManifest manifest, string installDir)
    {
        var swapped = new List<(string Dest, string? Old)>();
        try
        {
            foreach (var f in manifest.Files)
            {
                var incoming = Path.Combine(installDir, f.Name) + IncomingSuffix;
                BusyFile.Retry(() => Text.ProgressCopy.CopyFile(Path.Combine(stagedDir, f.Name), incoming, null));
                if (!BusyFile.Retry(() => Publisher.Hash(incoming)).AsSpan().SequenceEqual(f.Sha256))
                    throw new IOException(T($"{f.Name} altéré pendant la copie.", $"{f.Name} altered during the copy."));
            }
            foreach (var f in manifest.Files)
            {
                var dest = Path.Combine(installDir, f.Name);
                var old = dest + ReplacedSuffix;
                bool replaced = File.Exists(dest);
                if (replaced)
                {
                    if (File.Exists(old)) BusyFile.Retry(() => File.Delete(old));
                    BusyFile.Retry(() => File.Move(dest, old));
                }
                swapped.Add((dest, replaced ? old : null));
                BusyFile.Retry(() => File.Move(dest + IncomingSuffix, dest));
            }
        }
        catch
        {
            foreach (var (dest, old) in Enumerable.Reverse(swapped))
            {
                try
                {
                    if (old is not null) BusyFile.Retry(() => File.Move(old, dest, overwrite: true));
                    else File.Delete(dest);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            foreach (var f in manifest.Files)
            {
                try { File.Delete(Path.Combine(installDir, f.Name) + IncomingSuffix); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            throw;
        }
    }

    /// <summary>Suffixe des fichiers d'une mise à jour copiés à côté de l'agent, avant l'échange.</summary>
    private const string IncomingSuffix = ".nouveau";

    /// <summary>Suffixe des exécutables remplacés par <see cref="Install"/> (tenus par l'agent en cours au moment de la mise à jour).</summary>
    public const string ReplacedSuffix = ".ancien";

    /// <summary>
    /// Efface les copies locales des versions téléchargées qui ne servent plus (0.40.0) : celles dont le numéro est inférieur
    /// ou égal à la version installée, et les restes illisibles (téléchargement interrompu, dossier « -xxxxxxxx » créé quand
    /// l'ancien était tenu par l'antivirus). Une version plus récente que celle installée est gardée : un téléchargement
    /// peut être en cours, ou attendre une installation manuelle. Un élément encore tenu est laissé pour la prochaine fois.
    /// </summary>
    /// <param name="patient">Réessaie pendant que l'antivirus tient encore un exécutable tout juste écrit.</param>
    /// <returns>Les noms effacés.</returns>
    public static IReadOnlyList<string> ClearStaging(string stagingRoot, Version installed, bool patient = false, Action<string>? failed = null)
    {
        var removed = new List<string>();
        if (!Directory.Exists(stagingRoot)) return removed;
        var current = Normalized(installed);
        foreach (var entry in Directory.EnumerateFileSystemEntries(stagingRoot))
        {
            var name = Path.GetFileName(entry);
            if (StagedVersion(name) is { } v && Normalized(v) > current) continue;
            try
            {
                void Delete() { if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true); else File.Delete(entry); }
                if (patient) BusyFile.Retry(Delete); else Delete();
                removed.Add(name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed?.Invoke($"{name} : {ex.Message}"); }
        }
        return removed;
    }

    /// <summary>
    /// Efface les exécutables remplacés (« .ancien ») laissés par <see cref="Install"/> à côté de l'agent (0.40.0) : au
    /// redémarrage, l'ancien agent est arrêté et plus rien ne les tient. Avant, ils restaient jusqu'à la mise à jour suivante.
    /// </summary>
    public static IReadOnlyList<string> ClearReplaced(string installDir, bool patient = false, Action<string>? failed = null)
    {
        var removed = new List<string>();
        if (!Directory.Exists(installDir)) return removed;
        foreach (var file in Directory.EnumerateFiles(installDir, "*" + ReplacedSuffix))
        {
            try
            {
                if (patient) BusyFile.Retry(() => File.Delete(file)); else File.Delete(file);
                removed.Add(Path.GetFileName(file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed?.Invoke($"{Path.GetFileName(file)} : {ex.Message}"); }
        }
        return removed;
    }

    /// <summary>Numéro de version d'un dossier de copie locale (« 0.39.0 », « 0.39.0.github », « 0.39.0-1a2b3c4d ») ; null si illisible.</summary>
    internal static Version? StagedVersion(string name)
    {
        var dash = name.IndexOf('-');
        if (dash >= 0) name = name[..dash];
        if (name.EndsWith(".github", StringComparison.OrdinalIgnoreCase)) name = name[..^".github".Length];
        return System.Version.TryParse(name, out var v) ? v : null;
    }

    /// <summary>« 0.39.0 » et « 0.39.0.0 » (version de l'exécutable) comparés comme égaux.</summary>
    private static Version Normalized(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    internal static void CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name.IndexOfAny(['/', '\\', ':']) >= 0 || name is "." or ".."
            || name.Equals(Publisher.ManifestFile, StringComparison.OrdinalIgnoreCase)
            || name.Equals(EditorSignature.CiManifestFile, StringComparison.OrdinalIgnoreCase)
            || name.Equals(EditorSignature.FileName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(T($"Nom de fichier interdit dans une mise à jour : {name}", $"File name not allowed in an update: {name}"));
    }
}
