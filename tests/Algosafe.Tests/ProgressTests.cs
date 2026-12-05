using Algosafe.Core.Keys;
using Algosafe.Core.Sync;
using Algosafe.Core.Text;

namespace Algosafe.Tests;

/// <summary>Avancement des traitements longs : par octets (pas seulement par fichier) et temps restant estimé.</summary>
public class ProgressTests
{
    private sealed class Sink : IProgress<WorkProgress>
    {
        public List<WorkProgress> Reports { get; } = [];
        public void Report(WorkProgress value) => Reports.Add(value);
    }

    [Fact]
    public void CounterReportsEachItemAndEndsFull()
    {
        var sink = new Sink();
        var c = new ProgressCounter(sink, total: 300, items: 2);
        c.Begin(0, "a", size: 100, weight: 100);
        c.Add(500); // plus que le poids de l'élément : plafonné
        c.End();
        c.Begin(1, "b", size: 200, weight: 200);
        c.End();
        c.Finish(2);
        Assert.Equal(new WorkProgress(0, 300, 0, 2, "a", 0, 100), sink.Reports[0]);
        var b = sink.Reports.Last(r => r.Name == "b");
        Assert.Equal(100, b.Done); // « a » compté en entier au début de « b »
        Assert.Equal(1, b.Item);
        Assert.Equal(sink.Reports[^1].Total, sink.Reports[^1].Done);
        Assert.Equal(1.0, sink.Reports[^1].Fraction);
        Assert.True(sink.Reports.Zip(sink.Reports.Skip(1)).All(p => p.Second.Done >= p.First.Done));
    }

    [Fact]
    public void EncryptingAPlainFileReportsItsThreePasses()
    {
        var share = TestData.TempDir();
        var content = System.Security.Cryptography.RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 17);
        File.WriteAllBytes(Path.Combine(share, "gros.bin"), content);
        var owner = new User("S-1-5-21-6-6-6-1002");
        using var _o = owner;
        var (genesis, ring) = FolderKeys.Create(owner.Protector, owner.Key, [TestData.Recovery.Public], "Essai");
        ring.Dispose();
        var journal = FolderJournal.Create(share, genesis);
        using var folder = new SecureFolder(share, journal, FolderKeys.Unlock(journal.Current, owner.Protector),
            Algosafe.Core.Signing.SigningKey.ImportPrivate(owner.Key.ExportPrivate()), owner.Sid);

        long seen = 0;
        int calls = 0;
        folder.EncryptPlainFile(folder.FindPlainFiles().Single(), n => { seen += n; calls++; });
        Assert.Equal(SecureFolder.EncryptPasses * (long)content.Length, seen);
        Assert.True(calls > 3, "plusieurs blocs signalés pendant le fichier, pas seulement à la fin");

        var ms = new MemoryStream();
        folder.DecryptTo(folder.List().Single().FileId, ms);
        Assert.Equal(content, ms.ToArray()); // le comptage ne change rien au contenu ni au format
    }

    [Fact]
    public void NoEstimateBeforeAFewSecondsThenASteadyOne()
    {
        var eta = new RemainingTime();
        Assert.Null(eta.Update(10, 1000, TimeSpan.FromSeconds(1)));
        Assert.Null(eta.Update(0, 1000, TimeSpan.FromSeconds(4))); // rien de fait : aucune estimation sérieuse
        // 10 unités par seconde, régulièrement : 1000 unités en 100 s.
        TimeSpan? left = null;
        for (int s = 5; s <= 40; s++) left = eta.Update(s * 10, 1000, TimeSpan.FromSeconds(s));
        Assert.NotNull(left);
        Assert.InRange(left!.Value.TotalSeconds, 50, 70); // il reste 600 unités, soit 60 s
        Assert.Equal(TimeSpan.Zero, eta.Update(1000, 1000, TimeSpan.FromSeconds(100)));
    }

    [Fact]
    public void APauseOnABigFileDoesNotMakeTheEstimateInfinite()
    {
        var eta = new RemainingTime();
        for (int s = 1; s <= 20; s++) eta.Update(s * 10, 1000, TimeSpan.FromSeconds(s));
        TimeSpan? left = null;
        for (int s = 21; s <= 60; s++) left = eta.Update(200, 1000, TimeSpan.FromSeconds(s)); // plus rien n'avance pendant 40 s
        Assert.NotNull(left);
        Assert.True(left!.Value < TimeSpan.FromHours(1), left.ToString());
    }

    [Fact]
    public void TextsAreShortAndReadable()
    {
        Assert.Equal("estimation du temps restant…", ProgressText.Remaining(null));
        Assert.Equal("presque terminé", ProgressText.Remaining(TimeSpan.FromSeconds(5)));
        Assert.Equal("moins d'une minute restante", ProgressText.Remaining(TimeSpan.FromSeconds(40)));
        Assert.Equal("environ 3 min restantes", ProgressText.Remaining(TimeSpan.FromSeconds(150)));
        Assert.Equal("environ 1 h 05 restantes", ProgressText.Remaining(TimeSpan.FromMinutes(65)));
        Assert.Equal("12,3 Mo", ProgressText.Size((long)(12.3 * 1024 * 1024)));
        Assert.Equal("850 o", ProgressText.Size(850));
        Assert.Equal("45 % · fichier 12 sur 340 · environ 3 min restantes",
            ProgressText.Summary(new WorkProgress(45, 100, 11, 340), TimeSpan.FromSeconds(150)));
        Assert.Equal("50 % · 35,0 Mo sur 70,0 Mo · moins d'une minute restante",
            ProgressText.Summary(new WorkProgress(35L << 20, 70L << 20), TimeSpan.FromSeconds(30)));
        Assert.Equal("film.mp4 (25 % de 1,00 Go)", ProgressText.Item(new WorkProgress(1, 4, 0, 1, "film.mp4", 256L << 20, 1L << 30)));
        Assert.Equal("petit.txt", ProgressText.Item(new WorkProgress(1, 4, 0, 1, "petit.txt", 10, 100)));
    }

    [Fact]
    public void CopyWithProgressReplacesTheTargetAndCountsEveryByte()
    {
        var dir = TestData.TempDir();
        var from = Path.Combine(dir, "source.exe");
        var to = Path.Combine(dir, "cible.exe");
        var content = System.Security.Cryptography.RandomNumberGenerator.GetBytes(2 * 1024 * 1024 + 5);
        File.WriteAllBytes(from, content);
        File.WriteAllText(to, "ancienne version");
        long seen = 0;
        ProgressCopy.CopyFile(from, to, n => seen += n);
        Assert.Equal(content.Length, seen);
        Assert.Equal(content, File.ReadAllBytes(to));
        Assert.False(File.Exists(to + ".copie"));
    }
}
