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
/// mises à jour du partage. Les agents n'installent qu'une version signée par un installateur ou un responsable de la liste
/// des services épinglée. Sans liste des services, chaque personne valide pour son seul poste.
/// <para>
/// Signature de l'éditeur (audit du 30/11, E3) : un compte GitHub volé ou une action de la CI compromise pourrait publier
/// une version piégée avec un manifeste cohérent. Dès que les clés de sécurité de l'éditeur sont épinglées dans l'agent
/// (<see cref="EditorKeys"/>), la version doit porter <see cref="EditorSignature.FileName"/> : l'éditeur signe le
/// manifeste de la CI avec sa YubiKey sur la page de signature, depuis son téléphone ou n'importe quel ordinateur.
/// L'installateur ajoute sa signature et dépose sur le partage le manifeste de la CI et la signature de l'éditeur, pour
/// que chaque agent vérifie les deux.
/// </para>
/// </summary>
public static class ReleaseRelay
{
    public static readonly Uri LatestRelease = new("https://api.github.com/repos/rodtrip2/algosafe/releases/latest");

    /// <summary>Adresse de l'API GitHub pour une version donnée (étiquette vX.Y.Z).</summary>
    public static Uri ReleaseByTag(string tag) => new($"https://api.github.com/repos/rodtrip2/algosafe/releases/tags/{Uri.EscapeDataString(tag)}");

    /// <summary>
    /// Version publiée mais pas encore signée par l'éditeur : la CI joint le manifeste, l'éditeur le signe ensuite avec sa
    /// clé de sécurité. Ce n'est pas une erreur : la version sera proposée une fois signée.
    /// </summary>
    public sealed class AwaitingEditorSignatureException(string tag) : IOException(T(
        $"la version {tag} est publiée mais pas encore signée par l'éditeur : elle sera proposée dès qu'elle le sera.",
        $"version {tag} is published but not signed by the publisher yet: it will be offered as soon as it is."))
    {
        public string Tag { get; } = tag;
    }

    /// <summary>Manifeste de la CI (octets exacts) et signature de l'éditeur joints à la version, sans les vérifier.</summary>
    public static async Task<EditorProof> DownloadEditorProof(PublishedRelease release, Func<Uri, Task<byte[]>> download)
    {
        if (!release.Assets.TryGetValue(Publisher.ManifestFile, out var manifestUrl))
            throw new InvalidDataException(T($"Pas de {Publisher.ManifestFile} joint à la version {release.Tag}.", $"No {Publisher.ManifestFile} attached to version {release.Tag}."));
        if (!release.Assets.TryGetValue(EditorSignature.FileName, out var sigUrl)) throw new AwaitingEditorSignatureException(release.Tag);
        return new EditorProof(await download(manifestUrl), await download(sigUrl));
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
        var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        return new PublishedRelease(root.GetProperty("tag_name").GetString() ?? "", ReadableNotes(notes), assets);
    }

    /// <summary>
    /// Notes d'une version telles qu'une personne doit les lire : sans les commentaires HTML (dont la copie du manifeste
    /// que la CI y place pour la page de signature, <c>&lt;!-- algosafe-manifeste: … --&gt;</c>), invisibles sur GitHub.
    /// </summary>
    public static string ReadableNotes(string notes)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(notes.Replace("\r\n", "\n"), "<!--.*?(-->|$)", "",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        return System.Text.RegularExpressions.Regex.Replace(text, "\n{3,}", "\n\n").Trim();
    }

    /// <summary>
    /// Manifeste de la version publiée s'il est cohérent (produit, numéro identique à l'étiquette, noms de fichiers) et plus
    /// récent que <paramref name="installed"/> ; null sinon (pas de manifeste joint, version déjà installée).
    /// </summary>
    /// <param name="editor">
    /// Clés de sécurité de l'éditeur épinglées dans l'agent : si elles existent, la version doit porter la signature de
    /// l'éditeur (<see cref="AwaitingEditorSignatureException"/> tant qu'elle ne la porte pas).
    /// </param>
    public static async Task<UpdateManifest?> CheckAsync(PublishedRelease release, Version installed, Func<Uri, Task<byte[]>> download,
        EditorKeys? editor = null)
    {
        if (!release.Tag.StartsWith('v') || !release.Assets.TryGetValue(Publisher.ManifestFile, out var url)) return null;
        var raw = await download(url);
        var manifest = UpdateManifest.FromJson(raw);
        if (Updater.ContentProblem(manifest) is { } problem) throw new InvalidDataException(T($"Version {release.Tag} refusée : {problem}.", $"Version {release.Tag} refused: {problem}."));
        if (manifest.ParsedVersion != Version.Parse(release.Tag[1..])) throw new InvalidDataException(T($"Version {release.Tag} refusée : le manifeste annonce {manifest.Version}.", $"Version {release.Tag} refused: the manifest announces {manifest.Version}."));
        if (manifest.ParsedVersion <= installed) return null;
        if (editor is not null)
        {
            if (!release.Assets.TryGetValue(EditorSignature.FileName, out var sigUrl)) throw new AwaitingEditorSignatureException(release.Tag);
            if (new EditorProof(raw, await download(sigUrl)).Problem(editor, manifest) is { } unsigned)
                throw new InvalidDataException(T($"Version {release.Tag} refusée : {unsigned}.", $"Version {release.Tag} refused: {unsigned}."));
        }
        return manifest;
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
            Notes = ((manifest.Notes ?? "") is { Length: > 2000 } n ? n[..2000] : manifest.Notes) + $"\n\nValidée le {DateTimeOffset.Now:dd/MM/yyyy} par {validatedBy}.",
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
    /// <param name="editor">Clés de l'éditeur épinglées : la preuve de l'éditeur est alors exigée.</param>
    /// <param name="proof">Manifeste de la CI et signature de l'éditeur, déposés à côté pour que chaque agent les vérifie.</param>
    /// <returns>Les anciennes versions effacées du partage (<see cref="Publisher.Prune"/>).</returns>
    public static IReadOnlyList<string> Deploy(string stagedDir, UpdateManifest manifest, Func<byte[], bool> trusted, string updatesDir,
        EditorKeys? editor = null, EditorProof? proof = null)
    {
        if (Updater.Problem(manifest, trusted) is { } problem) throw new InvalidDataException(T("Version refusée : ", "Version refused: ") + problem);
        if (editor is not null && proof is null) throw new InvalidDataException(T("Version refusée : version non signée par l'éditeur.", "Version refused: version not signed by the publisher."));
        if (editor is not null && proof!.Problem(editor, manifest) is { } unsigned) throw new InvalidDataException(T("Version refusée : ", "Version refused: ") + unsigned);
        // Un « derniere.json » illisible ou signé par un inconnu n'est suivi par aucun agent : il ne doit pas bloquer les dépôts.
        UpdateManifest? latest = null;
        try { latest = Publisher.TryReadLatest(updatesDir); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) { }
        if (latest is not null && Updater.Problem(latest, trusted) is null && latest.ParsedVersion >= manifest.ParsedVersion)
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
        if (proof is not null)
        {
            File.WriteAllBytes(Path.Combine(staging, EditorSignature.CiManifestFile), proof.RawManifest);
            File.WriteAllBytes(Path.Combine(staging, EditorSignature.FileName), proof.SignatureJson);
        }
        if (Directory.Exists(target)) BusyFile.Retry(() => Directory.Delete(target, recursive: true));
        BusyFile.Retry(() => Directory.Move(staging, target));
        var tmp = Path.Combine(updatesDir, Publisher.LatestFile + ".tmp");
        File.WriteAllBytes(tmp, manifest.ToJson());
        File.Move(tmp, Path.Combine(updatesDir, Publisher.LatestFile), overwrite: true);
        return Publisher.Prune(updatesDir);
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
