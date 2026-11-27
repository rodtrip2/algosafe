using System.Text;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    [Fact]
    public void UnchangedFilesAreNotReadAgainOnTheShare()
    {
        var f = _claireFolder;
        f.CreateDirectory("Notes");
        for (int i = 0; i < 5; i++) f.Write($"Notes/Fiche {i}.txt", Text($"fiche {i}"), DateTimeOffset.UtcNow);
        f.Scan();
        int before = f.HeaderReads;

        f.Scan();
        f.Scan();
        Assert.Equal(before, f.HeaderReads); // rien de relu

        var e = f.List().First();
        f.Write(e.Name, Text("modifiée, même taille"), DateTimeOffset.UtcNow, e.FileId, e.VersionTag);
        f.Scan();
        Assert.Equal(e.VersionTag == f.Find(e.FileId)!.VersionTag, false); // la nouvelle version est bien vue
        Assert.True(f.HeaderReads - before <= 2, "seul l'en-tête du fichier changé est relu");
        var o = new MemoryStream();
        f.DecryptTo(e.FileId, o);
        Assert.Equal("modifiée, même taille", Encoding.UTF8.GetString(o.ToArray()));
    }

    [Fact]
    public void ASyncPassReadsTheShareOnceWhenNothingMoved()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        for (int i = 0; i < 10; i++) cv.UserWrites($"Fiche {i}.txt", $"fiche {i}");
        claire.Reconcile();
        claire.Reconcile();
        int before = _claireFolder.HeaderReads;
        claire.Reconcile();
        Assert.Equal(before, _claireFolder.HeaderReads);
    }
}
