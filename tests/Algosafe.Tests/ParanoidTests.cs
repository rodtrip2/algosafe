using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    [Fact]
    public void ParanoidModeKeepsNoPlainCopyEvenOfflineOrPinned()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("a.txt", "a");
        cv.UserWrites("Toujours.txt", "t");
        claire.Reconcile();

        marc.KeepOffline = true;
        marc.Paranoid = true;
        marc.Reconcile();
        Assert.All(mv.Enumerate(), f => Assert.False(f.IsHydrated)); // rien de déchiffré d'avance

        mv.Files["Toujours.txt"].Pinned = true;
        mv.Open(marc, "Toujours.txt");
        mv.Open(marc, "a.txt");
        mv.Files["a.txt"].InUse = true;
        marc.Reconcile();
        _clock.Advance(SyncEngine.ParanoidPurgeDelay - TimeSpan.FromSeconds(1));
        Assert.DoesNotContain(marc.Reconcile(), a => a.Kind == SyncActionKind.Purged);

        _clock.Advance(TimeSpan.FromSeconds(2));
        var purged = marc.Reconcile().Where(a => a.Kind == SyncActionKind.Purged).Select(a => a.Name).ToList();
        Assert.Equal(["Toujours.txt"], purged); // effacé même « toujours conservé » ; a.txt est encore ouvert

        mv.Files["a.txt"].InUse = false;
        _clock.Advance(SyncEngine.ParanoidPurgeDelay);
        Assert.Contains(marc.Reconcile(), a => a.Kind == SyncActionKind.Purged && a.Name == "a.txt");
    }

    [Fact]
    public void ParanoidModeStillSendsChangesBeforeErasing()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("note.txt", "v1");
        claire.Reconcile();
        marc.Paranoid = true;
        marc.Reconcile();
        mv.Open(marc, "note.txt");
        mv.UserWrites("note.txt", "v2");
        _clock.Advance(TimeSpan.FromMinutes(10));
        var actions = marc.Reconcile();
        Assert.Contains(actions, a => a.Kind == SyncActionKind.Uploaded);
        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Contains(marc.Reconcile(), a => a.Kind == SyncActionKind.Purged);
        var o = new MemoryStream();
        _claireFolder.DecryptTo(_claireFolder.List().Single().FileId, o);
        Assert.Equal("v2", System.Text.Encoding.UTF8.GetString(o.ToArray()));
    }

    [Fact]
    public void OfflinePlainCopiesAreErasedOnceClosedInParanoidMode()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("lu.txt", "lu");
        cv.UserWrites("ouvert.txt", "o");
        cv.UserWrites("modifié.txt", "v1");
        claire.Reconcile();
        marc.Reconcile();
        foreach (var n in new[] { "lu.txt", "ouvert.txt", "modifié.txt" }) mv.Open(marc, n);
        marc.Reconcile();
        mv.Files["ouvert.txt"].InUse = true;
        mv.UserWrites("modifié.txt", "v2 hors ligne");

        var now = _clock.GetUtcNow();
        Assert.Empty(SyncEngine.PurgeOfflineCopies(mv, marc.State, SyncEngine.ParanoidPurgeDelay, now, "mode parano"));
        var actions = SyncEngine.PurgeOfflineCopies(mv, marc.State, SyncEngine.ParanoidPurgeDelay, now + TimeSpan.FromMinutes(3), "mode parano");
        Assert.Equal(["lu.txt"], actions.Select(a => a.Name));
        Assert.Equal("v2 hors ligne", mv.Text("modifié.txt"));
    }

    [Fact]
    public void TheEncryptedMirrorOpensWithoutTheShare()
    {
        var f = _claireFolder;
        f.CreateDirectory("Sous");
        var a = f.Write("Sous/a.txt", Text("contenu a"), DateTimeOffset.UtcNow);
        var b = f.Write("b.txt", Text("contenu b"), DateTimeOffset.UtcNow);
        var mirror = TestData.TempDir();

        var (copied, removed) = EncryptedMirror.Refresh(_dir, mirror);
        Assert.True(copied >= 4); // journal, 2 fichiers, 1 en-tête de sous-dossier
        Assert.Equal(0, removed);
        Assert.Equal((0, 0), EncryptedMirror.Refresh(_dir, mirror)); // rien de changé

        // Aucun nom en clair dans la copie.
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(mirror, "*", SearchOption.AllDirectories), p => p.Contains("Sous") || p.Contains(".txt"));

        // Sans partage : Marc ouvre la copie en lecture seule.
        var journal = SecureFolder.LoadJournal(mirror, null);
        using var offline = new SecureFolder(mirror, journal, FolderKeys.Unlock(journal.Current, _marc.Protector), null, _marc.Sid);
        Assert.Equal(["b.txt", "Sous/a.txt"], offline.List().Select(e => e.Name).Order());
        Assert.False(offline.CanWrite);
        var o = new MemoryStream();
        offline.DecryptTo(a.FileId, o);
        Assert.Equal("contenu a", System.Text.Encoding.UTF8.GetString(o.ToArray()));

        // Fichier supprimé et nouvelle version sur le partage : la copie suit.
        f.Delete(b.FileId);
        f.Write("Sous/a.txt", Text("contenu a, version 2"), DateTimeOffset.UtcNow, a.FileId, f.Find(a.FileId)!.VersionTag);
        (copied, removed) = EncryptedMirror.Refresh(_dir, mirror);
        Assert.Equal(1, copied);
        Assert.Equal(1, removed);
        var journal2 = SecureFolder.LoadJournal(mirror, null);
        using var offline2 = new SecureFolder(mirror, journal2, FolderKeys.Unlock(journal2.Current, _marc.Protector), null, _marc.Sid);
        Assert.Equal(["Sous/a.txt"], offline2.List().Select(e => e.Name));
        Assert.DoesNotContain(Directory.EnumerateDirectories(Path.Combine(mirror, FolderJournal.MetaDirectory)), d => !d.EndsWith("journal"));

        Assert.True(EncryptedMirror.Delete(mirror));
        Assert.False(Directory.Exists(mirror));
    }
}
