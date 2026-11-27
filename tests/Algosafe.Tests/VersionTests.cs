using System.Text;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    private string Content(SecureFolder f, Guid id)
    {
        var o = new MemoryStream();
        f.DecryptTo(id, o);
        return Encoding.UTF8.GetString(o.ToArray());
    }

    [Fact]
    public void PreviousVersionComesBackAndTheCurrentOneIsKept()
    {
        var f = _claireFolder;
        var e = f.Write("Protocole.txt", Text("v1"), DateTimeOffset.UtcNow);
        Thread.Sleep(5);
        e = f.Write("Protocole.txt", Text("v2"), DateTimeOffset.UtcNow, e.FileId, e.VersionTag);
        Thread.Sleep(5);
        f.Write("Protocole.txt", Text("v3 abîmée"), DateTimeOffset.UtcNow, e.FileId, e.VersionTag);

        var versions = f.ListVersions(e.FileId);
        Assert.Equal(2, versions.Count);
        Assert.True(versions[0].ReplacedAt >= versions[1].ReplacedAt);
        Assert.Equal(_claire.Sid, versions[0].AuthorSid);

        f.RestoreVersion(e.FileId, versions[1]); // la plus ancienne : v1
        Assert.Equal("v1", Content(f, e.FileId));
        var after = f.ListVersions(e.FileId);
        Assert.Equal(3, after.Count); // v1, v2 et la v3 remplacée
        f.RestoreVersion(e.FileId, after[0]);
        Assert.Equal("v3 abîmée", Content(f, e.FileId));
    }

    [Fact]
    public void RestoredVersionKeepsTheCurrentNameAndReachesOtherAgents()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("Note.txt", "première");
        claire.Reconcile();
        var id = _claireFolder.List().Single().FileId;
        var tag = _claireFolder.List().Single().VersionTag;
        var second = _claireFolder.Write("Note.txt", Text("seconde"), DateTimeOffset.UtcNow, id, tag);
        _claireFolder.Write("Note renommée.txt", Text("seconde"), DateTimeOffset.UtcNow, id, second.VersionTag); // renommage

        _claireFolder.RestoreVersion(id, _claireFolder.ListVersions(id).Last());
        Assert.Equal("Note renommée.txt", _claireFolder.Find(id)!.Name);
        marc.Reconcile();
        mv.Open(marc, "Note renommée.txt");
        Assert.Equal("première", mv.Text("Note renommée.txt"));
    }
}
