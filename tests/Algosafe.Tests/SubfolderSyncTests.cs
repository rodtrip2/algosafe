using System.Text;
using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

/// <summary>Sous-dossiers et mode hors ligne.</summary>
public partial class SyncEngineTests
{
    private string[] ShareEntries() =>
        Directory.GetFileSystemEntries(_dir, "*", SearchOption.AllDirectories)
            .Where(p => !p.Contains(Path.DirectorySeparatorChar + FolderJournal.MetaDirectory)).Select(Path.GetFileName).ToArray()!;

    private int VersionCount() =>
        Directory.Exists(Path.Combine(_dir, ".algosafe", "versions"))
            ? Directory.GetFiles(Path.Combine(_dir, ".algosafe", "versions"), "*.sec", SearchOption.AllDirectories).Length : 0;

    [Fact]
    public void SubfoldersAreEncryptedAndAppearElsewhere()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserCreatesDir("Comptes rendus");
        cv.UserCreatesDir("Comptes rendus/2026");
        cv.UserWrites("Comptes rendus/2026/Janvier.txt", "réunion fictive");
        var actions = claire.Reconcile();
        Assert.Equal(2, actions.Count(a => a.Kind == SyncActionKind.Uploaded && a.Detail == "nouveau dossier"));
        Assert.DoesNotContain(ShareEntries(), n => n!.Contains("Comptes") || n.Contains("2026") || n.Contains("Janvier"));
        Assert.Equal(["Comptes rendus", "Comptes rendus/2026"], _claireFolder.ListDirectories().Select(d => d.Path));

        marc.Reconcile();
        Assert.True(mv.Dirs.ContainsKey("Comptes rendus/2026"));
        Assert.False(mv.Enumerate().Single().IsHydrated);
        mv.Open(marc, "Comptes rendus/2026/Janvier.txt");
        Assert.Equal("réunion fictive", mv.Text("Comptes rendus/2026/Janvier.txt"));
    }

    [Fact]
    public void RenamingASubfolderMovesNothingElse()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserCreatesDir("Projet");
        cv.UserWrites("Projet/a.txt", "a");
        cv.UserWrites("Projet/b.txt", "b");
        claire.Reconcile();
        marc.Reconcile();
        int versions = VersionCount();

        cv.MoveDirectory("Projet", "Projet 2027");
        Assert.Contains(claire.Reconcile(), a => a.Kind == SyncActionKind.Moved && a.Name == "Projet 2027");
        Assert.Equal(versions, VersionCount()); // aucun fichier rechiffré
        Assert.Equal(["Projet 2027/a.txt", "Projet 2027/b.txt"], _claireFolder.List().Select(e => e.Name).Order());

        Assert.Contains(marc.Reconcile(), a => a.Kind == SyncActionKind.Moved);
        Assert.True(mv.Dirs.ContainsKey("Projet 2027"));
        Assert.False(mv.Dirs.ContainsKey("Projet"));
        Assert.Equal(["Projet 2027/a.txt", "Projet 2027/b.txt"], mv.Files.Keys.Order());
        Assert.DoesNotContain(claire.Reconcile(), a => a.Kind is not SyncActionKind.Skipped);
        Assert.DoesNotContain(marc.Reconcile(), a => a.Kind is not SyncActionKind.Skipped);
    }

    [Fact]
    public void MovingAFileBetweenSubfoldersKeepsItsIdAndSignsTheNewLocation()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserCreatesDir("A");
        cv.UserCreatesDir("B");
        cv.UserWrites("A/note.txt", "contenu");
        claire.Reconcile();
        marc.Reconcile();
        var before = _claireFolder.List().Single();

        cv.Move("A/note.txt", "B/note.txt");
        claire.Reconcile();
        var e = _claireFolder.List().Single();
        Assert.Equal("B/note.txt", e.Name);
        Assert.Equal(before.FileId, e.FileId);
        Assert.NotEqual(before.VersionTag, e.VersionTag); // resigné pour son nouvel emplacement
        Assert.Empty(_claireFolder.ListVersions(e.FileId)); // un déplacement ne crée pas de version précédente

        marc.Reconcile();
        Assert.Equal(["B/note.txt"], mv.Files.Keys);
        mv.Open(marc, "B/note.txt");
        Assert.Equal("contenu", mv.Text("B/note.txt"));
    }

    [Fact]
    public void RenamingAFileInASubfolderKeepsItsId()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserCreatesDir("A");
        cv.UserWrites("A/brouillon.txt", "texte");
        claire.Reconcile();
        var id = _claireFolder.List().Single().FileId;
        cv.Move("A/brouillon.txt", "A/final.txt");
        claire.Reconcile();
        Assert.Equal(("A/final.txt", id), _claireFolder.List().Select(x => (x.Name, x.FileId)).Single());
        marc.Reconcile();
        Assert.Equal(["A/final.txt"], mv.Files.Keys);
    }

    [Fact]
    public void DeletingASubfolderPutsItInTheRecycleBin()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserCreatesDir("Vieux");
        cv.UserWrites("Vieux/x.txt", "x");
        cv.UserWrites("Garde.txt", "g");
        claire.Reconcile();
        marc.Reconcile();

        cv.RemoveDirectory("Vieux");
        Assert.Contains(claire.Reconcile(), a => a.Kind == SyncActionKind.DeletedRemote && a.Name == "Vieux");
        Assert.Equal(["Garde.txt"], _claireFolder.List().Select(e => e.Name));
        Assert.Single(Directory.GetDirectories(Path.Combine(_dir, ".algosafe", "corbeille")));

        marc.Reconcile();
        Assert.Empty(mv.Dirs);
        Assert.Equal(["Garde.txt"], mv.Files.Keys);
    }

    [Fact]
    public void SubfolderDeletedElsewhereKeepsLocalChanges()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserCreatesDir("Partagé");
        cv.UserWrites("Partagé/note.txt", "v1");
        claire.Reconcile();
        marc.Reconcile();
        mv.Open(marc, "Partagé/note.txt");
        mv.UserWrites("Partagé/note.txt", "v2 de Marc");

        cv.RemoveDirectory("Partagé");
        claire.Reconcile();
        marc.Reconcile();
        // Le travail de Marc n'est pas perdu : le dossier est recréé avec sa version.
        var e = _marcFolder.List().Single();
        Assert.Equal("Partagé/note.txt", e.Name);
        using var ms = new MemoryStream();
        _marcFolder.DecryptTo(e.FileId, ms);
        Assert.Equal("v2 de Marc", Encoding.UTF8.GetString(ms.ToArray()));
    }

    [Fact]
    public void BothRenamingTheSameSubfolderKeepsTheShareName()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserCreatesDir("Dossier");
        cv.UserWrites("Dossier/f.txt", "f");
        claire.Reconcile();
        marc.Reconcile();
        cv.MoveDirectory("Dossier", "Nom de Claire");
        mv.MoveDirectory("Dossier", "Nom de Marc");
        claire.Reconcile();
        marc.Reconcile();
        Assert.Equal(["Nom de Claire"], mv.Dirs.Keys);
        Assert.Equal(["Nom de Claire/f.txt"], mv.Files.Keys);
        Assert.Equal(["Nom de Claire"], _claireFolder.ListDirectories().Select(d => d.Path));
    }

    [Fact]
    public void ReaderCannotCreateSubfolders()
    {
        var lea = new User("S-1-5-21-1-1-1-1003");
        var journal = FolderJournal.Load(_dir);
        using (var ring = FolderKeys.Unlock(journal.Current, _claire.Protector))
            journal.Append(FolderKeys.AddMember(journal.Current, ring, lea.Sid, Role.Reader, lea.Key.PublicKey, _claire.Protector, _claire.Key));
        var leaFolder = new SecureFolder(_dir, FolderJournal.Load(_dir), FolderKeys.Unlock(FolderJournal.Load(_dir).Current, lea.Protector), lea.Key, lea.Sid);
        var (leaAgent, lv) = Agent(leaFolder, "Léa");
        lv.UserCreatesDir("Interdit");
        Assert.Contains(leaAgent.Reconcile(), a => a.Kind == SyncActionKind.Error && a.Name == "Interdit");
        Assert.Empty(_claireFolder.ListDirectories());
    }

    [Fact]
    public void OfflineFolderKeepsFilesDecrypted()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserCreatesDir("Sous");
        cv.UserWrites("Sous/a.txt", "a");
        cv.UserWrites("b.txt", "b");
        claire.Reconcile();

        marc.KeepOffline = true;
        marc.Reconcile();
        Assert.All(mv.Enumerate(), f => Assert.True(f.IsHydrated));
        _clock.Advance(TimeSpan.FromHours(5));
        Assert.DoesNotContain(marc.Reconcile(), a => a.Kind == SyncActionKind.Purged);

        // Nouvelle version sur le partage : téléchargée aussi.
        cv.Open(claire, "b.txt");
        cv.UserWrites("b.txt", "b2");
        claire.Reconcile();
        marc.Reconcile();
        Assert.Equal("b2", mv.Text("b.txt"));

        marc.KeepOffline = false;
        _clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(2, marc.Reconcile().Count(a => a.Kind == SyncActionKind.Purged));
    }

    private sealed class Reports : IProgress<Algosafe.Core.Text.WorkProgress>
    {
        public List<Algosafe.Core.Text.WorkProgress> All { get; } = [];
        public void Report(Algosafe.Core.Text.WorkProgress value) => All.Add(value);
    }

    [Fact]
    public void MakingAFolderAvailableOfflineReportsItsProgress()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserCreatesDir("Sous");
        cv.UserWrites("Sous/a.txt", "aaaa");
        cv.UserWrites("b.txt", "bb");
        claire.Reconcile();
        marc.Reconcile(); // espaces réservés seulement
        mv.Open(marc, "b.txt"); // déjà là : pas à télécharger

        var reports = new Reports();
        marc.OfflineProgress = reports;
        marc.KeepOffline = true;
        marc.Reconcile();
        Assert.All(mv.Enumerate(), f => Assert.True(f.IsHydrated));
        var first = reports.All[0];
        Assert.Equal(1, first.Items);
        Assert.True(first.Total > 0);
        Assert.Equal("Sous/a.txt", reports.All.First(r => r.Name.Length > 0).Name);
        var last = reports.All[^1];
        Assert.Equal(last.Total, last.Done);
        Assert.Equal(1, last.Items);

        // Rien de plus à télécharger : barre pleine tout de suite.
        reports.All.Clear();
        marc.Reconcile();
        Assert.Equal(0, reports.All[^1].Items);
    }

    [Fact]
    public void StoppingTheOfflineDownloadLeavesPlaceholders()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("a.txt", "a");
        cv.UserWrites("b.txt", "b");
        claire.Reconcile();
        marc.Reconcile();

        using var stop = new CancellationTokenSource();
        stop.Cancel();
        marc.OfflineCancel = stop.Token;
        marc.KeepOffline = true;
        Assert.DoesNotContain(marc.Reconcile(), a => a.Kind == SyncActionKind.Downloaded);
        Assert.All(mv.Enumerate(), f => Assert.False(f.IsHydrated));

        marc.OfflineCancel = default;
        Assert.Equal(2, marc.Reconcile().Count(a => a.Kind == SyncActionKind.Downloaded));
    }

    [Fact]
    public void PinnedFileIsKeptAndDownloaded()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("Toujours.txt", "t");
        claire.Reconcile();
        marc.Reconcile();
        mv.Files["Toujours.txt"].Pinned = true;
        marc.Reconcile();
        Assert.True(mv.Enumerate().Single().IsHydrated);
        _clock.Advance(TimeSpan.FromHours(3));
        Assert.DoesNotContain(marc.Reconcile(), a => a.Kind == SyncActionKind.Purged);
    }

    [Fact]
    public void CopiesArePurgedAfterSevenDaysOfflineExceptUnsentChanges()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("lu.txt", "lu");
        cv.UserWrites("modifié.txt", "v1");
        claire.Reconcile();
        marc.KeepOffline = true;
        marc.Reconcile();
        mv.UserWrites("modifié.txt", "v2 hors ligne");

        var actions = SyncEngine.PurgeOfflineCopies(mv, marc.State);
        Assert.Equal(["lu.txt"], actions.Where(a => a.Kind == SyncActionKind.Purged).Select(a => a.Name));
        Assert.Equal("v2 hors ligne", mv.Text("modifié.txt"));
    }

    [Fact]
    public void ConflictCopyStaysInItsSubfolder()
    {
        Assert.Equal("A/B/note (conflit Marc 2026-11-27 10h00).txt",
            SyncEngine.ConflictName("A/B/note.txt", "Marc", new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero)));
    }
}
