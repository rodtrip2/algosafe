using System.Text;
using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

// Revue avant publication du 22/12 : situations où un passage pouvait supprimer, écraser ou dédoubler un fichier.
public partial class SyncEngineTests
{
    /// <summary>L'application a remplacé l'espace réservé par un fichier ordinaire de même nom (l'identifiant est perdu).</summary>
    private void ReplacedByPlainFile(FakeLocalView view, string name, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        view.Files[name] = new FakeLocalView.Entry { Id = null, Content = bytes, Length = bytes.Length, LastWrite = _clock.GetUtcNow() };
    }

    [Fact]
    public void ManyFilesReplacedByPlainOnesAreHeldToo()
    {
        // Beaucoup de rançongiciels écrivent un nouveau fichier puis effacent l'ancien, au lieu de modifier sur place.
        var (claire, cv) = Agent(_claireFolder, "Claire");
        for (int i = 0; i < 12; i++) cv.UserWrites($"Fiche {i}.txt", $"contenu {i}");
        claire.Reconcile();
        _clock.Advance(TimeSpan.FromMinutes(1));
        for (int i = 0; i < 12; i++) ReplacedByPlainFile(cv, $"Fiche {i}.txt", $"illisible {i}");
        var actions = claire.Reconcile();
        Assert.Equal(12, claire.HeldModifications);
        Assert.DoesNotContain(actions, a => a.Kind == SyncActionKind.Uploaded);
    }

    [Fact]
    public void FileEditedDuringThePassIsNotOverwrittenByTheShareVersion()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("A.txt", "a1");
        cv.UserWrites("B.txt", "b1");
        claire.Reconcile();
        // Le poste de Marc traite les fichiers dans l'ordre où il les a découverts, qui dépend de leurs identifiants.
        var names = _marcFolder.List().Select(e => e.Name).ToList();
        var (first, second) = (names[0], names[1]);
        marc.Reconcile();
        mv.Open(marc, first);
        mv.Open(marc, second);
        marc.Reconcile();
        cv.UserWrites(second, "b2 de Claire");
        claire.Reconcile();
        _clock.Advance(TimeSpan.FromMinutes(1));
        mv.UserWrites(first, "a2 de Marc");
        // Marc enregistre le second pendant que le passage envoie le premier (gros fichier) : la liste des fichiers a déjà été lue.
        int reads = 0;
        mv.BeforeRead = n => { if (n == first && ++reads == 2) { _clock.Advance(TimeSpan.FromSeconds(5)); mv.UserWrites(second, "b2 de Marc"); } };
        marc.Reconcile();
        mv.BeforeRead = null;
        Assert.Equal(2, reads);
        marc.Reconcile();
        foreach (var f in mv.Files.Where(f => f.Value.Content is null).Select(f => f.Key).ToList()) mv.Open(marc, f);
        Assert.Contains(mv.Files.Keys, n => mv.Text(n) == "b2 de Marc");
        Assert.Contains(mv.Files.Keys, n => mv.Text(n) == "b2 de Claire");
    }

    [Fact]
    public void FileAbsentOnlyWhileItIsBeingSavedIsNotDeletedForEveryone()
    {
        // Word enregistre en renommant l'original puis en posant le nouveau fichier : le nom est absent un instant.
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("A.txt", "a1");
        cv.UserWrites("B.txt", "b1");
        claire.Reconcile();
        var id = _claireFolder.List().Single(e => e.Name == "B.txt").FileId;
        _clock.Advance(TimeSpan.FromMinutes(1));
        cv.UserWrites("A.txt", "a2");
        cv.Files.Remove("B.txt");
        int reads = 0;
        cv.BeforeRead = n => { if (n == "A.txt" && ++reads == 2) ReplacedByPlainFile(cv, "B.txt", "b2"); };
        claire.Reconcile();
        cv.BeforeRead = null;
        claire.Reconcile();
        Assert.Empty(_claireFolder.ListTrash());
        Assert.Equal(id, _claireFolder.List().Single(e => e.Name == "B.txt").FileId);
    }

    [Fact]
    public void FileBeingReplacedOnTheShareIsNotTakenForLost()
    {
        // Un autre poste enregistre : l'ancienne version rejoint l'historique, puis la nouvelle prend sa place. Un passage
        // qui lit le partage entre les deux ne voit pas le fichier.
        var (first, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("A.txt", "a1");
        first.Reconcile();
        var state = Path.Combine(_dir, "etat-claire.json");
        first.SaveState(state);
        var sec = _claireFolder.List().Single().SecPath;
        int waits = 0;
        var claire = new SyncEngine(_claireFolder, cv, SyncState.Load(state), "Claire", _clock)
        {
            RecheckWait = () => { waits++; File.Move(sec + ".ailleurs", sec); },
        };
        File.Move(sec, sec + ".ailleurs");
        claire.Reconcile();
        claire.Reconcile();
        Assert.Equal(1, waits); // rien ne manque ensuite : pas d'attente à chaque passage
        Assert.Single(_claireFolder.List());
        Assert.Equal(["A.txt"], cv.Files.Keys);
    }

    [Fact]
    public void RollbackPutsNestedDeletedFoldersBackInTheirPlace()
    {
        using var f = ClaireFolder();
        f.CreateDirectory("P");
        f.CreateDirectory("P/C");
        f.Write("P/C/x.txt", new MemoryStream("x"u8.ToArray()), DateTimeOffset.UtcNow);
        Thread.Sleep(30);
        var at = DateTimeOffset.UtcNow;
        Thread.Sleep(30);
        f.DeleteDirectory(f.FindDirectory("P/C")!.DirId); // le sous-dossier d'abord, puis son parent
        Thread.Sleep(30);
        f.DeleteDirectory(f.FindDirectory("P")!.DirId);
        Assert.Empty(FolderRollback.Apply(f, FolderRollback.Plan(f, at)));
        Assert.Equal("P/C/x.txt", f.List().Single().Name);
    }

    private SecureFolder ClaireFolder() =>
        new(_dir, _claireFolder.Journal, FolderKeys.Unlock(_claireFolder.Journal.Current, _claire.Protector), _claire.Key, _claire.Sid);

    [Fact]
    public void OldVersionThatCannotBeDeletedDoesNotPreventSaving()
    {
        using var f = ClaireFolder();
        var id = f.Write("A.txt", Text("v0"), DateTimeOffset.UtcNow).FileId;
        for (int i = 0; i < 12; i++) f.Write("A.txt", Text("v"), DateTimeOffset.UtcNow, id);
        var dir = Path.Combine(_dir, ".algosafe", "versions", id.ToString());
        var recent = Directory.GetFiles(dir, "2*.sec").Order().Last();
        var old = Enumerable.Range(1, 12).Select(i => Path.Combine(dir, $"201001{i:00}000000000.sec")).ToList();
        foreach (var o in old) File.Copy(recent, o);
        // Tenue par la sauvegarde du serveur : sous Windows, son effacement est refusé.
        using (new FileStream(old[0], FileMode.Open, FileAccess.Read, FileShare.Read))
            f.Write("A.txt", Text("dernière"), DateTimeOffset.UtcNow, id);
        Assert.Equal(id, f.List().Single().FileId);
        Assert.False(File.Exists(old[1]));
        f.Write("A.txt", Text("suivante"), DateTimeOffset.UtcNow, id);
        Assert.False(File.Exists(old[0]));
    }

    [Fact]
    public void PreviousVersionComesBackWhenTheNewOneCannotBePutInPlace()
    {
        using var f = ClaireFolder();
        var id = f.Write("A.txt", Text("v1"), DateTimeOffset.UtcNow).FileId;
        var sub = f.CreateDirectory("D");
        var obstacle = Path.Combine(_dir, sub.DirId.ToString(), $"{id}.sec");
        Directory.CreateDirectory(obstacle);
        Assert.ThrowsAny<Exception>(() => f.WriteFrom(id, "D/A.txt", id));
        Directory.Delete(obstacle);
        Assert.Equal("A.txt", f.List().Single().Name);
        using var ms = new MemoryStream();
        f.DecryptTo(id, ms);
        Assert.Equal("v1", Encoding.UTF8.GetString(ms.ToArray()));
    }

    [Fact]
    public void FileHeldOnTheShareDoesNotStopTheOthers()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("A.txt", "a1");
        cv.UserWrites("B.txt", "b1");
        claire.Reconcile();
        var sec = _claireFolder.List().Single(e => e.Name == "A.txt").SecPath;
        File.SetLastWriteTimeUtc(sec, File.GetLastWriteTimeUtc(sec).AddSeconds(-30)); // en-tête à relire
        cv.UserWrites("C.txt", "c1");
        using (new FileStream(sec, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var actions = claire.Reconcile();
            Assert.Contains(actions, a => a.Kind == SyncActionKind.Uploaded && a.Name == "C.txt");
            Assert.DoesNotContain(actions, a => a.Kind == SyncActionKind.Error);
        }
        claire.Reconcile();
        Assert.Equal(["A.txt", "B.txt", "C.txt"], _claireFolder.List().Select(e => e.Name).Order());
        Assert.Equal(["A.txt", "B.txt", "C.txt"], cv.Files.Keys.Order());
    }

    [Fact]
    public void FolderUnreadableForAMomentIsNotDeletedForEveryone()
    {
        // Antivirus, droits modifiés : Windows ne dit plus à quel dossier du partage correspond ce sous-dossier.
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserCreatesDir("Notes");
        cv.UserWrites("Notes/n.txt", "note");
        claire.Reconcile();
        var dir = _claireFolder.ListDirectories().Single().DirId;
        cv.Blocked.Add("Notes");
        claire.Reconcile();
        Assert.Empty(_claireFolder.ListTrash());
        Assert.Equal(dir, _claireFolder.ListDirectories().Single().DirId);
        cv.Blocked.Clear();
        Assert.Empty(claire.Reconcile());
        Assert.Equal(["Notes/n.txt"], cv.Files.Keys);
    }

    [Fact]
    public void FolderReallyDeletedStillGoesToTheRecycleBin()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserCreatesDir("Notes");
        cv.UserWrites("Notes/n.txt", "note");
        claire.Reconcile();
        cv.Files.Remove("Notes/n.txt");
        cv.Dirs.Remove("Notes");
        claire.Reconcile();
        Assert.Empty(_claireFolder.List());
        Assert.NotEmpty(_claireFolder.ListTrash());
    }

    [Fact]
    public void NameTakenOverByAnotherFileStillDeletesTheOldOne()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("A.txt", "a");
        cv.UserWrites("B.txt", "b");
        claire.Reconcile();
        cv.Files.Remove("A.txt");
        cv.Files["A.txt"] = cv.Files["B.txt"];
        cv.Files.Remove("B.txt");
        for (int i = 0; i < 3; i++) claire.Reconcile();
        Assert.Single(_claireFolder.List());
        Assert.Single(_claireFolder.ListTrash());
        Assert.Equal("b", cv.Text("A.txt"));
    }

    [Fact]
    public void MissingStateStartsAfreshInsteadOfTakingFilesForDeleted()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("A.txt", "a1");
        claire.Reconcile();
        var path = Path.Combine(_dir, "etat.json");
        claire.SaveState(path);
        File.Move(path, path + ".bak"); // état effacé, copie de secours restée là
        var empty = new FakeLocalView { Now = () => _clock.GetUtcNow() }; // copie locale vide
        new SyncEngine(_claireFolder, empty, SyncState.Load(path), "Claire", _clock).Reconcile();
        Assert.Empty(_claireFolder.ListTrash());
        Assert.Equal(["A.txt"], empty.Files.Keys);
    }
}
