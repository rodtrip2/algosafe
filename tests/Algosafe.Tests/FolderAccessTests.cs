using Algosafe.Core.Keys;

namespace Algosafe.Tests;

public class FolderAccessTests
{
    private sealed class Env : IDisposable
    {
        public User Owner = new("S-1-5-21-4-4-4-1001");
        public User Colleague = new("S-1-5-21-4-4-4-1002");
        public string Dir = TestData.TempDir();
        public IdentityStore Store;

        public Env()
        {
            Store = new IdentityStore(Path.Combine(Dir, "annuaire"));
            Store.Create(Owner.Protector);
            Store.Create(Colleague.Protector);
            using var ownerKey = Store.OpenOwn(Owner.Protector);
            var (genesis, ring) = FolderKeys.Create(Owner.Protector, ownerKey, [TestData.Recovery.Public], "Essai");
            ring.Dispose();
            FolderJournal.Create(Path.Combine(Dir, "dossier"), genesis);
        }

        public FolderAccess As(User u) => new(() => FolderJournal.Load(Path.Combine(Dir, "dossier")), u.Protector, Store);
        public string ColleagueFingerprint => FolderAccess.Fingerprint(Store.Find(Colleague.Sid)!.PublicKey);
        public void Dispose() { Owner.Dispose(); Colleague.Dispose(); }
    }

    [Fact]
    public void AddingRequiresTheFingerprintSpokenByThePerson()
    {
        using var e = new Env();
        var owner = e.As(e.Owner);
        Assert.Throws<UnauthorizedAccessException>(() => owner.Add(e.Colleague.Sid, Role.Writer, "0000 0000"));
        Assert.Throws<UnauthorizedAccessException>(() => owner.Add(e.Colleague.Sid, Role.Writer, e.ColleagueFingerprint[..4]));
        // 8 caractères (32 bits) ne suffisent plus : une clé dont l'empreinte commence pareil se fabrique en quelques heures.
        Assert.Throws<UnauthorizedAccessException>(() => owner.Add(e.Colleague.Sid, Role.Writer, e.ColleagueFingerprint[..9]));
        owner.Add(e.Colleague.Sid, Role.Writer, e.ColleagueFingerprint[..19].ToLowerInvariant());
        Assert.Equal(Role.Writer, owner.Current.Member(e.Colleague.Sid)!.Role);
    }

    [Fact]
    public void AFingerprintAlreadyCheckedIsNotAskedAgainUnlessTheKeyChanged()
    {
        using var e = new Env();
        var owner = e.As(e.Owner);
        var verified = new VerifiedPeople(new PinStore(TestData.TempDir()));
        // Jamais vérifiée : le code reste exigé.
        Assert.False(verified.IsVerified(e.Colleague.Sid, owner.PublicKeyOf(e.Colleague.Sid)));
        Assert.Throws<UnauthorizedAccessException>(() => owner.AddKnown(e.Colleague.Sid, Role.Reader, verified));
        // Une autre clé que celle de l'annuaire a été vérifiée (fiche remplacée depuis) : refusé.
        verified.Remember(e.Colleague.Sid, e.Store.Find(e.Owner.Sid)!.PublicKey);
        Assert.Throws<UnauthorizedAccessException>(() => owner.AddKnown(e.Colleague.Sid, Role.Reader, verified));
        // La clé vérifiée est celle de l'annuaire : ajout sans code.
        verified.Remember(e.Colleague.Sid, e.Store.Find(e.Colleague.Sid)!.PublicKey);
        Assert.True(verified.IsVerified(e.Colleague.Sid, owner.PublicKeyOf(e.Colleague.Sid)));
        owner.AddKnown(e.Colleague.Sid, Role.Reader, verified);
        Assert.Equal(Role.Reader, owner.Current.Member(e.Colleague.Sid)!.Role);
        Assert.Throws<ArgumentException>(() => verified.Remember("..\\x", e.Store.Find(e.Colleague.Sid)!.PublicKey));
    }

    [Fact]
    public void RolesRemovalAndTransferFollowTheRules()
    {
        using var e = new Env();
        var owner = e.As(e.Owner);
        owner.Add(e.Colleague.Sid, Role.Reader, e.ColleagueFingerprint);
        // Un lecteur ne modifie rien.
        Assert.Throws<UnauthorizedAccessException>(() => e.As(e.Colleague).SetRole(e.Colleague.Sid, Role.CoAdmin));
        owner.SetRole(e.Colleague.Sid, Role.CoAdmin);
        // Un co-administrateur ne retire pas le propriétaire.
        Assert.Throws<InvalidOperationException>(() => e.As(e.Colleague).Remove(e.Owner.Sid));
        owner.TransferOwnership(e.Colleague.Sid);
        Assert.Equal(Role.Owner, owner.Current.Member(e.Colleague.Sid)!.Role);
        Assert.Equal(Role.CoAdmin, owner.Current.Member(e.Owner.Sid)!.Role);
        var version = owner.Current.KeyVersion;
        e.As(e.Colleague).Remove(e.Owner.Sid);
        Assert.Null(owner.Current.Member(e.Owner.Sid));
        Assert.Equal(version + 1, owner.Current.KeyVersion);
    }

    [Fact]
    public void AWriterBecomingReaderGetsANewKeyVersion()
    {
        using var e = new Env();
        var owner = e.As(e.Owner);
        owner.Add(e.Colleague.Sid, Role.Writer, e.ColleagueFingerprint);
        var version = owner.Current.KeyVersion;
        owner.SetRole(e.Colleague.Sid, Role.Reader);
        Assert.Equal(version + 1, owner.Current.KeyVersion);
        Assert.Equal(Role.Reader, owner.Current.Member(e.Colleague.Sid)!.Role);
        // Ses anciens fichiers sont à rechiffrer, comme après un retrait.
        Assert.Equal(version + 1, FolderJournal.Load(Path.Combine(e.Dir, "dossier")).RevokedBelow());
        // Redevenir rédacteur ne demande pas de nouvelle clé.
        owner.SetRole(e.Colleague.Sid, Role.Writer);
        Assert.Equal(version + 1, owner.Current.KeyVersion);
    }
}
