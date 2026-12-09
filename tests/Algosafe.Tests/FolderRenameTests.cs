using Algosafe.Core.Keys;

namespace Algosafe.Tests;

/// <summary>Renommage d'un dossier (0.37.0) : nom signé dans le journal par un administrateur.</summary>
public class FolderRenameTests
{
    private readonly User _claire = new("S-1-5-21-1-1-1-1001");
    private readonly User _marc = new("S-1-5-21-1-1-1-1002");
    private readonly User _lea = new("S-1-5-21-1-1-1-1003");

    /// <summary>Dossier de Claire (propriétaire), Marc co-administrateur, Léa rédactrice.</summary>
    private (FolderJournal Journal, FolderKeyRing Ring) NewFolder()
    {
        var (record, ring) = FolderKeys.Create(_claire.Protector, _claire.Key, [TestData.Recovery.Public], "Cardiologie");
        var journal = FolderJournal.Create(Path.Combine(TestData.TempDir(), "Comptes rendus"), record);
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.CoAdmin, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _lea.Sid, Role.Writer, _lea.Key.PublicKey, _claire.Protector, _claire.Key));
        return (journal, ring);
    }

    [Fact]
    public void NeverRenamedFolderKeepsItsFormat()
    {
        var (journal, _) = NewFolder();
        Assert.Null(journal.Current.Name);
        Assert.Equal(FolderKeys.CurrentFormat, journal.Current.Format);
        Assert.DoesNotContain("\"name\"", System.Text.Encoding.UTF8.GetString(journal.Current.ToJson()));
    }

    [Fact]
    public void OwnerAndCoAdminRenameAndNameIsKept()
    {
        var (journal, ring) = NewFolder();
        journal.Append(FolderKeys.Rename(journal.Current, "  Comptes rendus 2027 ", _claire.Protector, _claire.Key));
        Assert.Equal("Comptes rendus 2027", journal.Current.Name);
        Assert.Equal(FolderKeys.NamedFormat, journal.Current.Format);
        Assert.Equal(1u, journal.Current.KeyVersion); // même clé : rien à rechiffrer

        journal.Append(FolderKeys.Rename(journal.Current, "Réunions", _marc.Protector, _marc.Key));
        // Une modification de la liste d'accès garde le nom (et le format).
        var (removed, ring2) = FolderKeys.RemoveMember(journal.Current, ring, _lea.Sid, _claire.Protector, _claire.Key);
        ring2.Dispose();
        journal.Append(removed);
        Assert.Equal("Réunions", journal.Current.Name);
        Assert.Equal(FolderKeys.NamedFormat, journal.Current.Format);

        var reloaded = FolderJournal.Load(journal.Folder, journal.Entries[0].Hash());
        Assert.Equal("Réunions", reloaded.Current.Name);
    }

    [Fact]
    public void WriterCannotRename()
    {
        var (journal, _) = NewFolder();
        Assert.Throws<UnauthorizedAccessException>(() => FolderKeys.Rename(journal.Current, "Autre", _lea.Protector, _lea.Key));

        // Entrée fabriquée par la rédactrice avec sa propre clé : refusée à la vérification.
        var forged = journal.Current with
        {
            Name = "Autre", Format = FolderKeys.NamedFormat, Sequence = journal.Current.Sequence + 1,
            PreviousHash = journal.Current.Hash(), AuthorSid = _lea.Sid, Timestamp = DateTimeOffset.UtcNow, Signature = null,
        };
        forged = forged with { Signature = _lea.Key.Sign(forged.SignedBytes()) };
        Assert.Throws<InvalidDataException>(() => journal.Append(forged));
    }

    [Fact]
    public void NamedEntryWithOldFormatIsRefused()
    {
        var (journal, _) = NewFolder();
        var renamed = FolderKeys.Rename(journal.Current, "Autre", _claire.Protector, _claire.Key);
        var oldFormat = renamed with { Format = FolderKeys.CurrentFormat, Signature = null };
        oldFormat = oldFormat with { Signature = _claire.Key.Sign(oldFormat.SignedBytes()) };
        Assert.Throws<InvalidDataException>(() => journal.Append(oldFormat));
    }

    [Fact]
    public void NameCannotBeRemovedOnceGiven()
    {
        var (journal, _) = NewFolder();
        journal.Append(FolderKeys.Rename(journal.Current, "Autre", _claire.Protector, _claire.Key));
        var cleared = journal.Current with
        {
            Name = null, Format = FolderKeys.CurrentFormat, Sequence = journal.Current.Sequence + 1,
            PreviousHash = journal.Current.Hash(), AuthorSid = _claire.Sid, Timestamp = DateTimeOffset.UtcNow, Signature = null,
        };
        cleared = cleared with { Signature = _claire.Key.Sign(cleared.SignedBytes()) };
        Assert.Throws<InvalidDataException>(() => journal.Append(cleared));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("C:x")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("fin.")]
    [InlineData(".algosafe")]
    [InlineData("a?b")]
    public void InvalidNamesAreRefused(string name)
    {
        var (journal, _) = NewFolder();
        Assert.Throws<ArgumentException>(() => FolderKeys.Rename(journal.Current, name, _claire.Protector, _claire.Key));
    }

    [Fact]
    public void TooLongNameIsRefusedAndSameNameIsNotAChange()
    {
        var (journal, _) = NewFolder();
        Assert.Throws<ArgumentException>(() => FolderKeys.Rename(journal.Current, new string('a', FolderKeys.MaxNameLength + 1), _claire.Protector, _claire.Key));
        journal.Append(FolderKeys.Rename(journal.Current, "Autre", _claire.Protector, _claire.Key));
        Assert.Throws<InvalidOperationException>(() => FolderKeys.Rename(journal.Current, "Autre", _claire.Protector, _claire.Key));
    }

    [Fact]
    public void RenamedShareFolderIsFoundById()
    {
        var (journal, _) = NewFolder();
        var parent = Path.GetDirectoryName(journal.Folder)!;
        Directory.CreateDirectory(Path.Combine(parent, "Autre dossier"));
        var (other, otherRing) = FolderKeys.Create(_marc.Protector, _marc.Key, [TestData.Recovery.Public], "Cardiologie");
        otherRing.Dispose();
        FolderJournal.Create(Path.Combine(parent, "Dossier de Marc"), other);

        var moved = Path.Combine(parent, "Réunions");
        Directory.Move(journal.Folder, moved);
        Assert.Equal(journal.Current.FolderId, FolderJournal.FolderIdOnDisk(moved));
        Assert.Equal(moved, FolderJournal.FindById(parent, journal.Current.FolderId));
        Assert.Null(FolderJournal.FindById(parent, Guid.NewGuid()));
        Assert.Null(FolderJournal.FolderIdOnDisk(Path.Combine(parent, "Autre dossier")));
    }
}

public class SyncStateForgetTests
{
    [Fact]
    public void ItemsMissingFromTheRenamedLocalCopyAreForgotten()
    {
        var root = TestData.TempDir();
        Directory.CreateDirectory(Path.Combine(root, "Gardé"));
        File.WriteAllText(Path.Combine(root, "Gardé", "ouvert.txt"), "x");
        var state = new Algosafe.Core.Sync.SyncState();
        Guid kept = Guid.NewGuid(), gone = Guid.NewGuid(), keptDir = Guid.NewGuid(), goneDir = Guid.NewGuid();
        state.Items[kept] = new() { FileId = kept, Name = "Gardé/ouvert.txt" };
        state.Items[gone] = new() { FileId = gone, Name = "Parti/réservé.txt" };
        state.Directories[keptDir] = new() { DirId = keptDir, Path = "Gardé" };
        state.Directories[goneDir] = new() { DirId = goneDir, Path = "Parti" };
        Assert.Equal(2, state.ForgetMissing(root));
        Assert.Equal([kept], state.Items.Keys);
        Assert.Equal([keptDir], state.Directories.Keys);
    }
}
