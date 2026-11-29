using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    [Fact]
    public void TheActivityLogTellsWhoDidWhatWithoutShowingNames()
    {
        var f = _claireFolder;
        var since = DateTimeOffset.UtcNow.AddMinutes(-1);
        f.CreateDirectory("Protocoles");
        var a = f.Write("Protocoles/Sepsis.txt", Text("v1"), DateTimeOffset.UtcNow);
        a = f.Write("Protocoles/Sepsis.txt", Text("v2"), DateTimeOffset.UtcNow, a.FileId, a.VersionTag);
        f.CreateDirectory("Archives");
        f.Move(a.FileId, "Archives/Sepsis.txt");
        f.RestoreVersion(a.FileId, f.ListVersions(a.FileId).Last());
        f.Delete(a.FileId);
        f.RestoreFromTrash(f.ListTrash().Single());
        var dir = f.FindDirectory("Protocoles")!;
        f.MoveDirectory(dir.DirId, "Anciens protocoles");
        f.DeleteDirectory(f.FindDirectory("Anciens protocoles")!.DirId);

        var rejected = new List<string>();
        var log = _marcFolder.ReadActivity(since, rejected);
        Assert.Empty(rejected);
        Assert.All(log, e => Assert.Equal(_claire.Sid, e.Sid));
        Assert.Equal(new[]
        {
            ActivityKind.FolderCreated, ActivityKind.Created, ActivityKind.Modified, ActivityKind.FolderCreated, ActivityKind.Moved,
            ActivityKind.VersionRestored, ActivityKind.Deleted, ActivityKind.Restored, ActivityKind.FolderMoved, ActivityKind.FolderDeleted,
        }, log.OrderBy(e => e.At).Select(e => e.Kind)); // une restauration = un seul événement
        Assert.Contains(log, e => e.Kind == ActivityKind.Moved && e.From == "Protocoles/Sepsis.txt" && e.Path == "Archives/Sepsis.txt");
        Assert.Contains("a déplacé « Protocoles/Sepsis.txt » vers « Archives/Sepsis.txt »", log.Select(e => e.Describe()));

        // Rien en clair sur le partage.
        foreach (var file in Directory.EnumerateFiles(Path.Combine(_dir, ".algosafe", "activite"), "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("Sepsis", File.ReadAllText(file));
    }

    [Fact]
    public void OpeningAFileIsLoggedAndForgedEventsAreRejected()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("Planning.txt", "x");
        claire.Reconcile();
        marc.Reconcile();
        mv.Open(marc, "Planning.txt");
        var log = _claireFolder.ReadActivity(DateTimeOffset.MinValue);
        Assert.Contains(log, e => e.Kind == ActivityKind.Opened && e.Sid == _marc.Sid && e.Path == "Planning.txt");

        // Un événement recopié sous le nom de quelqu'un d'autre ne vérifie pas.
        var file = Directory.EnumerateFiles(Path.Combine(_dir, ".algosafe", "activite"), "*.json", SearchOption.AllDirectories)
            .First(p => File.ReadAllText(p).Contains(_claire.Sid));
        File.WriteAllText(file, File.ReadAllText(file).Replace(_claire.Sid, _marc.Sid));
        var rejected = new List<string>();
        _claireFolder.ReadActivity(DateTimeOffset.MinValue, rejected);
        Assert.Single(rejected);
    }

    [Fact]
    public void OldActivityMonthsArePurged()
    {
        var f = _claireFolder;
        f.LogActivity(ActivityKind.Opened, Guid.NewGuid(), "ancien.txt", at: new DateTimeOffset(2024, 1, 15, 0, 0, 0, TimeSpan.Zero));
        f.LogActivity(ActivityKind.Opened, Guid.NewGuid(), "recent.txt", at: new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(1, f.PurgeActivity(SecureFolder.ActivityRetention, new DateTimeOffset(2026, 11, 28, 0, 0, 0, TimeSpan.Zero)));
        Assert.Equal(["recent.txt"], f.ReadActivity(DateTimeOffset.MinValue).Select(e => e.Path));
    }
}

public partial class SyncEngineTests
{
    [Fact]
    public void AReadByTheAgentItselfIsNotLoggedAsAnOpening()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("a.txt", "a");
        claire.Reconcile();
        var id = cv.Files["a.txt"].Id!.Value;
        var since = DateTimeOffset.MinValue; // horloge des essais
        claire.Hydrate(id, new MemoryStream(), logOpened: false); // remise hors ligne par l'agent
        Assert.DoesNotContain(_marcFolder.ReadActivity(since), e => e.Kind == ActivityKind.Opened);
        claire.Hydrate(id, new MemoryStream());
        Assert.Contains(_marcFolder.ReadActivity(since), e => e.Kind == ActivityKind.Opened && e.Path == "a.txt");
    }
}
