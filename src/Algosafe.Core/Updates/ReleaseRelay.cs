using System.Text.Json;
using Algosafe.Core.Files;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Updates;

/// <summary>Version publiée sur la page GitHub : numéro, notes et fichiers joints (nom → adresse de téléchargement).</summary>
public sealed record PublishedRelease(string Tag, string Notes, IReadOnlyDictionary<string, Uri> Assets);

/// <summary>
/// Relais des versions publiées sur GitHub vers les agents (choix de Roddy, 29/11 : validation par les responsables,
/// sans signature de l'éditeur). La CI joint à chaque version un manifeste non signé (manifeste.json : tailles et
/// empreintes des fichiers). L'agent d'un responsable l'annonce ; si le responsable valide, son agent télécharge les
/// fichiers, vérifie chaque empreinte, signe le manifeste avec la clé du responsable et le dépose dans le dossier des
/// mises à jour du partage. Les agents n'installent qu'une version signée par l'éditeur ou par un responsable de la liste
/// des services épinglée. Sans liste des services, chaque personne valide pour son seul poste.
/// <para>
/// Double signature (audit du 30/11, E3) : un compte GitHub volé ou une action de la CI compromise pourrait publier une
/// version piégée avec un manifeste cohérent, que l'installateur validerait sans pouvoir la vérifier. Dès que la clé de
/// publication de l'éditeur est intégrée à l'agent, le manifeste joint à la version doit être signé par elle
/// (<see cref="SignPublished"/>, sur le poste de l'éditeur) ; l'installateur ajoute sa signature, et le manifeste de
/// l'éditeur est déposé à côté (<see cref="PublisherManifestFile"/>) pour que chaque agent vérifie les deux.
/// </para>
/// </summary>
public static class ReleaseRelay
{
    public static readonly Uri LatestRelease = new("https://api.github.com/repos/rodtrip2/algosafe/releases/latest");

    /// <summary>Adresse de l'API GitHub pour une version donnée (étiquette vX.Y.Z).</summary>
    public static Uri ReleaseByTag(string tag) => new($"https://api.github.com/repos/rodtrip2/algosafe/releases/tags/{Uri.EscapeDataString(tag)}");

    /// <summary>
    /// Sur le poste de l'éditeur : télécharge dans <paramref name="dir"/> le manifeste de la CI et les fichiers qu'il
    /// liste, joints à la version <paramref name="release"/>, pour <see cref="SignPublished"/>.
    /// </summary>
    public static async Task DownloadForSigning(PublishedRelease release, string dir, Func<Uri, Task<byte[]>> download)
    {
        if (!release.Assets.TryGetValue(Publisher.ManifestFile, out var url))
            throw new InvalidDataException(T($"Pas de {Publisher.ManifestFile} joint à la version {release.Tag} (la CI n'a peut-être pas fini).", $"No {Publisher.ManifestFile} attached to version {release.Tag} (the CI may not have finished)."));
        Directory.CreateDirectory(dir);
        var manifestBytes = await download(url);
        var manifest = UpdateManifest.FromJson(manifestBytes);
        if (Updater.ContentProblem(manifest) is { } problem) throw new InvalidDataException(T("Manifeste refusé : ", "Manifest refused: ") + problem);
        if (!release.Tag.StartsWith('v') || manifest.ParsedVersion != System.Version.Parse(release.Tag[1..]))
            throw new InvalidDataException(T($"Le manifeste annonce {manifest.Version}, pas {release.Tag}.", $"The manifest announces {manifest.Version}, not {release.Tag}."));
        await File.WriteAllBytesAsync(Path.Combine(dir, Publisher.ManifestFile), manifestBytes);
        foreach (var f in manifest.Files)
        {
            if (!release.Assets.TryGetValue(f.Name, out var fileUrl)) throw new InvalidDataException(T($"{f.Name} n'est pas joint à la version {release.Tag}.", $"{f.Name} is not attached to version {release.Tag}."));
            await File.WriteAllBytesAsync(Path.Combine(dir, f.Name), await download(fileUrl));
        }
    }

    /// <summary>Manifeste signé par l'éditeur, déposé à côté du manifeste de l'installateur dans le dossier de la version.</summary>
    public const string PublisherManifestFile = "manifeste-editeur.json";

    /// <summary>
    /// Sur le poste de l'éditeur, avec sa clé de publication : vérifie les fichiers téléchargés de la version (dossier
    /// <paramref name="dir"/>, avec le manifeste.json de la CI) contre le manifeste, puis signe ce manifeste et le réécrit.
    /// Il remplace ensuite celui joint à la version sur GitHub.
    /// </summary>
    public static UpdateManifest SignPublished(string dir, SigningKey key)
    {
        var path = Path.Combine(dir, Publisher.ManifestFile);
        var manifest = UpdateManifest.FromJson(File.ReadAllBytes(path));
        if (Updater.ContentProblem(manifest) is { } problem) throw new InvalidDataException(T("Manifeste refusé : ", "Manifest refused: ") + problem);
        foreach (var f in manifest.Files)
        {
            var file = Path.Combine(dir, f.Name);
            if (!File.Exists(file)) throw new FileNotFoundException(T($"{f.Name} absent du dossier : téléchargez tous les fichiers de la version.", $"{f.Name} missing from the folder: download every file of the version."), file);
            if (new FileInfo(file).Length != f.Size || !Publisher.Hash(file).AsSpan().SequenceEqual(f.Sha256))
                throw new InvalidDataException(T($"{f.Name} ne correspond pas au manifeste : ne signez pas cette version.", $"{f.Name} does not match the manifest: do not sign this version."));
        }
        var signed = manifest with { PublisherKey = key.PublicKey, Signature = null, Timestamp = DateTimeOffset.UtcNow };
        signed = signed with { Signature = key.Sign(signed.SignedBytes()) };
        File.WriteAllBytes(path + ".tmp", signed.ToJson());
        File.Move(path + ".tmp", path, overwrite: true);
        return signed;
    }

    /// <summary>Lit la réponse JSON de l'API GitHub « releases/latest ».</summary>
    public static PublishedRelease Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var assets = new Dictionary<string, Uri>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("assets", out var list))
            foreach (var a in list.EnumerateArray())
            {
                // Fichier encore en cours d'envoi par la CI (état « starter ») : pas encore téléchargeable.
                if (a.TryGetProperty("state", out var st) && st.GetString() != "uploaded") continue;
                if (a.TryGetProperty("name", out var n) && a.TryGetProperty("browser_download_url", out var u)
                    && Uri.TryCreate(u.GetString(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
                    assets[n.GetString()!] = uri;
            }
        return new PublishedRelease(root.GetProperty("tag_name").GetString() ?? "", root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "", assets);
    }

    /// <summary>
    /// Manifeste de la version publiée s'il est cohérent (produit, numéro identique à l'étiquette, noms de fichiers) et plus
    /// récent que <paramref name="installed"/> ; null sinon (pas de manifeste joint, version déjà installée).
    /// </summary>
    /// <param name="publisherKey">Clé de publication intégrée à l'agent : si elle existe, le manifeste doit être signé par elle.</param>
    public static async Task<UpdateManifest?> CheckAsync(PublishedRelease release, Version installed, Func<Uri, Task<byte[]>> download,
        byte[]? publisherKey = null)
    {
        if (!release.Tag.StartsWith('v') || !release.Assets.TryGetValue(Publisher.ManifestFile, out var url)) return null;
        var manifest = UpdateManifest.FromJson(await download(url));
        if (Updater.ContentProblem(manifest) is { } problem) throw new InvalidDataException(T($"Version {release.Tag} refusée : {problem}.", $"Version {release.Tag} refused: {problem}."));
        if (publisherKey is not null && Updater.Problem(manifest, publisherKey) is { } unsigned)
            throw new InvalidDataException(T($"Version {release.Tag} refusée : manifeste non signé par l'éditeur ({unsigned}).", $"Version {release.Tag} refused: manifest not signed by the publisher ({unsigned})."));
        if (manifest.ParsedVersion != Version.Parse(release.Tag[1..])) throw new InvalidDataException(T($"Version {release.Tag} refusée : le manifeste annonce {manifest.Version}.", $"Version {release.Tag} refused: the manifest announces {manifest.Version}."));
        return manifest.ParsedVersion > installed ? manifest : null;
    }

    /// <summary>
    /// Fichiers listés par le manifeste mais pas encore joints à la version : la CI envoie les fichiers un par un, et une
    /// recherche faite pendant l'envoi ne doit pas proposer une version incomplète.
    /// </summary>
    public static IReadOnlyList<string> MissingFiles(PublishedRelease release, UpdateManifest manifest) =>
        manifest.Files.Where(f => !release.Assets.ContainsKey(f.Name)).Select(f => f.Name).ToList();

    /// <summary>Validation par un responsable : le manifeste vérifié est signé de sa clé (celle de la liste des services).</summary>
    public static UpdateManifest Endorse(UpdateManifest manifest, SigningKey responsible, string validatedBy)
    {
        if (Updater.ContentProblem(manifest) is { } problem) throw new InvalidDataException(T("Version refusée : ", "Version refused: ") + problem);
        var endorsed = manifest with
        {
            PublisherKey = responsible.PublicKey,
            Signature = null,
            Notes = (manifest.Notes.Length > 2000 ? manifest.Notes[..2000] : manifest.Notes) + $"\n\nValidée le {DateTimeOffset.Now:dd/MM/yyyy} par {validatedBy}.",
            Timestamp = DateTimeOffset.UtcNow,
        };
        return endorsed with { Signature = responsible.Sign(endorsed.SignedBytes()) };
    }

    /// <summary>Télécharge les fichiers de la version et vérifie chacun contre le manifeste signé ; renvoie le dossier local.</summary>
    public static Task<string> DownloadAsync(PublishedRelease release, UpdateManifest manifest, string stagingRoot,
        Func<Uri, Task<byte[]>> download) =>
        DownloadAsync(release, manifest, stagingRoot, (u, _) => download(u), null);

    /// <summary>
    /// Idem, avec l'avancement : <paramref name="download"/> signale les octets reçus du fichier en cours, et
    /// <paramref name="progress"/> reçoit le total reçu et le total attendu (somme des tailles du manifeste).
    /// </summary>
    public static async Task<string> DownloadAsync(PublishedRelease release, UpdateManifest manifest, string stagingRoot,
        Func<Uri, Action<long>, Task<byte[]>> download, Action<long, long>? progress)
    {
        long total = manifest.Files.Sum(f => f.Size), before = 0;
        progress?.Invoke(0, total);
        var staging = FreshDirectory(stagingRoot, manifest.Version + ".github");
        foreach (var f in manifest.Files)
        {
            if (!release.Assets.TryGetValue(f.Name, out var url)) throw new InvalidDataException(T($"{f.Name} n'est pas joint à la version {release.Tag}.", $"{f.Name} is not attached to version {release.Tag}."));
            var dest = Path.Combine(staging, f.Name);
            var start = before;
            var bytes = await download(url, received => progress?.Invoke(start + received, total));
            before += f.Size;
            progress?.Invoke(before, total);
            await BusyFile.RetryAsync(() => File.WriteAllBytesAsync(dest, bytes));
            // L'antivirus analyse l'exécutable qui vient d'être écrit : la relecture attend qu'il le relâche.
            if (new FileInfo(dest).Length != f.Size || !BusyFile.Retry(() => Publisher.Hash(dest)).AsSpan().SequenceEqual(f.Sha256))
            {
                TryDelete(staging);
                throw new InvalidDataException(T($"{f.Name} téléchargé ne correspond pas au manifeste signé : version refusée.", $"Downloaded {f.Name} does not match the signed manifest: version refused."));
            }
        }
        return staging;
    }

    /// <summary>
    /// Dépose une version validée (manifeste signé par un responsable) dans le dossier des mises à jour du partage,
    /// même arborescence que « algosafe publier ».
    /// </summary>
    /// <param name="publisherSigned">Manifeste de la version GitHub signé par l'éditeur, déposé à côté (<see cref="PublisherManifestFile"/>).</param>
    public static void Deploy(string stagedDir, UpdateManifest manifest, Func<byte[], bool> trusted, string updatesDir,
        UpdateManifest? publisherSigned = null)
    {
        if (Updater.Problem(manifest, trusted) is { } problem) throw new InvalidDataException(T("Version refusée : ", "Version refused: ") + problem);
        if (publisherSigned is not null && !Updater.SameContent(manifest, publisherSigned))
            throw new InvalidDataException(T("Version refusée : le manifeste de l'éditeur ne porte pas les mêmes fichiers.", "Version refused: the publisher's manifest does not list the same files."));
        if (Publisher.TryReadLatest(updatesDir) is { } latest && latest.ParsedVersion >= manifest.ParsedVersion)
            throw new InvalidOperationException(T($"La version {latest.Version} est déjà déployée sur ce partage.", $"Version {latest.Version} is already deployed on this share."));
        var target = Path.Combine(updatesDir, manifest.Version);
        var staging = target + ".envoi";
        if (Directory.Exists(staging)) BusyFile.Retry(() => Directory.Delete(staging, recursive: true));
        Directory.CreateDirectory(staging);
        foreach (var f in manifest.Files)
        {
            var dest = Path.Combine(staging, f.Name);
            BusyFile.Retry(() => File.Copy(Path.Combine(stagedDir, f.Name), dest, overwrite: true));
            if (!BusyFile.Retry(() => Publisher.Hash(dest)).AsSpan().SequenceEqual(f.Sha256)) throw new InvalidDataException(T($"{f.Name} altéré pendant la copie.", $"{f.Name} altered during the copy."));
        }
        File.WriteAllBytes(Path.Combine(staging, Publisher.ManifestFile), manifest.ToJson());
        if (publisherSigned is not null) File.WriteAllBytes(Path.Combine(staging, PublisherManifestFile), publisherSigned.ToJson());
        if (Directory.Exists(target)) BusyFile.Retry(() => Directory.Delete(target, recursive: true));
        BusyFile.Retry(() => Directory.Move(staging, target));
        var tmp = Path.Combine(updatesDir, Publisher.LatestFile + ".tmp");
        File.WriteAllBytes(tmp, manifest.ToJson());
        File.Move(tmp, Path.Combine(updatesDir, Publisher.LatestFile), overwrite: true);
    }

    /// <summary>
    /// Dossier vide <paramref name="name"/> sous <paramref name="root"/>. Si celui d'un essai précédent ne peut pas être
    /// effacé (fichier encore tenu par l'antivirus), un dossier voisin au nom unique est pris à la place.
    /// </summary>
    internal static string FreshDirectory(string root, string name)
    {
        var dir = Path.Combine(root, name);
        if (Directory.Exists(dir))
        {
            try { BusyFile.Retry(() => Directory.Delete(dir, recursive: true)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                dir = Path.Combine(root, $"{name}-{Guid.NewGuid():N}"[..(name.Length + 9)]);
            }
        }
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
