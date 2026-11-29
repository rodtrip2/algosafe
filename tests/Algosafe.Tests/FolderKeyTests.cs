using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;

namespace Algosafe.Tests;

public class FolderKeyTests
{
    private readonly User _claire = new("S-1-5-21-1-1-1-1001");
    private readonly User _marc = new("S-1-5-21-1-1-1-1002");
    private readonly User _lea = new("S-1-5-21-1-1-1-1003");

    private (FolderJournal Journal, FolderKeyRing Ring) NewFolder()
    {
        var (record, ring) = FolderKeys.Create(_claire.Protector, _claire.Key, [TestData.Recovery.Public], "Cardiologie");
        return (FolderJournal.Create(TestData.TempDir(), record), ring);
    }

    [Fact]
    public void OwnerUnlocksNewFolder()
    {
        var (journal, ring) = NewFolder();
        using var again = FolderKeys.Unlock(journal.Current, _claire.Protector);
        Assert.Equal(ring.Current, again.Current);
        Assert.Throws<UnauthorizedAccessException>(() => FolderKeys.Unlock(journal.Current, _marc.Protector));
    }

    [Fact]
    public void AddedMemberUnlocksAndJournalVerifies()
    {
        var (journal, ring) = NewFolder();
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.Reader, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        using var marcRing = FolderKeys.Unlock(journal.Current, _marc.Protector);
        Assert.Equal(ring.Current, marcRing.Current);

        var reloaded = FolderJournal.Load(journal.Folder, journal.Entries[0].Hash());
        Assert.Equal(2, reloaded.Entries.Count);
    }

    [Fact]
    public void RemovedMemberLosesNewKeyButOthersKeepOldFiles()
    {
        var (journal, ring) = NewFolder();
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.Writer, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _lea.Sid, Role.Reader, _lea.Key.PublicKey, _claire.Protector, _claire.Key));

        // Marc écrit un fichier avec la version 1.
        using var sec = new MemoryStream();
        EncryptedFile.Encrypt(new MemoryStream([42]), sec, new FileMetadata("note.txt", 1, DateTimeOffset.UtcNow), ring.Current, 1, _marc.Key);

        var (removed, ring2) = FolderKeys.RemoveMember(journal.Current, ring, _marc.Sid, _claire.Protector, _claire.Key);
        journal.Append(removed);
        Assert.Equal(2u, journal.Current.KeyVersion);
        Assert.NotEqual(ring.Current, ring2.Current);
        Assert.Throws<UnauthorizedAccessException>(() => FolderKeys.Unlock(journal.Current, _marc.Protector));

        // Léa retrouve la version 1 par la chaîne et lit le fichier de Marc, signé quand il était rédacteur.
        using var leaRing = FolderKeys.Unlock(journal.Current, _lea.Protector);
        Assert.Equal(ring.Current, leaRing.ForVersion(1));
        using var plain = new MemoryStream();
        sec.Position = 0;
        EncryptedFile.Decrypt(sec, plain, leaRing.ForVersion, fp => journal.WriterKey(fp, 1));
        Assert.Equal([42], plain.ToArray());

        // Mais un fichier de Marc avec la nouvelle version serait refusé (il n'est plus rédacteur).
        Assert.Null(journal.WriterKey(_marc.Key.Fingerprint, 2));
    }

    [Fact]
    public void RecoveryKeyOpensAllVersions()
    {
        var (journal, ring) = NewFolder();
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.Reader, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        var (removed, ring2) = FolderKeys.RemoveMember(journal.Current, ring, _marc.Sid, _claire.Protector, _claire.Key);
        journal.Append(removed);

        using var rsa = RecoveryKeys.Open(TestData.Recovery.Private, TestData.Recovery.Code);
        using var recovered = FolderKeys.UnlockWithRecovery(journal.Current, rsa);
        Assert.Equal(ring2.Current, recovered.Current);
        Assert.Equal(ring.Current, recovered.ForVersion(1));
    }

    [Fact]
    public void ReaderCannotChangeAccessList()
    {
        var (journal, ring) = NewFolder();
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.Reader, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        Assert.Throws<UnauthorizedAccessException>(() =>
            FolderKeys.AddMember(journal.Current, ring, _lea.Sid, Role.Reader, _lea.Key.PublicKey, _marc.Protector, _marc.Key));
    }

    [Fact]
    public void CoAdminCannotTakeOwnershipButOwnerCanTransfer()
    {
        var (journal, ring) = NewFolder();
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.CoAdmin, _marc.Key.PublicKey, _claire.Protector, _claire.Key));

        var grab = FolderKeys.TransferOwnership(journal.Current, _marc.Sid, _marc.Protector, _marc.Key);
        var ex = Assert.Throws<InvalidDataException>(() => journal.Append(grab));
        Assert.Contains("propriétaire", ex.Message);
        Assert.Throws<InvalidOperationException>(() =>
            FolderKeys.RemoveMember(journal.Current, ring, _claire.Sid, _marc.Protector, _marc.Key));

        journal.Append(FolderKeys.TransferOwnership(journal.Current, _marc.Sid, _claire.Protector, _claire.Key));
        Assert.Equal(_marc.Sid, journal.Current.Owner.Sid);
        Assert.Equal(Role.CoAdmin, journal.Current.Member(_claire.Sid)!.Role);
    }

    [Fact]
    public void TamperedJournalIsRefused()
    {
        var (journal, ring) = NewFolder();
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.Reader, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        var path = Path.Combine(FolderJournal.JournalDirectory(journal.Folder), "000002.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"reader\"", "\"coAdmin\""));
        Assert.Throws<InvalidDataException>(() => FolderJournal.Load(journal.Folder));
    }

    [Fact]
    public void EntryForgedByOutsiderIsRefused()
    {
        var (journal, ring) = NewFolder();
        // Léa (non membre) fabrique une entrée qui l'ajoute, signée de sa propre clé.
        var forged = journal.Current with
        {
            Sequence = 2, PreviousHash = journal.Current.Hash(), AuthorSid = _lea.Sid, Signature = null,
            Members = journal.Current.Members.Append(new MemberEntry(_lea.Sid, Role.CoAdmin, _lea.Key.PublicKey,
                _lea.Protector.Protect(_lea.Sid, ring.Current))).ToList(),
        };
        forged = forged with { Signature = _lea.Key.Sign(forged.SignedBytes()) };
        Assert.Throws<InvalidDataException>(() => journal.Append(forged));
    }

    [Fact]
    public void ACoAdminCannotSwapTheOwnersSigningKey()
    {
        var (journal, ring) = NewFolder();
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.CoAdmin, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        // Marc, co-administrateur, met sa propre clé à la place de celle de Claire pour signer ensuite en son nom.
        var swap = journal.Current with
        {
            Sequence = 3, PreviousHash = journal.Current.Hash(), AuthorSid = _marc.Sid, Signature = null,
            Members = journal.Current.Members.Select(m => m.Sid == _claire.Sid ? m with { SigningPublicKey = _marc.Key.PublicKey } : m).ToList(),
        };
        swap = swap with { Signature = _marc.Key.Sign(swap.SignedBytes()) };
        var ex = Assert.Throws<InvalidDataException>(() => journal.Append(swap));
        Assert.Contains("Clé de signature d'un membre remplacée", ex.Message);
    }

    [Fact]
    public void RemovalWithoutKeyRotationIsRefused()
    {
        var (journal, ring) = NewFolder();
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.Reader, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        var sneaky = journal.Current with
        {
            Sequence = 3, PreviousHash = journal.Current.Hash(), Signature = null,
            Members = journal.Current.Members.Where(m => m.Sid != _marc.Sid).ToList(),
        };
        sneaky = sneaky with { Signature = _claire.Key.Sign(sneaky.SignedBytes()) };
        Assert.Throws<InvalidDataException>(() => journal.Append(sneaky));
    }

    [Fact]
    public void ReplacedJournalIsDetectedByPin()
    {
        var (journal, _) = NewFolder();
        var (other, _) = FolderKeys.Create(_claire.Protector, _claire.Key, [TestData.Recovery.Public]);
        Assert.Throws<InvalidDataException>(() => FolderJournal.Load(journal.Folder, other.Hash()));
    }

    [Fact]
    public void ConcurrentAppendDoesNotOverwrite()
    {
        var (journal, ring) = NewFolder();
        var copy = FolderJournal.Load(journal.Folder);
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.Reader, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        Assert.Throws<IOException>(() =>
            copy.Append(FolderKeys.AddMember(copy.Current, ring, _lea.Sid, Role.Reader, _lea.Key.PublicKey, _claire.Protector, _claire.Key)));
    }
}
