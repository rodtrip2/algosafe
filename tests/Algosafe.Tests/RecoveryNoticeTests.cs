using System.Security.Cryptography;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;

namespace Algosafe.Tests;

public class RecoveryNoticeTests
{
    private static (string Dir, FolderJournal Journal) NewFolder(User owner)
    {
        var dir = TestData.TempDir();
        var (record, ring) = FolderKeys.Create(owner.Protector, owner.Key, [TestData.Recovery.Public], "Essai");
        ring.Dispose();
        return (dir, FolderJournal.Create(dir, record));
    }

    [Fact]
    public void NoticeSignedByTheRecoveryKeyIsVerified()
    {
        using var owner = new User("S-1-5-21-1-1-1-1001");
        var (dir, journal) = NewFolder(owner);
        using var rsa = RecoveryKeys.Open(TestData.Recovery.Private, TestData.Recovery.Code);
        var notice = RecoveryNotices.Create(journal.Current.FolderId, rsa, "Responsable de service", "Comptes rendus/janvier.txt", "Congé maladie");
        RecoveryNotices.Write(dir, notice);

        var report = Assert.Single(RecoveryNotices.Read(dir, journal));
        Assert.True(report.Valid, report.Problem);
        Assert.Contains("Comptes rendus/janvier.txt", report.Describe());
        Assert.Contains("Congé maladie", report.Describe());
    }

    [Fact]
    public void TamperedOrForeignNoticesAreFlagged()
    {
        using var owner = new User("S-1-5-21-1-1-1-1001");
        var (dir, journal) = NewFolder(owner);
        using var rsa = RecoveryKeys.Open(TestData.Recovery.Private, TestData.Recovery.Code);

        // Contenu modifié après signature.
        var notice = RecoveryNotices.Create(journal.Current.FolderId, rsa, "Responsable de service", "a.txt", null);
        RecoveryNotices.Write(dir, notice with { NoticeId = Guid.NewGuid(), Target = "autre.txt" });
        // Clé étrangère au dossier.
        var otherKey = RecoveryKeys.Generate("Inconnu", TestData.FastArgon);
        using var other = RecoveryKeys.Open(otherKey.Private, otherKey.Code);
        RecoveryNotices.Write(dir, RecoveryNotices.Create(journal.Current.FolderId, other, "Inconnu", "a.txt", null));
        // Avis d'un autre dossier.
        RecoveryNotices.Write(dir, RecoveryNotices.Create(Guid.NewGuid(), rsa, "Responsable de service", "a.txt", null));
        // Fichier illisible.
        File.WriteAllText(Path.Combine(RecoveryNotices.DirectoryOf(dir), "zz.json"), "{ pas du json");

        var reports = RecoveryNotices.Read(dir, journal);
        Assert.Equal(4, reports.Count);
        Assert.All(reports, r => Assert.False(r.Valid));
        Assert.Contains(reports, r => r.Problem == "signature invalide");
        Assert.Contains(reports, r => r.Problem == "clé de récupération inconnue de ce dossier");
        Assert.Contains(reports, r => r.Problem == "avis d'un autre dossier");
        Assert.Contains(reports, r => r.Problem == "fichier illisible");
    }

    [Fact]
    public void UnreachableFolderQueuesTheNoticeUntilItIsBack()
    {
        using var owner = new User("S-1-5-21-1-1-1-1001");
        var (dir, journal) = NewFolder(owner);
        using var rsa = RecoveryKeys.Open(TestData.Recovery.Private, TestData.Recovery.Code);
        var queue = TestData.TempDir();
        var notice = RecoveryNotices.Create(journal.Current.FolderId, rsa, "Responsable de service", "a.txt", null);

        // Partage « injoignable » : le dossier avis est remplacé par un fichier, l'écriture échoue.
        var avis = RecoveryNotices.DirectoryOf(dir);
        File.WriteAllText(avis, "bloque");
        Assert.False(RecoveryNotices.Deliver(dir, notice, queue));
        Assert.Single(Directory.GetFiles(queue));
        Assert.Equal(0, RecoveryNotices.FlushQueue(queue));

        File.Delete(avis);
        Assert.Equal(1, RecoveryNotices.FlushQueue(queue));
        Assert.Empty(Directory.GetFiles(queue));
        Assert.True(Assert.Single(RecoveryNotices.Read(dir, journal)).Valid);
    }
}
