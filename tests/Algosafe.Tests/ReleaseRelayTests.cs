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
    public async Task TamperedDownloadOrMismatchedTagIsRefused()
    {
        var release = Release();
        var manifest = (await ReleaseRelay.CheckAsync(release, new Version(0, 2, 0), Download))!;
        Task<byte[]> Tampered(Uri u) => Task.FromResult(u.ToString().EndsWith("agent.exe") ? "BB\n"u8.ToArray() : Server[u.ToString()]);
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseRelay.DownloadAsync(release, manifest, TestData.TempDir(), Tampered));
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseRelay.CheckAsync(Release("v0.4.0"), new Version(0, 2, 0), Download));
        Assert.Null(await ReleaseRelay.CheckAsync(Release("brouillon"), new Version(0, 2, 0), Download));
    }
}
