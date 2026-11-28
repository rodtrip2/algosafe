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
        AgeShareFiles();
        f.Scan();
        int before = f.HeaderReads;

        f.Scan();
        f.Scan();
        Assert.Equal(before, f.HeaderReads); // rien de relu

        var e = f.List().First();
        var sec = f.Write(e.Name, Text("modifiée, même taille"), DateTimeOffset.UtcNow, e.FileId, e.VersionTag).SecPath;
        File.SetLastWriteTimeUtc(sec, File.GetLastWriteTimeUtc(sec).AddMinutes(-1));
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
        AgeShareFiles();
        claire.Reconcile();
        int before = _claireFolder.HeaderReads;
        claire.Reconcile();
        Assert.Equal(before, _claireFolder.HeaderReads);
    }

    [Fact]
    public void AFileRewrittenWithinTheSameClockTickIsReadAgain()
    {
        var f = _claireFolder;
        var e = f.Write("Protocole.txt", Text("version valide"), DateTimeOffset.UtcNow);
        var written = File.GetLastWriteTimeUtc(e.SecPath);
        f.Scan();
        // Réécrit sur place avec la même taille, et la même date (même intervalle d'horloge du système de fichiers).
        var bytes = File.ReadAllBytes(e.SecPath); bytes[80] ^= 0x55; File.WriteAllBytes(e.SecPath, bytes);
        File.SetLastWriteTimeUtc(e.SecPath, written);
        var errors = new List<string>();
        Assert.Empty(f.List(errors));
        Assert.Single(errors);
    }

    /// <summary>Fichiers écrits il y a plus de 2 s : seuls ceux-là sont mis en cache.</summary>
    private void AgeShareFiles()
    {
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddMinutes(-1));
    }
}
