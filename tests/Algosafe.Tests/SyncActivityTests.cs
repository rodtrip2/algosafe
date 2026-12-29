using Algosafe.Core.Sync;

namespace Algosafe.Tests;

/// <summary>Compte des fichiers à synchroniser et synchronisés (panneau de l'icône).</summary>
public partial class SyncEngineTests
{
    [Fact]
    public void ActivityCountsFilesToSyncDuringAPassAndTheResultAfterIt()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        Assert.Null(claire.Activity.Files); // aucun passage encore
        cv.UserWrites("a.txt", "aaaa");
        cv.UserWrites("b.txt", "bb");
        cv.UserWrites("c.txt", "c");
        var seen = new List<SyncActivity>();
        cv.BeforeRead = _ => seen.Add(claire.Activity);
        claire.Reconcile();
        Assert.Equal([0, 1, 2], seen.Select(s => s.Done));
        Assert.All(seen, s => { Assert.True(s.Busy); Assert.Equal(3, s.Total); Assert.NotEqual("", s.Name); });
        Assert.Equal((false, 3, 3, 0), (claire.Activity.Busy, claire.Activity.Files!.Value, claire.Activity.Synced, claire.Activity.Waiting));

        // Rien de nouveau : le passage n'annonce aucun travail.
        seen.Clear();
        claire.Reconcile();
        Assert.All(seen, s => Assert.False(s.Busy));

        // Un fichier modifié sur trois : 1 à synchroniser.
        cv.UserWrites("b.txt", "bbbb");
        seen.Clear();
        claire.Reconcile();
        Assert.Contains(seen, s => s.Busy && s.Total == 1 && s.Name == "b.txt");

        // Fichier ouvert : il attend, les autres sont synchronisés.
        marc.Reconcile();
        Assert.Equal(3, marc.Activity.Synced);
        cv.UserWrites("d.txt", "d");
        cv.Files["d.txt"].InUse = true;
        claire.Reconcile();
        Assert.Equal((4, 3, 1), (claire.Activity.Files!.Value, claire.Activity.Synced, claire.Activity.Waiting));
    }

    [Fact]
    public void AnInterruptedPassKeepsThePreviousResult()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("a.txt", "aaaa");
        claire.Reconcile();
        cv.UserWrites("b.txt", "bb");
        cv.BeforeRead = _ => throw new InvalidOperationException("essai");
        Assert.Throws<InvalidOperationException>(() => claire.Reconcile());
        Assert.False(claire.Activity.Running);
        Assert.Equal(1, claire.Activity.Files);
    }

    [Fact]
    public void CurrentTextShowsTheTransferAndItsProgress()
    {
        Assert.Equal("", SyncActivity.None.CurrentText);
        Assert.Equal("Envoi : a.txt", new SyncActivity(Name: "a.txt", Transfer: SyncTransfer.Sending, ItemSize: 10).CurrentText);
        Assert.StartsWith("Réception : film.mp4 (50 % de ", new SyncActivity(Name: "film.mp4", Transfer: SyncTransfer.Receiving, ItemDone: 50L << 20, ItemSize: 100L << 20).CurrentText);
    }
}
