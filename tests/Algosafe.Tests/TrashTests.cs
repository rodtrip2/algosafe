using System.Text;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    private static MemoryStream Text(string s) => new(Encoding.UTF8.GetBytes(s));

    [Fact]
    public void DeletedFileComesBackToItsSubfolder()
    {
        var f = _claireFolder;
        f.CreateDirectory("Notes");
        var e = f.Write("Notes/Compte rendu.txt", Text("contenu"), DateTimeOffset.UtcNow);
        f.Delete(e.FileId);

        var item = Assert.Single(f.ListTrash());
        Assert.False(item.IsDirectory);
        Assert.Equal("Compte rendu.txt", item.Name);
        Assert.Equal(_claire.Sid, item.DeletedBy);

        Assert.Equal("Notes/Compte rendu.txt", f.RestoreFromTrash(item));
        Assert.Empty(f.ListTrash());
        var back = Assert.Single(f.List());
        Assert.Equal(e.FileId, back.FileId);
        Assert.Equal("Notes/Compte rendu.txt", back.Name);
    }

    [Fact]
    public void RestoredFileGetsANewNameWhenTheOldOneIsTaken()
    {
        var f = _claireFolder;
        var e = f.Write("Planning.txt", Text("ancien"), DateTimeOffset.UtcNow);
        f.Delete(e.FileId);
        f.Write("Planning.txt", Text("nouveau"), DateTimeOffset.UtcNow);

        Assert.Equal("Planning (restauré).txt", f.RestoreFromTrash(f.ListTrash().Single()));
        var restored = f.List().Single(x => x.Name == "Planning (restauré).txt");
        Assert.Equal(e.FileId, restored.FileId);
        var plain = new MemoryStream();
        f.DecryptTo(restored.FileId, plain);
        Assert.Equal("ancien", Encoding.UTF8.GetString(plain.ToArray()));
    }

    [Fact]
    public void DeletedSubfolderComesBackWithItsContent()
    {
        var f = _claireFolder;
        var d = f.CreateDirectory("Archives");
        f.Write("Archives/a.txt", Text("a"), DateTimeOffset.UtcNow);
        f.Write("Archives/b.txt", Text("b"), DateTimeOffset.UtcNow);
        f.DeleteDirectory(d.DirId);
        Assert.Empty(f.List());

        var item = Assert.Single(f.ListTrash());
        Assert.True(item.IsDirectory);
        Assert.Equal(2, item.Files);
        f.RestoreFromTrash(item);
        Assert.Equal(["Archives/a.txt", "Archives/b.txt"], f.List().Select(x => x.Name).Order(StringComparer.Ordinal).ToArray());

        // Un sous-dossier du même nom existe déjà : refusé, rien ne bouge.
        f.DeleteDirectory(f.FindDirectory("Archives")!.DirId);
        f.CreateDirectory("Archives");
        Assert.Throws<InvalidOperationException>(() => f.RestoreFromTrash(f.ListTrash().Single()));
        Assert.Single(f.ListTrash());
    }

    [Fact]
    public void OtherAgentsSeeTheRestoredFile()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("Fiche.txt", "fiche");
        claire.Reconcile();
        marc.Reconcile();
        mv.Files.Remove("Fiche.txt");
        marc.Reconcile();
        claire.Reconcile();
        Assert.False(cv.Files.ContainsKey("Fiche.txt"));

        _claireFolder.RestoreFromTrash(_claireFolder.ListTrash().Single());
        claire.Reconcile();
        marc.Reconcile();
        Assert.True(cv.Files.ContainsKey("Fiche.txt"));
        Assert.True(mv.Files.ContainsKey("Fiche.txt"));
    }

    [Fact]
    public void TrashIsEmptiedAfterTheRetentionPeriod()
    {
        var f = _claireFolder;
        f.Delete(f.Write("Vieux.txt", Text("v"), DateTimeOffset.UtcNow).FileId);
        f.Delete(f.Write("Recent.txt", Text("r"), DateTimeOffset.UtcNow).FileId);
        Assert.Equal(0, f.PurgeTrash(SecureFolder.DefaultTrashRetention));
        Assert.Equal(2, f.PurgeTrash(SecureFolder.DefaultTrashRetention, DateTimeOffset.UtcNow.AddDays(91)));
        Assert.Empty(f.ListTrash());
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(f.Path, ".algosafe", "corbeille")));
    }
}
