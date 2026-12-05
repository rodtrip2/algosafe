using System.Security.Cryptography;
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
        Directory.CreateDirectory(Path.Combine(updates, "0.1.0")); // versions déposées avant
        Directory.CreateDirectory(Path.Combine(updates, "0.2.0"));
        Assert.Equal(new[] { "0.1.0" }, ReleaseRelay.Deploy(staged, endorsed, trusted, updates)); // la précédente (0.2.0) reste
        Assert.True(Directory.Exists(Path.Combine(updates, "0.2.0")));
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
    public void ManifestCopyIsHiddenFromNotes()
    {
        // La CI copie le manifeste dans les notes (commentaire HTML pour la page de signature) : la fenêtre ne le montre pas.
        var release = ReleaseRelay.Parse("""
            {"tag_name":"v0.3.0","body":"## Nouveautés\r\n* Signature YubiKey\r\n\r\n<!-- algosafe-manifeste: eyJmb3JtYXQiOjF9 -->\n","assets":[]}
            """);
        Assert.Equal("## Nouveautés\n* Signature YubiKey", release.Notes);
        Assert.Equal("a\n\nb", ReleaseRelay.ReadableNotes("a\n<!-- x -->\n\n\nb<!-- non fermé"));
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

    // ---------- Signature de l'éditeur avec sa clé de sécurité (WebAuthn) ----------

    private const string RpId = "signature.example";

    /// <summary>Clé de sécurité simulée : produit une assertion WebAuthn comme le navigateur et la YubiKey.</summary>
    private sealed class FakeSecurityKey : IDisposable
    {
        public readonly ECDsa Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public readonly byte[] CredentialId = RandomNumberGenerator.GetBytes(64);
        public EditorKey Pinned(string name) => new(name, CredentialId, Key.ExportSubjectPublicKeyInfo());

        public byte[] Sign(byte[] rawManifest, string version, string origin = "https://" + RpId, string rpId = RpId, byte flags = 0x05,
            byte[]? challenge = null, string type = "webauthn.get")
        {
            var auth = new byte[37];
            SHA256.HashData(Encoding.UTF8.GetBytes(rpId)).CopyTo(auth, 0);
            auth[32] = flags;
            auth[36] = 7; // compteur
            var clientData = Encoding.UTF8.GetBytes($$"""{"type":"{{type}}","challenge":"{{Base64Url.Encode(challenge ?? EditorSignature.Challenge(rawManifest))}}","origin":"{{origin}}","crossOrigin":false}""");
            var signed = auth.Concat(SHA256.HashData(clientData)).ToArray();
            var sig = Key.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            return new EditorSignature(version, CredentialId, auth, clientData, sig).ToJson();
        }

        public void Dispose() => Key.Dispose();
    }

    private static EditorKeys Keys(params EditorKey[] keys) => new(RpId, "https://" + RpId, keys);

    [Fact]
    public void PinnedKeysFileIsReadAndEmptyMeansNotRequired()
    {
        using var yubi = new FakeSecurityKey();
        Assert.Null(EditorKeys.Parse("""{"rpId":"signature.example","origin":"https://signature.example","keys":[]}"""u8));
        var json = $$"""{"rpId":"signature.example","origin":"https://signature.example","keys":[{"name":"YubiKey principale","credentialId":"{{Base64Url.Encode(yubi.CredentialId)}}","publicKey":"{{Convert.ToBase64String(yubi.Key.ExportSubjectPublicKeyInfo())}}"}]}""";
        var keys = EditorKeys.Parse(Encoding.UTF8.GetBytes(json))!;
        Assert.Equal("YubiKey principale", Assert.Single(keys.Keys).Name);
        Assert.Throws<InvalidDataException>(() => EditorKeys.Parse("""{"rpId":"signature.example","origin":"https://autre.example","keys":[]}"""u8));
        // Le fichier épinglé dans l'agent est lisible (sans clé tant que l'éditeur n'a pas enregistré ses YubiKeys).
        var shipped = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Algosafe.Agent", EditorKeys.FileName);
        if (File.Exists(shipped)) EditorKeys.Parse(File.ReadAllBytes(shipped));
    }

    [Fact]
    public void EditorSignatureIsVerifiedFieldByField()
    {
        using var yubi = new FakeSecurityKey();
        using var backup = new FakeSecurityKey();
        using var stranger = new FakeSecurityKey();
        var keys = Keys(yubi.Pinned("principale"), backup.Pinned("secours"));
        var raw = Encoding.UTF8.GetBytes(CiManifest);
        string? Problem(byte[] sig, byte[]? manifest = null) => EditorSignature.Problem(keys, manifest ?? raw, EditorSignature.Parse(sig));

        Assert.Null(Problem(yubi.Sign(raw, "0.3.0")));
        Assert.Null(Problem(backup.Sign(raw, "0.3.0"))); // clé de secours
        Assert.NotNull(Problem(stranger.Sign(raw, "0.3.0"))); // clé non épinglée
        Assert.NotNull(Problem(yubi.Sign(raw, "0.3.1"))); // autre numéro
        Assert.NotNull(Problem(yubi.Sign(raw, "0.3.0", origin: "https://piege.example"))); // autre page
        Assert.NotNull(Problem(yubi.Sign(raw, "0.3.0", rpId: "piege.example")));
        Assert.NotNull(Problem(yubi.Sign(raw, "0.3.0", flags: 0x01))); // sans code PIN
        Assert.NotNull(Problem(yubi.Sign(raw, "0.3.0", flags: 0x04))); // sans toucher
        Assert.NotNull(Problem(yubi.Sign(raw, "0.3.0", type: "webauthn.create")));
        Assert.NotNull(Problem(yubi.Sign(raw, "0.3.0", challenge: new byte[32])));
        // Manifeste modifié après la signature (un octet suffit).
        var changed = Encoding.UTF8.GetBytes(CiManifest.Replace("Algosafe 0.3.0", "Algosafe 0.3.0 "));
        Assert.NotNull(Problem(yubi.Sign(raw, "0.3.0"), changed));
        // Signature altérée.
        var sig = EditorSignature.Parse(yubi.Sign(raw, "0.3.0"));
        sig.Signature[^1] ^= 1;
        Assert.NotNull(EditorSignature.Problem(keys, raw, sig));
    }

    [Fact]
    public async Task WithEditorKeysPinnedTheYubiKeySignatureIsRequired()
    {
        using var yubi = new FakeSecurityKey();
        using var installer = SigningKey.Generate();
        var keys = Keys(yubi.Pinned("principale"));
        var release = Release();
        // Version publiée par la CI, pas encore signée : pas une erreur, en attente.
        await Assert.ThrowsAsync<ReleaseRelay.AwaitingEditorSignatureException>(() => ReleaseRelay.CheckAsync(release, new Version(0, 2, 0), Download, keys));
        Assert.Null(await ReleaseRelay.CheckAsync(release, new Version(0, 3, 0), Download, keys)); // déjà installée : rien à attendre

        var signedServer = new Dictionary<string, byte[]>(Server) { ["https://example.invalid/signature-editeur.json"] = yubi.Sign(Server["https://example.invalid/manifeste.json"], "0.3.0") };
        Task<byte[]> SignedDownload(Uri u) => Task.FromResult(signedServer[u.ToString()]);
        var signedRelease = ReleaseRelay.Parse("""
            {"tag_name":"v0.3.0","body":"","assets":[
              {"name":"manifeste.json","browser_download_url":"https://example.invalid/manifeste.json"},
              {"name":"signature-editeur.json","browser_download_url":"https://example.invalid/signature-editeur.json"},
              {"name":"algosafe.exe","browser_download_url":"https://example.invalid/algosafe.exe"},
              {"name":"algosafe-agent.exe","browser_download_url":"https://example.invalid/algosafe-agent.exe"}]}
            """);
        var manifest = await ReleaseRelay.CheckAsync(signedRelease, new Version(0, 2, 0), SignedDownload, keys);
        Assert.NotNull(manifest);
        Assert.NotNull(await ReleaseRelay.CheckAsync(signedRelease, new Version(0, 2, 0), SignedDownload)); // agent sans clés de l'éditeur : comme avant
        // Signée par une clé qui n'est pas épinglée : refusée.
        using var other = new FakeSecurityKey();
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseRelay.CheckAsync(signedRelease, new Version(0, 2, 0), SignedDownload, Keys(other.Pinned("x"))));

        // L'installateur valide : manifeste de la CI et signature de l'éditeur déposés à côté de son manifeste.
        var staged = await ReleaseRelay.DownloadAsync(signedRelease, manifest!, TestData.TempDir(), SignedDownload);
        Func<byte[], bool> trusted = k => k.AsSpan().SequenceEqual(installer.PublicKey);
        var endorsed = ReleaseRelay.Endorse(manifest!, installer, "Installateur fictif");
        Assert.Throws<InvalidDataException>(() => ReleaseRelay.Deploy(staged, endorsed, trusted, TestData.TempDir(), keys)); // sans preuve
        var proof = await ReleaseRelay.DownloadEditorProof(signedRelease, SignedDownload);

        var withoutProof = TestData.TempDir();
        ReleaseRelay.Deploy(staged, endorsed, trusted, withoutProof);
        Assert.Null(Updater.Check(withoutProof, trusted, new Version(0, 2, 0), editor: keys));
        Assert.NotNull(Updater.Check(withoutProof, trusted, new Version(0, 2, 0))); // agent sans clés de l'éditeur : comme avant

        var withProof = TestData.TempDir();
        ReleaseRelay.Deploy(staged, endorsed, trusted, withProof, keys, proof);
        var m = Updater.Check(withProof, trusted, new Version(0, 2, 0), editor: keys);
        Assert.NotNull(m);
        Assert.Contains("Installateur fictif", m!.Notes);

        // Signature de l'éditeur d'une autre version déposée à côté : refusée.
        var otherRaw = Encoding.UTF8.GetBytes(CiManifest.Replace("0.3.0", "0.3.1"));
        File.WriteAllBytes(Path.Combine(withProof, "0.3.0", EditorSignature.CiManifestFile), otherRaw);
        File.WriteAllBytes(Path.Combine(withProof, "0.3.0", EditorSignature.FileName), yubi.Sign(otherRaw, "0.3.1"));
        Assert.Null(Updater.Check(withProof, trusted, new Version(0, 2, 0), editor: keys));
    }
}
