using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

/// <summary>Le dossier du partage ne montre que les fichiers, avec l'avis « Fichiers chiffrés par Algosafe ».</summary>
public class ShareViewTests
{
    private static MemoryStream Text(string s) => new(System.Text.Encoding.UTF8.GetBytes(s));

    private static (SecureFolder Folder, User Owner) NewFolder(string share)
    {
        var owner = new User("S-1-5-21-9-9-9-1001");
        var (genesis, ring) = FolderKeys.Create(owner.Protector, owner.Key, [TestData.Recovery.Public], "Essai");
        ring.Dispose();
        var journal = FolderJournal.Create(share, genesis);
        var folder = new SecureFolder(share, journal, FolderKeys.Unlock(journal.Current, owner.Protector),
            Algosafe.Core.Signing.SigningKey.ImportPrivate(owner.Key.ExportPrivate()), owner.Sid);
        return (folder, owner);
    }

    [Fact]
    public void TheNoticeIsWrittenOnceAndIsNeitherAPlainFileNorAnEncryptedOne()
    {
        var share = TestData.TempDir();
        var (folder, owner) = NewFolder(share);
        using var _o = owner;
        using var _f = folder;
        folder.CreateDirectory("Comptes rendus");
        folder.Write("Comptes rendus/janvier.docx", Text("réunion"), DateTimeOffset.UtcNow);

        Assert.True(ShareView.Tidy(share, english: false) > 0);
        var notice = Path.Combine(share, ShareView.NoticeName);
        Assert.True(File.Exists(notice));
        Assert.Contains("PAS un rançongiciel", File.ReadAllText(notice));
        Assert.Contains("NOT ransomware", File.ReadAllText(notice));
        Assert.Equal(0, ShareView.Tidy(share, english: true)); // déjà en ordre : rien de réécrit, pas de 2e avis en anglais
        Assert.False(File.Exists(Path.Combine(share, ShareView.NoticeNameEnglish)));

        Assert.Empty(folder.FindPlainFiles());
        Assert.Equal("Comptes rendus/janvier.docx", Assert.Single(folder.List()).Name);
        // Avant les fichiers chiffrés (nom commençant par un chiffre ou une lettre) dans le tri par nom.
        Assert.True(string.CompareOrdinal(ShareView.NoticeName, "0") < 0);

        if (OperatingSystem.IsWindows())
        {
            Assert.True(new DirectoryInfo(Path.Combine(share, FolderJournal.MetaDirectory)).Attributes.HasFlag(FileAttributes.Hidden));
            var sub = Assert.Single(Directory.GetDirectories(share), d => Guid.TryParse(Path.GetFileName(d), out _));
            Assert.True(File.GetAttributes(Path.Combine(sub, SecureFolder.DirectoryMetaFile)).HasFlag(FileAttributes.Hidden));
            // Un sous-dossier caché reste lisible et renommable.
            folder.MoveDirectory(folder.FindDirectory("Comptes rendus")!.DirId, "CR");
            Assert.Equal("CR/janvier.docx", Assert.Single(folder.List()).Name);
        }
    }

    [Fact]
    public void AUserFileWithTheSameNameIsNeverOverwritten()
    {
        var share = TestData.TempDir();
        File.WriteAllText(Path.Combine(share, ShareView.NoticeName), "mes notes");
        Assert.False(ShareView.EnsureNotice(share, english: false));
        Assert.Equal("mes notes", File.ReadAllText(Path.Combine(share, ShareView.NoticeName)));
        ShareView.RemoveNotice(share);
        Assert.True(File.Exists(Path.Combine(share, ShareView.NoticeName)));
    }

    [Fact]
    public void AnAlteredNoticeIsPutBack()
    {
        var share = TestData.TempDir();
        Assert.True(ShareView.EnsureNotice(share, english: true));
        var path = Path.Combine(share, ShareView.NoticeNameEnglish);
        File.SetAttributes(path, FileAttributes.Normal);
        File.AppendAllText(path, "rançon : 1 bitcoin");
        Assert.True(ShareView.EnsureNotice(share, english: false));
        Assert.Equal(ShareView.NoticeText(), File.ReadAllText(path));
    }

    [Fact]
    public void TheNoticeGoesAwayWhenTheEncryptionIsRemovedAndIsIgnoredWhenEncryptingAgain()
    {
        var root = TestData.TempDir();
        var share = Path.Combine(root, "dossier");
        using var owner = new User("S-1-5-21-9-9-9-1002");
        var store = new IdentityStore(Path.Combine(root, "annuaire"));
        store.Create(owner.Protector);
        using (var key = store.OpenOwn(owner.Protector))
        {
            var (genesis, ring) = FolderKeys.Create(owner.Protector, key, [TestData.Recovery.Public], "Essai");
            ring.Dispose();
            FolderJournal.Create(share, genesis);
        }
        var pins = new PinStore(Path.Combine(root, "pins"));
        using (var f = SecureFolder.Open(share, owner.Protector, store, pins))
        {
            f.Write("planning.xlsx", Text("gardes"), DateTimeOffset.UtcNow);
            ShareView.Tidy(share, english: false);
            Assert.True(FolderDecryption.Run(f).Finished);
        }
        Assert.False(File.Exists(Path.Combine(share, ShareView.NoticeName)));
        Assert.Equal("gardes", File.ReadAllText(Path.Combine(share, "planning.xlsx")));

        // Un avis resté là (poste en retard) n'est pas chiffré avec les fichiers.
        ShareView.EnsureNotice(share, english: false);
        var survey = FolderImport.Inspect(share);
        Assert.Empty(survey.Blockers);
        Assert.Equal(1, survey.Files);
    }

    [Fact]
    public void ANewFolderShowsTheNoticeFromTheStart()
    {
        var root = TestData.TempDir();
        var share = Path.Combine(root, "Nouveau");
        using var owner = new User("S-1-5-21-9-9-9-1003");
        var store = new IdentityStore(Path.Combine(root, "annuaire"));
        store.Create(owner.Protector);
        FolderCreation.Create(share, owner.Protector, store, new PinStore(Path.Combine(root, "pins")), null, null, personal: false,
            explicitRecovery: [TestData.Recovery.Public]);
        Assert.Single(Directory.GetFiles(share), f => ShareView.IsNotice(Path.GetFileName(f)));
    }
}
