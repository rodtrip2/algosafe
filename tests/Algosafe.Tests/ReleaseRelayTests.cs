using System.Text;
using Algosafe.Core.Signing;
using Algosafe.Core.Updates;

namespace Algosafe.Tests;

public class ReleaseRelayTests
{
    // Manifeste tel que l'écrit l'étape « release » de la CI (jq), pour deux fichiers contenant "a\n" et "bb\n".
    private const string CiManifest = """
        {"format":1,"product":"algosafe","version":"0.3.0",
         "files":[{"name":"algosafe.exe","size":2,"sha256":"h0KPxSKAPTEGXnvOPPA/5HUJZjHl4Hu9eg/eYMTPJcc="},
                  {"name":"algosafe-agent.exe","size":3,"sha256":"qBwxrGJiC5IVoU/wBUTLB6VbdlWU86s7535wkjrifPE="}],
         "notes":"Algosafe 0.3.0","timestamp":"2026-11-29T09:33:07Z","publisherKey":"","signature":null}
        """;

    private static readonly Dictionary<string, byte[]> Server = new()
    {
        ["https://example.invalid/manifeste.json"] = Encoding.UTF8.GetBytes(CiManifest),
        ["https://example.invalid/algosafe.exe"] = "a\n"u8.ToArray(),
        ["https://example.invalid/algosafe-agent.exe"] = "bb\n"u8.ToArray(),
    };

    private static PublishedRelease Release(string tag = "v0.3.0") => ReleaseRelay.Parse($$"""
        {"tag_name":"{{tag}}","body":"Notes de version fictives","assets":[
          {"name":"manifeste.json","browser_download_url":"https://example.invalid/manifeste.json"},
          {"name":"algosafe.exe","browser_download_url":"https://example.invalid/algosafe.exe"},
          {"name":"algosafe-agent.exe","browser_download_url":"https://example.invalid/algosafe-agent.exe"},
          {"name":"piege.exe","browser_download_url":"http://example.invalid/piege.exe"}]}
        """);

    private static Task<byte[]> Download(Uri u) => Task.FromResult(Server[u.ToString()]);

    [Fact]
    public async Task ResponsibleValidatesAndAgentsInstallTheEndorsedVersion()
    {
        var release = Release();
        Assert.False(release.Assets.ContainsKey("piege.exe")); // adresse non https ignorée
        var manifest = await ReleaseRelay.CheckAsync(release, new Version(0, 2, 0), Download);
        Assert.NotNull(manifest);
        Assert.Null(await ReleaseRelay.CheckAsync(release, new Version(0, 3, 0), Download)); // déjà installée

        var staged = await ReleaseRelay.DownloadAsync(release, manifest!, TestData.TempDir(), Download);
        using var chef = SigningKey.Generate();
        using var stranger = SigningKey.Generate();
        var endorsed = ReleaseRelay.Endorse(manifest!, chef, "Responsable fictif");
        Func<byte[], bool> trusted = k => k.AsSpan().SequenceEqual(chef.PublicKey);

        var updates = TestData.TempDir();
        Assert.Throws<InvalidDataException>(() => ReleaseRelay.Deploy(staged, ReleaseRelay.Endorse(manifest!, stranger, "Inconnu"), trusted, updates));
        ReleaseRelay.Deploy(staged, endorsed, trusted, updates);
        Assert.Throws<InvalidOperationException>(() => ReleaseRelay.Deploy(staged, endorsed, trusted, updates)); // déjà déployée

        // Un agent du partage : version signée par un responsable admis, fichiers vérifiés puis installés.
        var m = Updater.Check(updates, trusted, new Version(0, 2, 0));
        Assert.NotNull(m);
        Assert.Contains("Responsable fictif", m!.Notes);
        Assert.Null(Updater.Check(updates, k => false, new Version(0, 2, 0))); // signataire inconnu de cet agent
        var install = TestData.TempDir();
        Updater.Install(Updater.Stage(updates, m, TestData.TempDir()), m, install);
        Assert.Equal("bb\n", File.ReadAllText(Path.Combine(install, "algosafe-agent.exe")));
    }

    [Fact]
    public async Task DownloadReportsProgressUpToTheManifestTotal()
    {
        var release = Release();
        var manifest = (await ReleaseRelay.CheckAsync(release, new Version(0, 2, 0), Download))!;
        var seen = new List<(long Done, long Total)>();
        var root = TestData.TempDir();
        Directory.CreateDirectory(Path.Combine(root, "0.3.0.github"));
        File.WriteAllText(Path.Combine(root, "0.3.0.github", "reste.txt"), "essai précédent");
        var staged = await ReleaseRelay.DownloadAsync(release, manifest, root,
            async (u, received) => { var b = await Download(u); received(b.Length); return b; },
            (done, total) => seen.Add((done, total)));
        Assert.Equal((0L, 5L), seen[0]);
        Assert.Equal((5L, 5L), seen[^1]);
        Assert.All(seen, p => Assert.InRange(p.Done, 0, 5));
        Assert.False(File.Exists(Path.Combine(staged, "reste.txt"))); // dossier d'un essai précédent vidé
        Assert.Equal("bb\n", File.ReadAllText(Path.Combine(staged, "algosafe-agent.exe")));
    }

    [Fact]
    public async Task ReleaseStillUploadingIsNotComplete()
    {
        // Pendant l'envoi par la CI : le manifeste est joint, l'agent est encore en cours d'envoi (état « starter »).
        var release = ReleaseRelay.Parse("""
            {"tag_name":"v0.3.0","body":"","assets":[
              {"name":"manifeste.json","state":"uploaded","browser_download_url":"https://example.invalid/manifeste.json"},
              {"name":"algosafe.exe","state":"uploaded","browser_download_url":"https://example.invalid/algosafe.exe"},
              {"name":"algosafe-agent.exe","state":"starter","browser_download_url":"https://example.invalid/algosafe-agent.exe"}]}
            """);
        Assert.False(release.Assets.ContainsKey("algosafe-agent.exe"));
        var manifest = (await ReleaseRelay.CheckAsync(release, new Version(0, 2, 0), Download))!;
        Assert.Equal(["algosafe-agent.exe"], ReleaseRelay.MissingFiles(release, manifest));
        Assert.Empty(ReleaseRelay.MissingFiles(Release(), manifest));
    }

    [Fact]
    public async Task TamperedDownloadOrMismatchedTagIsRefused()
    {
        var release = Release();
        var manifest = (await ReleaseRelay.CheckAsync(release, new Version(0, 2, 0), Download))!;
        Task<byte[]> Tampered(Uri u) => Task.FromResult(u.ToString().EndsWith("agent.exe") ? "BB\n"u8.ToArray() : Server[u.ToString()]);
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseRelay.DownloadAsync(release, manifest, TestData.TempDir(), Tampered));
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseRelay.CheckAsync(Release("v0.4.0"), new Version(0, 2, 0), Download));
        Assert.Null(await ReleaseRelay.CheckAsync(Release("brouillon"), new Version(0, 2, 0), Download));
    }

    private static string DownloadedRelease(bool tampered = false)
    {
        var dir = TestData.TempDir();
        foreach (var (url, bytes) in Server) File.WriteAllBytes(Path.Combine(dir, url[(url.LastIndexOf('/') + 1)..]), bytes);
        if (tampered) File.WriteAllText(Path.Combine(dir, "algosafe-agent.exe"), "BB\n");
        return dir;
    }

    [Fact]
    public async Task WithThePublisherKeyPinnedBothSignaturesAreRequired()
    {
        using var editor = SigningKey.Generate();
        using var installer = SigningKey.Generate();
        var release = Release();
        // Manifeste de la CI non signé : refusé dès que la clé de l'éditeur est intégrée à l'agent.
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseRelay.CheckAsync(release, new Version(0, 2, 0), Download, editor.PublicKey));

        // L'éditeur ne signe pas une version dont un fichier ne correspond pas au manifeste.
        Assert.Throws<InvalidDataException>(() => ReleaseRelay.SignPublished(DownloadedRelease(tampered: true), editor));
        // Une seule commande sur son poste : téléchargement de la version, vérification, signature (puis envoi sur GitHub).
        var dir = Path.Combine(TestData.TempDir(), "v0.3.0");
        await ReleaseRelay.DownloadForSigning(release, dir, Download);
        ReleaseRelay.SignPublished(dir, editor);
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseRelay.DownloadForSigning(Release("v0.4.0"), TestData.TempDir(), Download));
        var signedServer = new Dictionary<string, byte[]>(Server) { ["https://example.invalid/manifeste.json"] = File.ReadAllBytes(Path.Combine(dir, "manifeste.json")) };
        Task<byte[]> SignedDownload(Uri u) => Task.FromResult(signedServer[u.ToString()]);
        var manifest = await ReleaseRelay.CheckAsync(release, new Version(0, 2, 0), SignedDownload, editor.PublicKey);
        Assert.NotNull(manifest);
        // Une autre clé que celle de l'éditeur ne suffit pas.
        using var other = SigningKey.Generate();
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseRelay.CheckAsync(release, new Version(0, 2, 0), SignedDownload, other.PublicKey));

        // L'installateur valide : sa signature s'ajoute, le manifeste de l'éditeur est déposé à côté.
        var staged = await ReleaseRelay.DownloadAsync(release, manifest!, TestData.TempDir(), SignedDownload);
        Func<byte[], bool> trusted = k => k.AsSpan().SequenceEqual(installer.PublicKey) || k.AsSpan().SequenceEqual(editor.PublicKey);
        var endorsed = ReleaseRelay.Endorse(manifest!, installer, "Installateur fictif");

        var withoutEditor = TestData.TempDir();
        ReleaseRelay.Deploy(staged, endorsed, trusted, withoutEditor);
        Assert.Null(Updater.Check(withoutEditor, trusted, new Version(0, 2, 0), requirePublisher: editor.PublicKey));
        Assert.NotNull(Updater.Check(withoutEditor, trusted, new Version(0, 2, 0))); // agent sans clé de l'éditeur : comme avant

        var withEditor = TestData.TempDir();
        ReleaseRelay.Deploy(staged, endorsed, trusted, withEditor, manifest);
        var m = Updater.Check(withEditor, trusted, new Version(0, 2, 0), requirePublisher: editor.PublicKey);
        Assert.NotNull(m);
        Assert.Contains("Installateur fictif", m!.Notes);
    }
}
