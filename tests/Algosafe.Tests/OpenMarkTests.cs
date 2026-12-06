using Algosafe.Core.Keys;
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

    [Fact]
    public void TheSameAccountOnTwoPcsSeesItsOtherPcAndKeepsItsMark()
    {
        // Claire est connectée sur deux PC : deux agents, même compte, repères de poste différents.
        _claireFolder.Pc = WorkstationTag.New();
        var claire2Folder = new SecureFolder(_dir, FolderJournal.Load(_dir), FolderKeys.Unlock(_claireFolder.Journal.Current, _claire.Protector), _claire.Key, _claire.Sid)
            { Pc = WorkstationTag.New() };
        var (pc1, v1) = Agent(_claireFolder, "Claire");
        var (pc2, v2) = Agent(claire2Folder, "Claire");
        v1.UserWrites("Planning.txt", "v1");
        pc1.Reconcile();
        pc2.Reconcile();
        var id = _claireFolder.List().Single().FileId;

        v1.Files["Planning.txt"].InUse = true;
        pc1.Reconcile();
        pc2.Reconcile(); // le 2e PC n'a pas le fichier ouvert : il ne doit pas retirer la marque du 1er
        pc1.Reconcile();
        var mark = Assert.Single(pc2.OpenElsewhere[id]);
        Assert.Equal(_claire.Sid, mark.Sid);
        Assert.Equal(_claireFolder.Pc, mark.Pc);
        Assert.Empty(pc1.OpenElsewhere);

        v2.Open(pc2, "Planning.txt");
        v2.Files["Planning.txt"].InUse = true;
        pc2.Reconcile();
        pc1.Reconcile();
        Assert.Single(pc1.OpenedTogether);
        Assert.Single(pc2.OpenedTogether);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_dir, ".algosafe", "ouverts"), "*.json").Length);

        // Le repère du poste est signé : changé à la main, la marque est ignorée.
        var path = Directory.GetFiles(Path.Combine(_dir, ".algosafe", "ouverts"), $"*_{_claireFolder.Pc}.json").Single();
        File.WriteAllText(path, File.ReadAllText(path).Replace(_claireFolder.Pc, claire2Folder.Pc));
        Assert.Single(_marcFolder.OpenMarks(_clock.GetUtcNow()));
    }

    [Fact]
    public void MarksOfOlderAgentsWithoutAPcTagAreStillRead()
    {
        var e = _claireFolder.Write("a.txt", Text("a"), DateTimeOffset.UtcNow);
        var now = _clock.GetUtcNow();
        long at = now.ToUnixTimeMilliseconds();
        var bytes = Algosafe.Core.Crypto.Primitives.Concat("ALGS-ouvert-v1"u8.ToArray(), e.FileId.ToByteArray(), System.Text.Encoding.UTF8.GetBytes(_claire.Sid),
            Algosafe.Core.Crypto.Primitives.UInt32BE((uint)(at >> 32)), Algosafe.Core.Crypto.Primitives.UInt32BE((uint)at));
        var dir = Path.Combine(_dir, ".algosafe", "ouverts");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"{e.FileId}_{_claire.Sid}.json"), System.Text.Json.JsonSerializer.Serialize(new
            { FileId = e.FileId, Sid = _claire.Sid, At = at, Signature = _claire.Key.Sign(bytes) }));
        var mark = Assert.Single(_marcFolder.OpenMarks(now));
        Assert.Null(mark.Pc);
        Assert.False(_claireFolder.IsMine(mark)); // marque d'un agent plus ancien : pas celle de ce poste
    }
}
