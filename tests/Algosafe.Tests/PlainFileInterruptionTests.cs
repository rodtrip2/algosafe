using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

/// <summary>
/// Chiffrement des fichiers déposés en clair interrompu ou refusé par le serveur : jamais de doublon, jamais d'arrêt
/// de toute la série pour un seul fichier, reprise propre d'un passage interrompu.
/// </summary>
public class PlainFileInterruptionTests
{
    private static (string Share, SecureFolder Folder, User Owner) NewFolder()
    {
        var owner = new User("S-1-5-21-6-6-6-1001");
        var share = TestData.TempDir();
        var (genesis, ring) = FolderKeys.Create(owner.Protector, owner.Key, [TestData.Recovery.Public], "Essai");
        ring.Dispose();
        var journal = FolderJournal.Create(share, genesis);
        var folder = new SecureFolder(share, journal, FolderKeys.Unlock(journal.Current, owner.Protector),
            Algosafe.Core.Signing.SigningKey.ImportPrivate(owner.Key.ExportPrivate()), owner.Sid);
        return (share, folder, owner);
    }

    private static string Text(SecureFolder f, string name)
    {
        var ms = new MemoryStream();
        f.DecryptTo(f.List().Single(e => e.Name == name).FileId, ms);
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    [Fact]
    public void ReadOnlyOriginalIsEncryptedAndRemoved()
    {
        var (share, folder, owner) = NewFolder();
        using var _o = owner;
        using var _f = folder;
        var path = Path.Combine(share, "ancien.doc");
        File.WriteAllText(path, "lecture seule");
        File.SetAttributes(path, FileAttributes.ReadOnly);

        folder.EncryptPlainFile(folder.FindPlainFiles().Single());

        Assert.False(File.Exists(path));
        Assert.Equal("lecture seule", Text(folder, "ancien.doc"));
    }

    [Fact]
    public void CopyLeftByAnInterruptedRunIsReusedNotDuplicated()
    {
        var (share, folder, owner) = NewFolder();
        using var _o = owner;
        using var _f = folder;
        // Passage interrompu : la copie chiffrée existe déjà, l'original en clair n'a pas pu être effacé.
        folder.Write("rapport.axx", new MemoryStream("même contenu"u8.ToArray()), DateTimeOffset.UtcNow);
        File.WriteAllText(Path.Combine(share, "rapport.axx"), "même contenu");

        folder.EncryptPlainFile(folder.FindPlainFiles().Single(), null, folder.StartPlainBatch());

        Assert.Empty(folder.FindPlainFiles());
        Assert.Equal(["rapport.axx"], folder.List().Select(e => e.Name).ToArray());
    }

    [Fact]
    public void DifferentContentUnderTheSameNameStillGetsItsOwnCopy()
    {
        var (share, folder, owner) = NewFolder();
        using var _o = owner;
        using var _f = folder;
        folder.Write("note.txt", new MemoryStream("version chiffrée"u8.ToArray()), DateTimeOffset.UtcNow);
        File.WriteAllText(Path.Combine(share, "note.txt"), "version déposée en clair");

        var batch = folder.StartPlainBatch();
        var entry = folder.EncryptPlainFile(folder.FindPlainFiles().Single(), null, batch);

        Assert.Equal("note (déposé en clair 2).txt", entry.Name);
        Assert.Equal("version chiffrée", Text(folder, "note.txt"));
        Assert.Equal("version déposée en clair", Text(folder, entry.Name));
    }

    [Fact]
    public void OriginalThatCannotBeDeletedStaysPlainWithoutAnEncryptedDuplicate()
    {
        if (!OperatingSystem.IsWindows()) return; // seul Windows refuse d'effacer un fichier ouvert sans partage de suppression
        var (share, folder, owner) = NewFolder();
        using var _o = owner;
        using var _f = folder;
        var path = Path.Combine(share, "verrouillé.xls");
        File.WriteAllText(path, "ouvert ailleurs");

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) // lecture permise, suppression refusée
        {
            var ex = Assert.Throws<IOException>(() => folder.EncryptPlainFile(folder.FindPlainFiles().Single()));
            Assert.Contains("verrouillé.xls", ex.Message);
        }

        Assert.True(File.Exists(path));
        Assert.Empty(folder.List());
        // Une fois libéré, le passage suivant le chiffre normalement, sans « (déposé en clair 2) ».
        folder.EncryptPlainFile(folder.FindPlainFiles().Single());
        Assert.Equal(["verrouillé.xls"], folder.List().Select(e => e.Name).ToArray());
    }

    [Fact]
    public void OneRefusedFileDoesNotStopTheOthers()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (share, folder, owner) = NewFolder();
        using var _o = owner;
        using var _f = folder;
        File.WriteAllText(Path.Combine(share, "a.txt"), "a");
        File.WriteAllText(Path.Combine(share, "b.txt"), "b");
        File.WriteAllText(Path.Combine(share, "c.txt"), "c");

        FolderImport.Result r;
        using (new FileStream(Path.Combine(share, "b.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
            r = FolderImport.Run(folder);

        Assert.Equal(2, r.Encrypted);
        Assert.Equal("b.txt", Assert.Single(r.Failed).Path);
        Assert.Equal(["a.txt", "c.txt"], folder.List().Select(e => e.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["b.txt"], folder.FindPlainFiles().Select(p => p.LogicalPath).ToArray());
    }
}
