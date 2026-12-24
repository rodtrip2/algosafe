using System.Text;
using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

// Poste éteint (ou agent arrêté) pendant l'enregistrement d'un fichier sur le partage.
public partial class SyncEngineTests
{
    /// <summary>
    /// Reproduit une coupure entre le rangement de l'ancienne version et la mise en place de la nouvelle : celle-ci,
    /// complète, reste dans <c>.algosafe/tmp</c> et le fichier n'est plus que dans les versions précédentes.
    /// </summary>
    private string CutDuringReplacement(Guid id, string newText, DateTimeOffset at)
    {
        var entry = _claireFolder.List().Single(e => e.FileId == id);
        _claireFolder.Write(entry.Name, new MemoryStream(Encoding.UTF8.GetBytes(newText)), at, id);
        var tmp = Path.Combine(_dir, ".algosafe", "tmp", $"{id}.{Guid.NewGuid():N}.tmp");
        File.Move(entry.SecPath, tmp);
        File.SetLastWriteTimeUtc(tmp, at.UtcDateTime);
        return tmp;
    }

    [Fact]
    public void ReplacementCutHalfwayIsFinishedByAnotherPc()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        _claireFolder.CreateDirectory("Sous");
        cv.CreateDirectory(_claireFolder.FindDirectory("Sous")!);
        cv.UserWrites("Sous/A.txt", "v1");
        claire.Reconcile();
        marc.Reconcile();
        var id = _claireFolder.List().Single().FileId;
        var tmp = CutDuringReplacement(id, "v2", _clock.GetUtcNow());
        Assert.Empty(_marcFolder.List());

        // Coupure toute récente : peut-être un autre poste entre les deux gestes. Rien n'est effacé chez Marc.
        marc.Reconcile();
        Assert.True(mv.Files.ContainsKey("Sous/A.txt"));
        Assert.True(File.Exists(tmp));

        _clock.Advance(SecureFolder.InterruptedWriteAge + TimeSpan.FromSeconds(1));
        marc.Reconcile();
        Assert.False(File.Exists(tmp));
        Assert.Equal(id, _marcFolder.List().Single().FileId);
        mv.Open(marc, "Sous/A.txt");
        Assert.Equal("v2", mv.Text("Sous/A.txt"));
        Assert.Single(_marcFolder.ListVersions(id)); // l'ancienne version reste dans l'historique
    }

    [Fact]
    public void CutPcRestartsWithoutConflictCopyNorNewIdentifier()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("A.txt", "v1");
        claire.Reconcile();
        var id = _claireFolder.List().Single().FileId;
        _clock.Advance(TimeSpan.FromMinutes(1));
        cv.UserWrites("A.txt", "v2");
        CutDuringReplacement(id, "v2", _clock.GetUtcNow());
        claire.Reconcile(); // trop tôt : rien ne bouge
        Assert.Empty(_claireFolder.List());
        _clock.Advance(TimeSpan.FromMinutes(1));
        var actions = claire.Reconcile();
        Assert.DoesNotContain(actions, a => a.Kind == SyncActionKind.Conflict);
        Assert.Equal(id, _claireFolder.List().Single().FileId);
        Assert.Equal(["A.txt"], cv.Files.Keys);
        Assert.DoesNotContain(claire.Reconcile(), a => a.Kind != SyncActionKind.Skipped);
    }

    [Fact]
    public void TruncatedOrDeletedReplacementIsNotRevived()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("A.txt", "v1");
        cv.UserWrites("B.txt", "b1");
        claire.Reconcile();
        var a = _claireFolder.List().Single(e => e.Name == "A.txt").FileId;
        var b = _claireFolder.List().Single(e => e.Name == "B.txt").FileId;
        _claireFolder.Write("B.txt", new MemoryStream("b2"u8.ToArray()), _clock.GetUtcNow(), b);
        var ta = CutDuringReplacement(a, "v2", _clock.GetUtcNow());
        using (var s = new FileStream(ta, FileMode.Open)) s.SetLength(s.Length - 5);
        // B : supprimé normalement alors qu'une préparation complète traîne encore.
        var tb = Path.Combine(_dir, ".algosafe", "tmp", $"{b}.{Guid.NewGuid():N}.tmp");
        File.Copy(_claireFolder.Locate(b)!, tb);
        _claireFolder.Delete(b);
        var later = _clock.GetUtcNow() + TimeSpan.FromHours(1);
        Assert.Equal(0, _claireFolder.FinishInterruptedWrites([a], later));
        Assert.DoesNotContain(a, _claireFolder.Busy);
        _clock.Advance(TimeSpan.FromHours(1));
        File.SetLastWriteTimeUtc(tb, _clock.GetUtcNow().UtcDateTime.AddHours(-1));
        claire.Reconcile();
        Assert.DoesNotContain(_claireFolder.List(), e => e.FileId == b);
    }

    [Fact]
    public void SubfolderIsNotCreatedTwiceInAFolderNotReadYet()
    {
        var id = _claireFolder.CreateDirectory("Notes").DirId;
        Assert.Equal(id, _marcFolder.CreateDirectory("Notes").DirId); // jamais parcouru par Marc
    }
}
