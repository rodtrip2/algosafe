using Algosafe.Core.Files;
using Algosafe.Core.Keys;

namespace Algosafe.Tests;

/// <summary>0.26.0 : copies en conflit laissées par un stockage en ligne (kDrive, Google Drive, OneDrive…).</summary>
public class CloudStorageTests
{
    [Theory]
    [InlineData("3f2a9c1e-5b7d-4e8a-9c21-7d4e5f6a8b90 (1).sec", "3f2a9c1e-5b7d-4e8a-9c21-7d4e5f6a8b90")]
    [InlineData("3f2a9c1e-5b7d-4e8a-9c21-7d4e5f6a8b90-PC-CLAIRE.sec", "3f2a9c1e-5b7d-4e8a-9c21-7d4e5f6a8b90")]
    [InlineData("3f2a9c1e-5b7d-4e8a-9c21-7d4e5f6a8b90 (conflicted copy 2026-12-05).sec", "3f2a9c1e-5b7d-4e8a-9c21-7d4e5f6a8b90")]
    [InlineData("000005 (1).json", "000005")]
    [InlineData("000005 (conflit Claire 2026-12-05).json", "000005")]
    public void ConflictCopiesAreRecognised(string name, string stem)
    {
        Assert.True(CloudStorage.IsProviderCopy(name, out var found));
        Assert.Equal(stem, found);
    }

    [Theory]
    [InlineData("3f2a9c1e-5b7d-4e8a-9c21-7d4e5f6a8b90.sec")]
    [InlineData("000005.json")]
    [InlineData("Planning.docx")]
    public void OrdinaryNamesAreNotCopies(string name) => Assert.False(CloudStorage.IsProviderCopy(name, out _));

    [Fact]
    public void JournalCopiesAreIgnoredThenSetAside()
    {
        using var claire = new User("S-1-5-21-1-1-1-1001");
        using var marc = new User("S-1-5-21-1-1-1-1002");
        var (record, ring) = FolderKeys.Create(claire.Protector, claire.Key, [TestData.Recovery.Public], "Compta");
        var folder = TestData.TempDir();
        var journal = FolderJournal.Create(folder, record);
        journal.Append(FolderKeys.AddMember(journal.Current, ring, marc.Sid, Role.Reader, marc.Key.PublicKey, claire.Protector, claire.Key));
        var dir = FolderJournal.JournalDirectory(folder);
        File.Copy(Path.Combine(dir, "000002.json"), Path.Combine(dir, "000002 (1).json"));

        Assert.Equal(2, FolderJournal.Load(folder).Entries.Count); // la copie ne casse plus le journal
        Assert.Equal(2, FolderJournal.CountOnDisk(folder));
        Assert.Single(FolderJournal.ProviderCopies(folder));
        Assert.Equal(journal.Current.Hash(), FolderJournal.LastHashOnDisk(folder));

        Assert.Equal(1, FolderJournal.SetAsideProviderCopies(folder));
        Assert.Empty(FolderJournal.ProviderCopies(folder));
        Assert.Single(Directory.GetDirectories(Path.Combine(folder, FolderJournal.MetaDirectory, "journal-ecarte")));
        ring.Dispose();
    }
}

public partial class SyncEngineTests
{
    [Fact]
    public void ProviderConflictCopiesBecomePreviousVersions()
    {
        var f = _claireFolder;
        var e = f.Write("a.txt", Text("v1"), DateTimeOffset.UtcNow);
        var copy = Path.Combine(Path.GetDirectoryName(e.SecPath)!, $"{e.FileId} (1).sec");
        File.Copy(e.SecPath, copy);
        f.Write("a.txt", Text("v2"), DateTimeOffset.UtcNow, e.FileId);

        var (_, files) = f.Scan();
        Assert.Single(files); // plus d'« identifiant en double » choisi au hasard : le vrai nom l'emporte
        Assert.Single(f.ProviderCopies);
        Assert.Equal(new[] { "a.txt" }, f.AdoptProviderCopies());
        Assert.False(File.Exists(copy));
        Assert.Equal(2, f.ListVersions(e.FileId).Count);

        // Le fichier n'existe plus que sous forme de copie : elle reprend le vrai nom.
        var lone = f.Write("b.txt", Text("b"), DateTimeOffset.UtcNow);
        var loneCopy = Path.Combine(Path.GetDirectoryName(lone.SecPath)!, $"{lone.FileId}-PC.sec");
        File.Move(lone.SecPath, loneCopy);
        f.Scan();
        Assert.Equal(new[] { "b.txt" }, f.AdoptProviderCopies());
        Assert.True(File.Exists(lone.SecPath));
        Assert.Equal(2, f.Scan().Files.Count);
    }
}
