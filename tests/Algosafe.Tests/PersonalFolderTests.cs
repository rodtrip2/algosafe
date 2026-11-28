using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;

namespace Algosafe.Tests;

public class PersonalFolderTests
{
    [Fact]
    public void PersonalCodeOpensTheFolderAndCanBeReplacedByTheOwnerOnly()
    {
        using var owner = new User("S-1-5-21-3-3-3-1001");
        using var colleague = new User("S-1-5-21-3-3-3-1002");
        var dir = TestData.TempDir();
        var (pub, priv, code) = PersonalFolder.NewKey("moi", TestData.FastArgon);
        var (genesis, ring) = FolderKeys.Create(owner.Protector, owner.Key, PersonalFolder.Recovery(pub, TestData.Recovery.Public));
        var journal = FolderJournal.Create(dir, genesis);
        PersonalFolder.SavePrivate(dir, priv);
        Assert.Null(journal.Current.Service);

        using (var rsa = RecoveryKeys.Open(PersonalFolder.LoadPrivate(dir), code))
        using (var viaCode = FolderKeys.UnlockWithRecovery(journal.Current, rsa))
            Assert.Equal(ring.Current, viaCode.Current);

        // Un co-administrateur ne peut pas changer le code personnel.
        journal.Append(FolderKeys.AddMember(journal.Current, ring, colleague.Sid, Role.CoAdmin, colleague.Key.PublicKey, owner.Protector, owner.Key));
        var (pub2, priv2, code2) = PersonalFolder.NewKey("moi", TestData.FastArgon);
        using var colleagueRing = FolderKeys.Unlock(journal.Current, colleague.Protector);
        Assert.Throws<InvalidDataException>(() => journal.Append(
            FolderKeys.Rewrap(journal.Current, colleagueRing, [pub2], null, null, colleague.Protector, colleague.Key).Record));

        // Le propriétaire, oui : l'ancien code n'ouvre plus la nouvelle version de clé.
        var (next, newRing) = FolderKeys.Rewrap(journal.Current, ring, PersonalFolder.Recovery(pub2, TestData.Recovery.Public), null, null, owner.Protector, owner.Key);
        journal.Append(next);
        PersonalFolder.SavePrivate(dir, priv2);
        using (var oldRsa = RecoveryKeys.Open(priv, code))
            Assert.Throws<UnauthorizedAccessException>(() => FolderKeys.UnlockWithRecovery(journal.Current, oldRsa));
        using (var rsa2 = RecoveryKeys.Open(PersonalFolder.LoadPrivate(dir), code2))
        using (var viaNew = FolderKeys.UnlockWithRecovery(journal.Current, rsa2))
            Assert.Equal(newRing.Current, viaNew.Current);
        ring.Dispose(); newRing.Dispose();
    }

    [Fact]
    public void PersonalFolderCannotBeAttachedToAService()
    {
        using var owner = new User("S-1-5-21-3-3-3-1001");
        var (pub, _, _) = PersonalFolder.NewKey("moi", TestData.FastArgon);
        var dir = TestData.TempDir();
        var (genesis, ring) = FolderKeys.Create(owner.Protector, owner.Key, [pub]);
        var journal = FolderJournal.Create(dir, genesis);
        Assert.Throws<InvalidDataException>(() => journal.Append(
            FolderKeys.Rewrap(journal.Current, ring, [TestData.Recovery.Public], "Cardiologie", 2, owner.Protector, owner.Key).Record));
        ring.Dispose();
    }
}
