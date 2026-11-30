using Algosafe.Core.Backup;
using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public class AlertTests
{
    private static (string Share, FolderJournal Journal, SecureFolder Folder, User Owner) NewFolder()
    {
        var owner = new User("S-1-5-21-6-6-6-1001");
        var share = TestData.TempDir();
        var (genesis, ring) = FolderKeys.Create(owner.Protector, owner.Key, [TestData.Recovery.Public], "Essai");
        ring.Dispose();
        var journal = FolderJournal.Create(share, genesis);
        var folder = new SecureFolder(share, journal, FolderKeys.Unlock(journal.Current, owner.Protector),
            Algosafe.Core.Signing.SigningKey.ImportPrivate(owner.Key.ExportPrivate()), owner.Sid);
        return (share, journal, folder, owner);
    }

    private static void Put(SecureFolder f, string path, string text) =>
        f.Write(path, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)), DateTimeOffset.UtcNow);

    [Fact]
    public void PlainFilesDroppedOnTheShareAreFoundEncryptedAndRemoved()
    {
        var (share, _, folder, owner) = NewFolder();
        using var _o = owner;
        using var _f = folder;
        var sub = folder.CreateDirectory("Comptes rendus");
        Put(folder, "Comptes rendus/janvier.txt", "chiffré");
        File.WriteAllText(Path.Combine(share, "liste_gardes.xlsx"), "en clair");
        File.WriteAllText(Path.Combine(sub.PhysicalPath, "note.txt"), "en clair aussi");
        Directory.CreateDirectory(Path.Combine(share, "Nouveau dossier"));
        File.WriteAllText(Path.Combine(share, "Nouveau dossier", "vrac.txt"), "toujours en clair");
        File.WriteAllText(Path.Combine(share, "desktop.ini"), "[.ShellClassInfo]");

        var plain = folder.FindPlainFiles().Select(p => p.LogicalPath).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["Comptes rendus/note.txt", "Nouveau dossier/vrac.txt", "liste_gardes.xlsx"], plain);

        foreach (var p in folder.FindPlainFiles()) folder.EncryptPlainFile(p);
        Assert.Empty(folder.FindPlainFiles());
        Assert.False(Directory.Exists(Path.Combine(share, "Nouveau dossier")));
        var names = folder.List().Select(e => e.Name).ToHashSet();
        Assert.Contains("liste_gardes.xlsx", names);
        Assert.Contains("Comptes rendus/note.txt", names);
        Assert.Contains("Nouveau dossier/vrac.txt", names);
        var ms = new MemoryStream();
        folder.DecryptTo(folder.List().Single(e => e.Name == "liste_gardes.xlsx").FileId, ms);
        Assert.Equal("en clair", System.Text.Encoding.UTF8.GetString(ms.ToArray()));
    }

    [Fact]
    public void FolderShortcutAtTheRootIsNotAPlainFile()
    {
        var (share, _, folder, owner) = NewFolder();
        using var _o = owner;
        using var _f = folder;
        File.WriteAllText(Path.Combine(share, SecureFolder.FolderShortcutFile), "raccourci du dossier transparent");
        Directory.CreateDirectory(Path.Combine(share, "Nouveau dossier"));
        File.WriteAllText(Path.Combine(share, "Nouveau dossier", SecureFolder.FolderShortcutFile), "déposé à la main");
        // Seul celui de la racine est le raccourci de l'agent ; ailleurs, c'est un fichier en clair comme un autre.
        Assert.Equal(["Nouveau dossier/target.lnk"], folder.FindPlainFiles().Select(p => p.LogicalPath).ToArray());
    }

    [Fact]
    public void BackupStopsWhenMoreThanAFifthOfTheFilesChanged()
    {
        var (share, journal, folder, owner) = NewFolder();
        using var _o = owner;
        using var _f = folder;
        for (int i = 0; i < 12; i++) Put(folder, $"f{i}.txt", "v1");
        var disk = TestData.TempDir();
        BackupStore.Backup(disk, share, journal, owner.Protector, now: DateTimeOffset.UtcNow.AddHours(-2));
        // 4 fichiers sur 13 changés (plus de 20 %) : comme un rançongiciel qui réécrit tout.
        foreach (var e in folder.List().Take(4)) folder.Write(e.Name, new MemoryStream("chiffré par un rançongiciel"u8.ToArray()), DateTimeOffset.UtcNow, e.FileId, e.VersionTag);
        var ex = Assert.Throws<SuspiciousChangeException>(() => BackupStore.Backup(disk, share, journal, owner.Protector, now: DateTimeOffset.UtcNow.AddHours(-1)));
        Assert.Equal(4, ex.Changed);
        Assert.Single(BackupStore.Snapshots(disk, journal.Current.FolderId));
        BackupStore.Backup(disk, share, journal, owner.Protector, force: true);
        // Forcée, elle passe (et remplace l'instantané du même jour : un instantané par jour est gardé).
        Assert.True(BackupStore.Snapshots(disk, journal.Current.FolderId)[^1].Snapshot.Taken > DateTimeOffset.UtcNow.AddMinutes(-5));
    }

    [Fact]
    public void RetentionKeeps14DaysAnd8Weeks()
    {
        var start = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
        // Deux sauvegardes par jour pendant 120 jours.
        var snaps = Enumerable.Range(0, 240).Select(i => ($"s{i:D3}", start.AddHours(12 * i))).ToList();
        var keep = BackupStore.KeepSet(snaps);
        Assert.Equal(14 + 8, keep.Count);
        Assert.Contains("s239", keep);      // la plus récente
        Assert.DoesNotContain("s238", keep); // même jour, plus ancienne
        Assert.DoesNotContain("s000", keep); // trop ancienne
    }

    [Fact]
    public void BackupMarkersTellWhenTheFolderWasLastSaved()
    {
        var share = TestData.TempDir();
        Assert.Null(BackupStore.LatestMarker(share));
        BackupStore.WriteMarker(share, "S-1-5-21-6-6-6-1001", DateTimeOffset.UtcNow.AddDays(-9));
        BackupStore.WriteMarker(share, "S-1-5-21-6-6-6-1002", DateTimeOffset.UtcNow.AddDays(-2));
        Assert.Equal("S-1-5-21-6-6-6-1002", BackupStore.LatestMarker(share)!.Sid);
    }
}
