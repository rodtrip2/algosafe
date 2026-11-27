using Algosafe.Core.Updates;

namespace Algosafe.Tests;

public class UpdateTests
{
    private const string Phrase = "phrase secrète d'essai";

    private static (PublisherPublicKey Pub, PublisherPrivateFile Priv) Key() => Publisher.Generate("Éditeur", Phrase, TestData.FastArgon);

    private static string[] Files(string dir, string content)
    {
        var f = Path.Combine(dir, "algosafe-agent.exe");
        File.WriteAllText(f, content);
        return [f];
    }

    [Fact]
    public void PublishedVersionIsVerifiedStagedAndInstalled()
    {
        var (pub, priv) = Key();
        var updates = TestData.TempDir();
        var src = TestData.TempDir();
        using (var key = Publisher.Open(priv, Phrase))
            Publisher.Publish(updates, "0.3.0", Files(src, "nouvel agent"), "Corrections", key);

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
    public void WrongPassphraseOrForeignKeyIsRefused()
    {
        var (pub, priv) = Key();
        Assert.Throws<UnauthorizedAccessException>(() => Publisher.Open(priv, "mauvaise phrase secrète"));
        Assert.Throws<ArgumentException>(() => Publisher.Generate("x", "court"));

        var (otherPub, otherPriv) = Key();
        var updates = TestData.TempDir();
        using (var key = Publisher.Open(otherPriv, Phrase))
            Publisher.Publish(updates, "0.3.0", Files(TestData.TempDir(), "agent pirate"), "", key);
        var log = new List<string>();
        Assert.Null(Updater.Check(updates, pub.PublicKey, new Version(0, 2), log.Add));
        Assert.Contains(log, l => l.Contains("clé de publication inconnue"));
        Assert.NotNull(Updater.Check(updates, otherPub.PublicKey, new Version(0, 2)));
    }

    [Fact]
    public void TamperedFileOrManifestIsRefused()
    {
        var (pub, priv) = Key();
        var updates = TestData.TempDir();
        using (var key = Publisher.Open(priv, Phrase))
            Publisher.Publish(updates, "0.3.0", Files(TestData.TempDir(), "agent"), "", key);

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
        var (_, priv) = Key();
        var updates = TestData.TempDir();
        using var key = Publisher.Open(priv, Phrase);
        Publisher.Publish(updates, "0.3.0", Files(TestData.TempDir(), "a"), "", key);
        Assert.Throws<InvalidOperationException>(() => Publisher.Publish(updates, "0.2.9", Files(TestData.TempDir(), "b"), "", key));
    }
}
