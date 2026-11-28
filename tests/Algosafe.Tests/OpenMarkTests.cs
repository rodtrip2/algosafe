using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    [Fact]
    public void AFileOpenOnOneWorkstationIsShownOnTheOthers()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("Planning.txt", "v1");
        claire.Reconcile();
        marc.Reconcile();
        var id = _claireFolder.List().Single().FileId;

        cv.Files["Planning.txt"].InUse = true; // Claire l'a ouvert dans Word
        claire.Reconcile();
        marc.Reconcile();
        var mark = Assert.Single(marc.OpenElsewhere[id]);
        Assert.Equal(_claire.Sid, mark.Sid);
        Assert.Empty(marc.OpenedTogether);
        Assert.Empty(claire.OpenElsewhere); // sa propre marque n'est pas « ailleurs »

        // Les marques ne contiennent pas le nom du fichier.
        var files = Directory.GetFiles(Path.Combine(_dir, ".algosafe", "ouverts"));
        Assert.DoesNotContain(files, f => File.ReadAllText(f).Contains("Planning"));

        mv.Open(marc, "Planning.txt");
        mv.Files["Planning.txt"].InUse = true;
        marc.Reconcile();
        var together = Assert.Single(marc.OpenedTogether);
        Assert.Equal("Planning.txt", together.Name);
        claire.Reconcile();
        Assert.Equal(_marc.Sid, Assert.Single(Assert.Single(claire.OpenedTogether).Others).Sid);

        // Claire ferme : sa marque est retirée.
        cv.Files["Planning.txt"].InUse = false;
        claire.Reconcile();
        marc.Reconcile();
        Assert.Empty(marc.OpenedTogether);
        Assert.False(marc.OpenElsewhere.ContainsKey(id));
    }

    [Fact]
    public void ExpiredOrForgedOpenMarksAreIgnored()
    {
        var f = _claireFolder;
        var e = f.Write("a.txt", Text("a"), DateTimeOffset.UtcNow);
        var now = _clock.GetUtcNow();
        f.MarkOpen(e.FileId, now);
        Assert.Single(_marcFolder.OpenMarks(now));
        Assert.Empty(_marcFolder.OpenMarks(now + SecureFolder.OpenMarkLifetime + TimeSpan.FromSeconds(1)));

        // Une marque recopiée sous le nom de quelqu'un d'autre, ou pour un autre fichier, ne vérifie pas.
        var path = Directory.GetFiles(Path.Combine(_dir, ".algosafe", "ouverts")).Single();
        var json = File.ReadAllText(path);
        File.WriteAllText(path, json.Replace(e.FileId.ToString(), Guid.NewGuid().ToString()));
        Assert.Empty(_marcFolder.OpenMarks(now));
        File.WriteAllText(path, json.Replace(_claire.Sid, _marc.Sid));
        Assert.Empty(_marcFolder.OpenMarks(now));
    }

    [Fact]
    public void OpenMarksAreRenewedWhileTheFileStaysOpen()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("long.txt", "x");
        claire.Reconcile();
        cv.Files["long.txt"].InUse = true;
        claire.Reconcile();
        _clock.Advance(SecureFolder.OpenMarkLifetime - TimeSpan.FromMinutes(1));
        claire.Reconcile();
        _clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Single(_marcFolder.OpenMarks(_clock.GetUtcNow())); // toujours valide après la première durée de vie
    }
}
