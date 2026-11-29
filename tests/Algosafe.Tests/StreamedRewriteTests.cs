using Algosafe.Core.Sync;

namespace Algosafe.Tests;

/// <summary>Renommage, choix après un conflit et restaurations : rechiffrés en flux, signature de la source vérifiée.</summary>
public partial class SyncEngineTests
{
    private static byte[] Big(int seed)
    {
        var data = new byte[3 * 1024 * 1024 + 123]; // plusieurs blocs de 64 Kio, dernier bloc incomplet
        new Random(seed).NextBytes(data);
        return data;
    }

    private static byte[] Bytes(SecureFolder f, Guid id)
    {
        var ms = new MemoryStream();
        f.DecryptTo(id, ms);
        return ms.ToArray();
    }

    [Fact]
    public void RenamingABigFileRewritesItInStreamAndLogsAMove()
    {
        var f = _claireFolder;
        var data = Big(1);
        var modified = new DateTimeOffset(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);
        var a = f.Write("Rapport.bin", new MemoryStream(data), modified);
        var since = DateTimeOffset.UtcNow.AddMinutes(-1);

        var b = f.WriteFrom(a.FileId, "Rapport final.bin", a.FileId, a.VersionTag);

        Assert.Equal(a.FileId, b.FileId);
        Assert.Equal("Rapport final.bin", b.Name);
        Assert.Equal(modified, b.Modified);
        Assert.Equal(data, Bytes(_marcFolder, a.FileId));
        Assert.Single(_marcFolder.List());
        Assert.Contains(_marcFolder.ReadActivity(since, new List<string>()),
            e => e.Kind == ActivityKind.Moved && e.From == "Rapport.bin" && e.Path == "Rapport final.bin");
    }

    [Fact]
    public void RenamingRefusesAFileChangedInTheMeantime()
    {
        var f = _claireFolder;
        var a = f.Write("a.txt", Text("v1"), DateTimeOffset.UtcNow);
        f.Write("a.txt", Text("v2"), DateTimeOffset.UtcNow, a.FileId, a.VersionTag);
        Assert.Throws<RemoteChangedException>(() => f.WriteFrom(a.FileId, "b.txt", a.FileId, a.VersionTag));
        Assert.Equal("a.txt", Assert.Single(f.List()).Name);
    }

    [Fact]
    public void AForgedSourceIsNeverRewritten()
    {
        var f = _claireFolder;
        var a = f.Write("a.bin", new MemoryStream(Big(2)), DateTimeOffset.UtcNow);
        var bytes = File.ReadAllBytes(a.SecPath);
        bytes[^200] ^= 1; // dans le dernier bloc : l'erreur n'apparaît qu'en fin de lecture
        File.WriteAllBytes(a.SecPath, bytes);

        Assert.ThrowsAny<Exception>(() => f.WriteFrom(a.FileId, "b.bin", a.FileId));
        Assert.Equal(bytes, File.ReadAllBytes(a.SecPath)); // l'original n'est ni remplacé ni archivé
        Assert.Empty(f.ListVersions(a.FileId));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_dir, ".algosafe", "tmp")));
    }

    [Fact]
    public void KeepingMyVersionOfABigConflictCopiesItInStream()
    {
        var f = _claireFolder;
        var mine = Big(3);
        var o = f.Write("Plan.bin", new MemoryStream(Big(4)), DateTimeOffset.UtcNow);
        var c = f.Write("Plan (conflit Claire 2026-11-28 01h00).bin", new MemoryStream(mine), DateTimeOffset.UtcNow);
        var pair = Assert.Single(Conflicts.Find(f.List()));

        var kept = Conflicts.KeepCopy(f, pair);

        Assert.Equal(o.FileId, kept.FileId);
        Assert.Equal(mine, Bytes(_marcFolder, o.FileId));
        Assert.Single(f.ListVersions(o.FileId));
        Assert.Contains(f.ListTrash(), t => t.Name.StartsWith("Plan (conflit"));
        Assert.DoesNotContain(f.List(), e => e.FileId == c.FileId);
    }

    [Fact]
    public void RestoringABigVersionOrTrashItemUnderAnotherNameKeepsItsContent()
    {
        var f = _claireFolder;
        var v1 = Big(5);
        var a = f.Write("Scan.bin", new MemoryStream(v1), DateTimeOffset.UtcNow);
        a = f.Write("Scan.bin", Text("v2"), DateTimeOffset.UtcNow, a.FileId, a.VersionTag);
        f.RestoreVersion(a.FileId, f.ListVersions(a.FileId).Single());
        Assert.Equal(v1, Bytes(_marcFolder, a.FileId));

        f.Delete(a.FileId);
        f.Write("Scan.bin", Text("autre"), DateTimeOffset.UtcNow); // le nom est repris entre-temps
        var path = f.RestoreFromTrash(f.ListTrash().Single());
        Assert.Equal("Scan (restauré).bin", path);
        Assert.Equal(v1, Bytes(_marcFolder, a.FileId));
    }

    [Fact]
    public void AVersionOfAnotherFileIsRefused()
    {
        var f = _claireFolder;
        var a = f.Write("a.txt", Text("a1"), DateTimeOffset.UtcNow);
        f.Write("a.txt", Text("a2"), DateTimeOffset.UtcNow, a.FileId, a.VersionTag);
        var b = f.Write("b.txt", Text("b1"), DateTimeOffset.UtcNow);
        Assert.Throws<InvalidDataException>(() => f.RestoreVersion(b.FileId, f.ListVersions(a.FileId).Single()));
    }
}
