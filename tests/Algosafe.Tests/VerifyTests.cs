using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    [Fact]
    public void VerifyChecksEverySignatureAndChangesNothing()
    {
        var f = _claireFolder;
        f.CreateDirectory("Protocoles");
        var a = f.Write("Protocoles/a.txt", Text("v1"), DateTimeOffset.UtcNow);
        a = f.Write("Protocoles/a.txt", Text("v2"), DateTimeOffset.UtcNow, a.FileId, a.VersionTag);
        var b = f.Write("b.txt", Text("b"), DateTimeOffset.UtcNow);
        f.Delete(b.FileId);
        var before = Directory.GetFiles(_dir, "*", SearchOption.AllDirectories).Select(p => (p, File.GetLastWriteTimeUtc(p))).ToList();

        var r = _marcFolder.Verify();

        Assert.True(r.Ok, string.Join("\n", r.Problems));
        Assert.Equal(1, r.Files);
        Assert.Equal(1, r.Versions);
        Assert.Equal(1, r.TrashFiles);
        Assert.True(r.ActivityEntries >= 4);
        Assert.Equal(before, Directory.GetFiles(_dir, "*", SearchOption.AllDirectories).Select(p => (p, File.GetLastWriteTimeUtc(p))).ToList());
    }

    [Fact]
    public void VerifyFindsDamageInTheLastBlockOfFilesVersionsAndTrash()
    {
        var f = _claireFolder;
        var a = f.Write("Gros.bin", new MemoryStream(new byte[300_000]), DateTimeOffset.UtcNow);
        a = f.Write("Gros.bin", new MemoryStream(new byte[300_001]), DateTimeOffset.UtcNow, a.FileId, a.VersionTag);
        var b = f.Write("b.bin", new MemoryStream(new byte[300_000]), DateTimeOffset.UtcNow);
        f.Delete(b.FileId);
        static void Damage(string p) { var x = File.ReadAllBytes(p); x[^100] ^= 1; File.WriteAllBytes(p, x); }
        Damage(a.SecPath);
        Damage(f.ListVersions(a.FileId).Single().PhysicalPath);
        Damage(f.ListTrash().Single().PhysicalPath);

        var r = _marcFolder.Verify();

        Assert.False(r.Ok);
        Assert.Contains(r.Problems, p => p.StartsWith("Gros.bin : "));
        Assert.Contains(r.Problems, p => p.StartsWith("Gros.bin, version "));
        Assert.Contains(r.Problems, p => p.StartsWith("corbeille, "));
    }

    [Fact]
    public void VerifyReportsAForgedActivityEntry()
    {
        _claireFolder.Write("a.txt", Text("a"), DateTimeOffset.UtcNow);
        var entry = Directory.GetFiles(Path.Combine(_dir, ".algosafe", "activite"), "*", SearchOption.AllDirectories).First();
        var x = File.ReadAllText(entry);
        File.WriteAllText(entry, x.Replace("\"Signature\":\"", "\"Signature\":\"AAAA"));
        var r = _marcFolder.Verify();
        Assert.Contains(r.Problems, p => p.StartsWith("journal d'activité : "));
    }
}
