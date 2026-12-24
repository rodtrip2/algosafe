using Algosafe.Core.Signing;
using Algosafe.Core.Updates;

namespace Algosafe.Tests;

public class UpdateTests
{

    private static string[] Files(string dir, string content)
    {
        var f = Path.Combine(dir, "algosafe-agent.exe");
        File.WriteAllText(f, content);
        return [f];
    }

    [Fact]
    public void PublishedVersionIsVerifiedStagedAndInstalled()
    {
        using var pub = SigningKey.Generate();
        var updates = TestData.TempDir();
        var src = TestData.TempDir();
        Publisher.Publish(updates, "0.3.0", Files(src, "nouvel agent"), "Corrections", pub);

        var m = Updater.Check(updates, pub.PublicKey, new Version(0, 2, 0));
        Assert.NotNull(m);
        Assert.Null(Updater.Check(updates, pub.PublicKey, new Version(0, 3, 0))); // déjà installée

        var install = TestData.TempDir();
        File.WriteAllText(Path.Combine(install, "algosafe-agent.exe"), "ancien agent");
        var staged = Updater.Stage(updates, m!, TestData.TempDir());
        Updater.Install(staged, m!, install);
        Assert.Equal("nouvel agent", File.ReadAllText(Path.Combine(install, "algosafe-agent.exe")));
        Assert.Equal("ancien agent", File.ReadAllText(Path.Combine(install, "algosafe-agent.exe.ancien")));
    }

    [Fact]
    public void OldVersionsArePrunedKeepingTheLatestAndThePrevious()
    {
        using var pub = SigningKey.Generate();
        var updates = TestData.TempDir();
        Directory.CreateDirectory(Path.Combine(updates, "notes")); // autre dossier : jamais touché
        Directory.CreateDirectory(Path.Combine(updates, "0.1.0.envoi")); // reste d'un dépôt interrompu
        foreach (var v in new[] { "0.2.0", "0.2.1", "0.10.0" })
            Publisher.Publish(updates, v, Files(TestData.TempDir(), "agent " + v), "", pub);
        Assert.False(Directory.Exists(Path.Combine(updates, "0.2.0")));
        Assert.False(Directory.Exists(Path.Combine(updates, "0.1.0.envoi")));
        Assert.True(Directory.Exists(Path.Combine(updates, "0.2.1"))); // la précédente reste (numéros comparés, pas le texte)
        Assert.True(Directory.Exists(Path.Combine(updates, "0.10.0")));
        Assert.True(Directory.Exists(Path.Combine(updates, "notes")));

        // Les agents installent toujours la dernière, et l'anti-retour arrière tient.
        var m = Updater.Check(updates, pub.PublicKey, new Version(0, 2, 1));
        Assert.Equal("0.10.0", m!.Version);
        Assert.Null(Updater.Check(updates, pub.PublicKey, new Version(0, 10, 0)));
        Assert.Empty(Publisher.Prune(updates)); // rien de plus à effacer
        Assert.Equal(new[] { "0.2.1" }, Publisher.Prune(updates, keep: 1));
        Assert.NotNull(Updater.Check(updates, pub.PublicKey, new Version(0, 2, 1)));
    }

    [Fact]
    public void PruneWithoutLatestDoesNothing()
    {
        var updates = TestData.TempDir();
        Directory.CreateDirectory(Path.Combine(updates, "0.1.0"));
        Assert.Empty(Publisher.Prune(updates));
        Assert.True(Directory.Exists(Path.Combine(updates, "0.1.0")));
    }

    [Fact]
    public void ForeignKeyIsRefused()
    {
        using var pub = SigningKey.Generate();
        using var otherPub = SigningKey.Generate();
        var updates = TestData.TempDir();
        Publisher.Publish(updates, "0.3.0", Files(TestData.TempDir(), "agent pirate"), "", otherPub);
        var log = new List<string>();
        Assert.Null(Updater.Check(updates, pub.PublicKey, new Version(0, 2), log.Add));
        Assert.Contains(log, l => l.Contains("signataire inconnu"));
        Assert.NotNull(Updater.Check(updates, otherPub.PublicKey, new Version(0, 2)));
    }

    [Fact]
    public void TamperedFileOrManifestIsRefused()
    {
        using var pub = SigningKey.Generate();
        var updates = TestData.TempDir();
        Publisher.Publish(updates, "0.3.0", Files(TestData.TempDir(), "agent"), "", pub);

        // Fichier remplacé sur le partage après publication.
        File.WriteAllText(Path.Combine(updates, "0.3.0", "algosafe-agent.exe"), "agent modifié");
        var m = Updater.Check(updates, pub.PublicKey, new Version(0, 2))!;
        Assert.Throws<InvalidDataException>(() => Updater.Stage(updates, m, TestData.TempDir()));

        // Manifeste modifié (version gonflée) : signature invalide.
        var latest = Path.Combine(updates, Publisher.LatestFile);
        var forged = UpdateManifest.FromJson(File.ReadAllBytes(latest)) with { Version = "9.0.0" };
        File.WriteAllBytes(latest, forged.ToJson());
        Assert.Null(Updater.Check(updates, pub.PublicKey, new Version(0, 2)));
    }

    [Fact]
    public void OlderOrSameVersionCannotBePublishedAgain()
    {
        using var key = SigningKey.Generate();
        var updates = TestData.TempDir();
        Publisher.Publish(updates, "0.3.0", Files(TestData.TempDir(), "a"), "", key);
        Assert.Throws<InvalidOperationException>(() => Publisher.Publish(updates, "0.2.9", Files(TestData.TempDir(), "b"), "", key));
    }

    [Fact]
    public void FailedInstallKeepsTheAgentInPlace()
    {
        using var pub = SigningKey.Generate();
        var updates = TestData.TempDir();
        var src = TestData.TempDir();
        File.WriteAllText(Path.Combine(src, "algosafe.exe"), "nouvel outil");
        Publisher.Publish(updates, "0.3.0", [.. Files(src, "nouvel agent"), Path.Combine(src, "algosafe.exe")], "", pub);
        var m = Updater.Check(updates, pub.PublicKey, new Version(0, 2, 0))!;
        var install = TestData.TempDir();
        File.WriteAllText(Path.Combine(install, "algosafe-agent.exe"), "ancien agent");

        // Copie impossible du second fichier : rien n'est échangé.
        var staged = Updater.Stage(updates, m, TestData.TempDir());
        File.Delete(Path.Combine(staged, "algosafe.exe"));
        Assert.ThrowsAny<IOException>(() => Updater.Install(staged, m, install));
        Assert.Equal("ancien agent", File.ReadAllText(Assert.Single(Directory.GetFiles(install))));

        // Échange impossible du second fichier (un dossier porte son nom) : le premier est remis.
        staged = Updater.Stage(updates, m, TestData.TempDir());
        Directory.CreateDirectory(Path.Combine(install, "algosafe.exe"));
        Assert.ThrowsAny<Exception>(() => Updater.Install(staged, m, install));
        Assert.Equal("ancien agent", File.ReadAllText(Assert.Single(Directory.GetFiles(install))));
    }

    [Theory]
    [InlineData("""{"Format":1,"Product":"algosafe","Version":"99.0.0"}""")]
    [InlineData("""{"Format":1,"Product":"algosafe","Version":"99.0.0","Files":[null]}""")]
    [InlineData("""{"Format":1,"Product":"algosafe","Version":"99.0.0","Files":[{"Name":"a.exe","Size":1}]}""")]
    public void IncompleteManifestIsRefusedWithoutCrashing(string json)
    {
        var updates = TestData.TempDir();
        File.WriteAllText(Path.Combine(updates, Publisher.LatestFile), json);
        var log = new List<string>();
        Assert.Null(Updater.Check(updates, _ => true, new Version(0, 1), log.Add));
        Assert.Single(log);
    }

    [Theory]
    [InlineData("illisible")]
    [InlineData("""{"Format":1,"Product":"algosafe","Version":"99.0.0"}""")]
    public void JunkLatestFileDoesNotBlockDeployments(string junk)
    {
        using var pub = SigningKey.Generate();
        var from = TestData.TempDir();
        Publisher.Publish(from, "0.3.0", Files(TestData.TempDir(), "agent"), "", pub);
        var m = Updater.Check(from, pub.PublicKey, new Version(0, 2))!;
        var updates = TestData.TempDir();
        File.WriteAllText(Path.Combine(updates, Publisher.LatestFile), junk);
        ReleaseRelay.Deploy(Updater.Stage(from, m, TestData.TempDir()), m, k => k.AsSpan().SequenceEqual(pub.PublicKey), updates);
        Assert.Equal("0.3.0", Updater.Check(updates, pub.PublicKey, new Version(0, 2))!.Version);
    }
}
