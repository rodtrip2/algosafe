using System.Text.Json;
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
/// </summary>
public static class ReleaseRelay
{
    public static readonly Uri LatestRelease = new("https://api.github.com/repos/rodtrip2/algosafe/releases/latest");

    /// <summary>Lit la réponse JSON de l'API GitHub « releases/latest ».</summary>
    public static PublishedRelease Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var assets = new Dictionary<string, Uri>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("assets", out var list))
            foreach (var a in list.EnumerateArray())
                if (a.TryGetProperty("name", out var n) && a.TryGetProperty("browser_download_url", out var u)
                    && Uri.TryCreate(u.GetString(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
                    assets[n.GetString()!] = uri;
        return new PublishedRelease(root.GetProperty("tag_name").GetString() ?? "", root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "", assets);
    }

    /// <summary>
    /// Manifeste de la version publiée s'il est cohérent (produit, numéro identique à l'étiquette, noms de fichiers) et plus
    /// récent que <paramref name="installed"/> ; null sinon (pas de manifeste joint, version déjà installée).
    /// </summary>
    public static async Task<UpdateManifest?> CheckAsync(PublishedRelease release, Version installed, Func<Uri, Task<byte[]>> download)
    {
        if (!release.Tag.StartsWith('v') || !release.Assets.TryGetValue(Publisher.ManifestFile, out var url)) return null;
        var manifest = UpdateManifest.FromJson(await download(url));
        if (Updater.ContentProblem(manifest) is { } problem) throw new InvalidDataException(T($"Version {release.Tag} refusée : {problem}.", $"Version {release.Tag} refused: {problem}."));
        if (manifest.ParsedVersion != Version.Parse(release.Tag[1..])) throw new InvalidDataException(T($"Version {release.Tag} refusée : le manifeste annonce {manifest.Version}.", $"Version {release.Tag} refused: the manifest announces {manifest.Version}."));
        return manifest.ParsedVersion > installed ? manifest : null;
    }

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
    public static async Task<string> DownloadAsync(PublishedRelease release, UpdateManifest manifest, string stagingRoot,
        Func<Uri, Task<byte[]>> download)
    {
        var staging = Path.Combine(stagingRoot, manifest.Version + ".github");
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);
        foreach (var f in manifest.Files)
        {
            if (!release.Assets.TryGetValue(f.Name, out var url)) throw new InvalidDataException(T($"{f.Name} n'est pas joint à la version {release.Tag}.", $"{f.Name} is not attached to version {release.Tag}."));
            var dest = Path.Combine(staging, f.Name);
            await File.WriteAllBytesAsync(dest, await download(url));
            if (new FileInfo(dest).Length != f.Size || !Publisher.Hash(dest).AsSpan().SequenceEqual(f.Sha256))
            {
                Directory.Delete(staging, recursive: true);
                throw new InvalidDataException(T($"{f.Name} téléchargé ne correspond pas au manifeste signé : version refusée.", $"Downloaded {f.Name} does not match the signed manifest: version refused."));
            }
        }
        return staging;
    }

    /// <summary>
    /// Dépose une version validée (manifeste signé par un responsable) dans le dossier des mises à jour du partage,
    /// même arborescence que « algosafe publier ».
    /// </summary>
    public static void Deploy(string stagedDir, UpdateManifest manifest, Func<byte[], bool> trusted, string updatesDir)
    {
        if (Updater.Problem(manifest, trusted) is { } problem) throw new InvalidDataException(T("Version refusée : ", "Version refused: ") + problem);
        if (Publisher.TryReadLatest(updatesDir) is { } latest && latest.ParsedVersion >= manifest.ParsedVersion)
            throw new InvalidOperationException(T($"La version {latest.Version} est déjà déployée sur ce partage.", $"Version {latest.Version} is already deployed on this share."));
        var target = Path.Combine(updatesDir, manifest.Version);
        var staging = target + ".envoi";
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);
        foreach (var f in manifest.Files)
        {
            var dest = Path.Combine(staging, f.Name);
            File.Copy(Path.Combine(stagedDir, f.Name), dest);
            if (!Publisher.Hash(dest).AsSpan().SequenceEqual(f.Sha256)) throw new InvalidDataException(T($"{f.Name} altéré pendant la copie.", $"{f.Name} altered during the copy."));
        }
        File.WriteAllBytes(Path.Combine(staging, Publisher.ManifestFile), manifest.ToJson());
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        Directory.Move(staging, target);
        var tmp = Path.Combine(updatesDir, Publisher.LatestFile + ".tmp");
        File.WriteAllBytes(tmp, manifest.ToJson());
        File.Move(tmp, Path.Combine(updatesDir, Publisher.LatestFile), overwrite: true);
    }
}
