using Algosafe.Core.Backup;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public class BackupTests
{
    private static (string Share, FolderJournal Journal, SecureFolder Folder) NewFolder(User owner, IReadOnlyList<RecoveryPublicKey> recovery, string? service)
    {
        var share = TestData.TempDir();
        var (genesis, ring) = FolderKeys.Create(owner.Protector, owner.Key, recovery, service);
        var journal = FolderJournal.Create(share, genesis);
        ring.Dispose();
        var folder = new SecureFolder(share, journal, FolderKeys.Unlock(journal.Current, owner.Protector), SigningKeyCopy(owner), owner.Sid);
        return (share, journal, folder);
    }

    private static Algosafe.Core.Signing.SigningKey SigningKeyCopy(User u) => Algosafe.Core.Signing.SigningKey.ImportPrivate(u.Key.ExportPrivate());

    private static void Put(SecureFolder f, string path, string text) =>
        f.Write(path, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)), DateTimeOffset.UtcNow);

    [Fact]
    public void BackupIsVersionedDeduplicatedAndRestorable()
    {
        using var owner = new User("S-1-5-21-5-5-5-1001");
        var (share, journal, folder) = NewFolder(owner, [TestData.Recovery.Public], "Cardiologie");
        folder.CreateDirectory("Comptes rendus");
        Put(folder, "Comptes rendus/janvier.txt", "janvier");
        Put(folder, "accueil.txt", "accueil");
        var disk = TestData.TempDir();
        var t0 = DateTimeOffset.UtcNow.AddDays(-2);
        var first = BackupStore.Backup(disk, share, journal, owner.Protector, null, t0);
        Put(folder, "fevrier.txt", "février");
        var second = BackupStore.Backup(disk, share, journal, owner.Protector, null, t0.AddDays(1));
        Assert.True(second.NewObjects == 1, $"seul le nouveau fichier est copié ({second.NewObjects})");

        // Restauration de l'instantané le plus ancien : sans février.
        var dest = Path.Combine(TestData.TempDir(), "restaure");
        var (diskUsed, snap) = BackupStore.Latest([disk], journal.Current.FolderId, t0.AddHours(1))!.Value;
        BackupStore.Restore(diskUsed, snap, dest);
        using var restored = new SecureFolder(dest, FolderJournal.Load(dest), FolderKeys.Unlock(FolderJournal.Load(dest).Current, owner.Protector), null, owner.Sid);
        var names = restored.List().Select(e => e.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["Comptes rendus/janvier.txt", "accueil.txt"], names);
        folder.Dispose();
    }

    [Theory]
    [InlineData("..\\..\\hors.txt")]
    [InlineData("a\\..\\..\\hors.txt")]
    [InlineData("../hors.txt")]
    [InlineData("C:/hors.txt")]
    public void ASnapshotCannotWriteOutsideTheRestoreFolder(string path)
    {
        var disk = TestData.TempDir();
        var id = Guid.NewGuid();
        var root = BackupStore.FolderRoot(disk, id);
        var hash = new string('a', 64);
        Directory.CreateDirectory(Path.Combine(root, "objets", "aa"));
        File.WriteAllText(Path.Combine(root, "objets", "aa", hash), "x");
        var snap = new Snapshot(1, id, DateTimeOffset.UtcNow, "poste", "compte", false, [new SnapshotEntry(path, hash, 1)]);
        var parent = TestData.TempDir();
        var dest = Path.Combine(parent, "restaure");
        Assert.Throws<InvalidDataException>(() => BackupStore.Restore(disk, snap, dest));
        Assert.Empty(Directory.GetFiles(parent, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void RestoreCombinesDisksOfSeveralPeopleAndTakesTheNewest()
    {
        using var owner = new User("S-1-5-21-5-5-5-1001");
        var (share, journal, folder) = NewFolder(owner, [TestData.Recovery.Public], "Cardiologie");
        Put(folder, "a.txt", "v1");
        var diskAlice = TestData.TempDir();
        var diskBob = TestData.TempDir();
        BackupStore.Backup(diskAlice, share, journal, owner.Protector, null, DateTimeOffset.UtcNow.AddDays(-3));
        Put(folder, "b.txt", "v2");
        BackupStore.Backup(diskBob, share, journal, owner.Protector, null, DateTimeOffset.UtcNow.AddDays(-1));
        var latest = BackupStore.Latest([diskAlice, diskBob], journal.Current.FolderId)!.Value;
        Assert.Equal(diskBob, latest.Disk);
        Assert.Equal(2, latest.Snapshot.Entries.Count(e => e.Path.EndsWith(".sec")));
        folder.Dispose();
    }

    [Fact]
    public void PersonalBackupOpensWithTheOwnerOrThePersonalCodeButNotTheLastResortKey()
    {
        using var owner = new User("S-1-5-21-5-5-5-1001");
        var (pub, priv, code) = PersonalFolder.NewKey("moi", TestData.FastArgon);
        var lastResort = TestData.Recovery; // joue la clé de dernier recours
        var (share, journal, folder) = NewFolder(owner, PersonalFolder.Recovery(pub, lastResort.Public), null);
        Put(folder, "perso.txt", "secret");
        var personal = BackupStore.PersonalKeysOf(journal.Current, [lastResort.Public.PublicKey])!;
        Assert.Equal([pub.Label], personal.Select(k => k.Label).ToArray());
        var disk = TestData.TempDir();
        BackupStore.Backup(disk, share, journal, owner.Protector, personal);
        var snap = BackupStore.Latest([disk], journal.Current.FolderId)!.Value.Snapshot;
        Assert.True(snap.Personal);

        // Les objets ne sont pas les fichiers du partage tels quels.
        var anySec = Directory.GetFiles(share, "*.sec")[0];
        var objects = Directory.GetFiles(Path.Combine(BackupStore.FolderRoot(disk, journal.Current.FolderId), "objets"), "*", SearchOption.AllDirectories);
        Assert.DoesNotContain(objects, o => File.ReadAllBytes(o).AsSpan().SequenceEqual(File.ReadAllBytes(anySec)));

        using var other = new User("S-1-5-21-5-5-5-1002");
        Assert.Throws<UnauthorizedAccessException>(() => BackupStore.Restore(disk, snap, Path.Combine(TestData.TempDir(), "x"), other.Protector));
        using (var lr = RecoveryKeys.Open(lastResort.Private, lastResort.Code))
            Assert.Throws<UnauthorizedAccessException>(() => BackupStore.Restore(disk, snap, Path.Combine(TestData.TempDir(), "y"), null, lr));
        using (var mine = RecoveryKeys.Open(priv, code))
            Assert.True(BackupStore.Restore(disk, snap, Path.Combine(TestData.TempDir(), "z"), null, mine) > 0);
        Assert.True(BackupStore.Restore(disk, snap, Path.Combine(TestData.TempDir(), "w"), owner.Protector) > 0);
        folder.Dispose();
    }

    [Fact]
    public void AlteredBackupIsRefused()
    {
        using var owner = new User("S-1-5-21-5-5-5-1001");
        var (share, journal, folder) = NewFolder(owner, [TestData.Recovery.Public], "Cardiologie");
        Put(folder, "a.txt", "contenu");
        var disk = TestData.TempDir();
        BackupStore.Backup(disk, share, journal, owner.Protector);
        var obj = Directory.GetFiles(Path.Combine(BackupStore.FolderRoot(disk, journal.Current.FolderId), "objets"), "*", SearchOption.AllDirectories)
            .First(o => new FileInfo(o).Length > 1000);
        var bytes = File.ReadAllBytes(obj); bytes[^1] ^= 1; File.WriteAllBytes(obj, bytes);
        var snap = BackupStore.Latest([disk], journal.Current.FolderId)!.Value.Snapshot;
        Assert.Throws<InvalidDataException>(() => BackupStore.Restore(disk, snap, Path.Combine(TestData.TempDir(), "r")));
        folder.Dispose();
    }
}
