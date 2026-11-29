using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;

namespace Algosafe.Tests;

public class FleetMergeTests
{
    private static FleetDirectory NewFleet(User installer, PinStore pins, string? root = null) =>
        FleetDirectory.Create(Path.Combine(root ?? TestData.TempDir(), FleetDirectory.DefaultName),
            FleetRules.Create(installer.Key, installer.Sid, "Installateur"), pins);

    [Fact]
    public void MergedFleetLeadsPinnedPostsToTheTarget()
    {
        using var a = new User("S-1-5-21-6-6-6-700");
        using var b = new User("S-1-5-21-6-6-6-701");
        var installerPins = new PinStore(TestData.TempDir());
        var fleetA = NewFleet(a, installerPins);
        fleetA.Append(FleetRules.SetSettings(fleetA.Current, new FleetSettings(AutoUpdate: false), a.Key, a.Sid));
        var fleetB = NewFleet(b, installerPins);
        fleetB.Append(FleetRules.SetException(fleetB.Current, "Nuit", ["S-1-5-21-6-6-6-900"], new FleetSettings(Paranoid: true), b.Key, b.Sid));

        // Un poste qui suivait B.
        var post = new PinStore(TestData.TempDir());
        FleetDirectory.PinExplicit(fleetB.Path, post, fleetB.Fingerprint);

        Assert.Throws<InvalidDataException>(() => FleetRules.MergeInto(fleetB, fleetA, "0000000000000000", b.Key, b.Sid));
        Assert.Throws<ArgumentException>(() => FleetRules.MergeInto(fleetB, fleetB, fleetB.Fingerprint, b.Key, b.Sid));
        fleetB.Append(FleetRules.MergeInto(fleetB, fleetA, fleetA.Fingerprint[..16], b.Key, b.Sid));

        var followed = FleetDirectory.LoadPinned(fleetB.Path, post)!.FollowMerges(post);
        Assert.Equal(fleetA.Fingerprint, followed.Fingerprint);
        Assert.False(followed.Current.For("S-1-5-21-6-6-6-1").AutoUpdate);
        Assert.NotNull(FleetDirectory.LoadPinned(fleetA.Path, post)); // épinglé au passage

        // B n'accepte plus de version ; A reprend ses installateurs et exceptions.
        Assert.Throws<InvalidDataException>(() => fleetB.Append(FleetRules.SetSettings(fleetB.Current, FleetSettings.None, b.Key, b.Sid) with { }));
        foreach (var i in fleetB.Current.Installers) fleetA.Append(FleetRules.AddInstaller(fleetA.Current, i, a.Key, a.Sid));
        fleetA.Append(FleetRules.ImportExceptions(fleetA.Current, fleetB.Current, b.Key, b.Sid));
        Assert.True(FleetDirectory.LoadPinned(fleetA.Path, post)!.Current.For("S-1-5-21-6-6-6-900").Paranoid);
    }

    [Fact]
    public void UnreachableOrDifferentTargetKeepsTheMergedFleet()
    {
        using var a = new User("S-1-5-21-6-6-6-702");
        using var b = new User("S-1-5-21-6-6-6-703");
        using var intruder = new User("S-1-5-21-6-6-6-704");
        var pins = new PinStore(TestData.TempDir());
        var rootA = TestData.TempDir();
        var fleetA = NewFleet(a, pins, rootA);
        var fleetB = NewFleet(b, pins);
        fleetB.Append(FleetRules.MergeInto(fleetB, fleetA, fleetA.Fingerprint, b.Key, b.Sid));

        // Parc cible remplacé sur le partage par un autre : refusé, on reste sur B.
        Directory.Delete(fleetA.Path, recursive: true);
        NewFleet(intruder, new PinStore(TestData.TempDir()), rootA);
        var post = new PinStore(TestData.TempDir());
        FleetDirectory.PinExplicit(fleetB.Path, post, fleetB.Fingerprint);
        var log = new List<string>();
        Assert.Equal(fleetB.Fingerprint, FleetDirectory.LoadPinned(fleetB.Path, post)!.FollowMerges(post, log.Add).Fingerprint);
        Assert.Contains(log, l => l.Contains("différent"));

        // Parc cible absent : on reste sur B aussi.
        Directory.Delete(Path.Combine(rootA, FleetDirectory.DefaultName), recursive: true);
        Assert.Equal(fleetB.Fingerprint, FleetDirectory.LoadPinned(fleetB.Path, post)!.FollowMerges(post).Fingerprint);
    }

    [Fact]
    public void PresenceRecordsFeedTheSurvey()
    {
        using var a = new User("S-1-5-21-6-6-6-705");
        using var b = new User("S-1-5-21-6-6-6-706");
        var pins = new PinStore(TestData.TempDir());
        var parent = TestData.TempDir();
        var fleetA = NewFleet(a, pins, parent);
        var otherParent = TestData.TempDir();
        var fleetB = NewFleet(b, pins, otherParent);
        var now = DateTimeOffset.UtcNow;
        var seenA = Presence.Look(parent)!;
        var seenB = Presence.Look(otherParent)!;
        Assert.Equal(fleetA.Fingerprint, seenA.Fingerprint);

        Assert.True(Presence.Publish(parent, new PresenceRecord(1, Presence.IdFor("S-1", "PC1"), "0.3.0", fleetA.Fingerprint, [seenA], now)));
        Assert.False(Presence.Publish(parent, new PresenceRecord(1, Presence.IdFor("S-1", "PC1"), "0.3.0", fleetA.Fingerprint, [seenA], now.AddHours(1))));
        Presence.Publish(parent, new PresenceRecord(1, Presence.IdFor("S-2", "PC2"), "0.2.0", null, [seenA], now));
        Presence.Publish(parent, new PresenceRecord(1, Presence.IdFor("S-3", "PC3"), "0.3.0", fleetB.Fingerprint, [seenA, seenB], now));
        Presence.Publish(parent, new PresenceRecord(1, Presence.IdFor("S-4", "PC4"), "0.1.0", null, [], now.AddDays(-100))); // oubliée

        var survey = FleetSurvey.Of(fleetA.Fingerprint, Presence.List(parent, now));
        Assert.Equal(1, survey.Following);
        Assert.Equal(1, survey.WithoutFleet);
        var other = Assert.Single(survey.Others);
        Assert.Equal(fleetB.Fingerprint, other.Fleet.Fingerprint);
        Assert.Equal(1, other.Posts);
        Assert.DoesNotContain("S-1", Presence.IdFor("S-1", "PC1"));
    }
}
