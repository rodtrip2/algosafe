using Algosafe.Core.Keys;

namespace Algosafe.Tests;

public class TemporaryAccessTests
{
    private readonly User _claire = new("S-1-5-21-1-1-1-1001");
    private readonly User _marc = new("S-1-5-21-1-1-1-1002");
    private readonly User _lea = new("S-1-5-21-1-1-1-1003");
    // Date du jour, pas une date écrite : FolderKeys.Unlock compare la fin d'accès à l'horloge du poste. Une date fixe a fait
    // échouer cet essai, donc la publication de la 0.54.0, le jour où elle a été dépassée (28/12/2026).
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private (FolderJournal Journal, FolderKeyRing Ring) NewFolder()
    {
        var (record, ring) = FolderKeys.Create(_claire.Protector, _claire.Key, [TestData.Recovery.Public], "Cardiologie");
        return (FolderJournal.Create(TestData.TempDir(), record), ring);
    }

    [Fact]
    public void ATemporaryMemberIsRemovedOnceTheDateHasPassed()
    {
        var (journal, ring) = NewFolder();
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.Writer, _marc.Key.PublicKey, _claire.Protector, _claire.Key, Now.AddDays(30)));
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _lea.Sid, Role.Reader, _lea.Key.PublicKey, _claire.Protector, _claire.Key));
        Assert.Equal(Now.AddDays(30), FolderJournal.Load(journal.Folder).Current.Member(_marc.Sid)!.Expires); // signée et relue
        using (FolderKeys.Unlock(journal.Current, _marc.Protector)) { } // accès ouvert jusque-là

        Assert.Null(FolderKeys.RemoveExpired(journal.Current, ring, Now.AddDays(29), _claire.Protector, _claire.Key));
        var (record, ring2) = FolderKeys.RemoveExpired(journal.Current, ring, Now.AddDays(30), _claire.Protector, _claire.Key)!.Value;
        journal.Append(record);
        ring2.Dispose();
        Assert.Null(journal.Current.Member(_marc.Sid));
        Assert.NotNull(journal.Current.Member(_lea.Sid));
        Assert.Throws<NotAMemberException>(() => FolderKeys.Unlock(journal.Current, _marc.Protector));
        Assert.Equal(2u, journal.RevokedBelow()); // ses anciens fichiers seront rechiffrés
        Assert.Equal(4, FolderJournal.Load(journal.Folder, journal.Entries[0].Hash()).Entries.Count);
    }

    [Fact]
    public void TheEndDateCanBeChangedOrRemovedButNotGivenToAnAdministrator()
    {
        var (journal, ring) = NewFolder();
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.Reader, _marc.Key.PublicKey, _claire.Protector, _claire.Key, Now.AddDays(7)));
        journal.Append(FolderKeys.SetExpiry(journal.Current, _marc.Sid, Now.AddDays(14), _claire.Protector, _claire.Key));
        Assert.Empty(FolderKeys.Expired(journal.Current, Now.AddDays(10)));
        journal.Append(FolderKeys.SetExpiry(journal.Current, _marc.Sid, null, _claire.Protector, _claire.Key));
        Assert.Empty(FolderKeys.Expired(journal.Current, Now.AddYears(5)));

        Assert.Throws<ArgumentException>(() =>
            FolderKeys.AddMember(journal.Current, ring, _lea.Sid, Role.CoAdmin, _lea.Key.PublicKey, _claire.Protector, _claire.Key, Now.AddDays(1)));
        Assert.Throws<InvalidOperationException>(() => FolderKeys.SetExpiry(journal.Current, _claire.Sid, Now.AddDays(1), _claire.Protector, _claire.Key));
        journal.Append(FolderKeys.SetExpiry(journal.Current, _marc.Sid, Now.AddDays(3), _claire.Protector, _claire.Key));
        Assert.Throws<InvalidOperationException>(() => FolderKeys.SetRole(journal.Current, _marc.Sid, Role.CoAdmin, _claire.Protector, _claire.Key));
    }

    [Fact]
    public void EntriesWithoutEndDateKeepTheirBytes()
    {
        var (journal, ring) = NewFolder();
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.Reader, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        Assert.DoesNotContain("expires", System.Text.Encoding.UTF8.GetString(journal.Current.ToJson()), StringComparison.OrdinalIgnoreCase);
        journal.Append(FolderKeys.SetExpiry(journal.Current, _marc.Sid, Now, _claire.Protector, _claire.Key));
        Assert.Contains("expires", System.Text.Encoding.UTF8.GetString(journal.Current.ToJson()), StringComparison.OrdinalIgnoreCase);
    }
}
