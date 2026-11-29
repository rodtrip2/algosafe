using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    [Fact]
    public void LeftoversOfAnInterruptedOperationAreRemovedAfterADay()
    {
        var f = _claireFolder;
        var a = f.Write("a.txt", Text("contenu"), DateTimeOffset.UtcNow);
        var tmpDir = Path.Combine(_dir, ".algosafe", "tmp");
        Directory.CreateDirectory(tmpDir);
        var oldTmp = Path.Combine(tmpDir, "ancien.tmp");
        var freshTmp = Path.Combine(tmpDir, "en-cours.tmp");
        File.WriteAllBytes(oldTmp, new byte[1000]);
        File.WriteAllBytes(freshTmp, new byte[1000]);
        File.SetLastWriteTimeUtc(oldTmp, DateTime.UtcNow.AddDays(-2));

        f.MarkOpen(a.FileId, DateTimeOffset.UtcNow);
        var mark = Assert.Single(Directory.GetFiles(Path.Combine(_dir, ".algosafe", "ouverts")));
        File.SetLastWriteTimeUtc(mark, DateTime.UtcNow.AddDays(-2)); // poste éteint sans retirer sa marque

        Assert.Equal(2, f.PurgeLeftovers());
        Assert.False(File.Exists(oldTmp));
        Assert.True(File.Exists(freshTmp)); // une opération en cours n'est pas touchée
        Assert.False(File.Exists(mark));
        Assert.Equal("contenu", Content(_marcFolder, a.FileId)); // rien d'autre n'est touché
        Assert.Equal(0, f.PurgeLeftovers());
    }

    [Fact]
    public void OnlyAWriterCanRemoveLeftovers()
    {
        var journal = FolderJournal.Load(_dir);
        using var reader = new SecureFolder(_dir, journal, FolderKeys.Unlock(journal.Current, _marc.Protector), null, _marc.Sid);
        Assert.ThrowsAny<UnauthorizedAccessException>(() => reader.PurgeLeftovers());
    }
}
