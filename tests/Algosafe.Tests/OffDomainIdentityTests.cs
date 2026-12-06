using System.Security.Cryptography;
using Algosafe.Core.Keys;

namespace Algosafe.Tests;

/// <summary>Protection locale simulée (XOR d'un masque fixe par « poste ») : uniquement pour les essais.</summary>
internal sealed class FakeLocalProtection(string kind = "essai", byte mask = 0x5A) : ILocalKeyProtection
{
    public string Kind => kind;
    public byte[] Protect(ReadOnlySpan<byte> secret) => [mask, .. secret.ToArray().Select(b => (byte)(b ^ mask))];
    public byte[] Unprotect(byte[] blob) => blob.Length > 0 && blob[0] == mask
        ? blob[1..].Select(b => (byte)(b ^ mask)).ToArray()
        : throw new UnauthorizedAccessException("Autre poste.");
}

public class OffDomainIdentityTests
{
    private readonly FakeLocalProtection _pc1 = new();
    private readonly User _claire = new("S-1-5-21-1-1-1-1001");

    private static (IdentityRecord Public, LocalIdentity Local, string Code) NewIdentity(string name, ILocalKeyProtection protection) =>
        OffDomainIdentity.Create(name, protection, TestData.FastArgon, TestData.Hybrid);

    [Fact]
    public void OwnIdentityCanProtectForItselfWithoutTheDirectory()
    {
        var (_, local, _) = NewIdentity("Alice Martin", _pc1);
        using var opened = OffDomainIdentity.Open(local, _pc1);
        var protector = new IdentityProtector(null, null, opened); // ex. sauvegarde d'un dossier personnel sans annuaire
        var blob = protector.Protect(opened.Id, [1, 2, 3]);
        Assert.Equal([1, 2, 3], protector.TryUnprotect(blob));
        Assert.Throws<InvalidOperationException>(() => protector.Protect("K-" + new string('0', 32), [1]));
    }

    [Fact]
    public void CreatedIdentityOpensAndIdIsBoundToSigningKey()
    {
        var (record, local, code) = NewIdentity("Alice Martin", _pc1);
        Assert.StartsWith("K-", record.Sid);
        Assert.Equal(OffDomainIdentity.IdFor(record.PublicKey), record.Sid);
        Assert.Empty(record.ProtectedPrivateKey);
        Assert.Equal(48, code.Count(char.IsAsciiDigit));
        OffDomainIdentity.Verify(record);

        using var opened = OffDomainIdentity.Open(local, _pc1);
        Assert.Equal(record.Sid, opened.Id);
        Assert.Equal(record.AgreementPublicKey, opened.AgreementPublicKey);
        Assert.Throws<InvalidOperationException>(() => OffDomainIdentity.Open(local, new FakeLocalProtection("autre")));
    }

    [Fact]
    public void PaperCodeRestoresOnAnotherPcAndWrongCodeIsRefused()
    {
        var (record, local, code) = NewIdentity("Alice", _pc1);
        var pc2 = new FakeLocalProtection("essai", 0x33);
        Assert.Throws<UnauthorizedAccessException>(() => OffDomainIdentity.Open(local, pc2));

        var wrong = new string(code.Select(c => c == '1' ? '2' : c == '2' ? '1' : c).ToArray());
        if (wrong == code) wrong = code.Replace('0', '9');
        Assert.Throws<UnauthorizedAccessException>(() => OffDomainIdentity.Restore(record, wrong, pc2));

        var restored = OffDomainIdentity.Restore(record, code, pc2);
        using var opened = OffDomainIdentity.Open(restored, pc2);
        Assert.Equal(record.PublicKey, opened.Signing.PublicKey);
    }

    [Fact]
    public void ReprotectKeepsTheSameIdentity()
    {
        var (record, local, _) = NewIdentity("Alice", _pc1);
        var tpm = new FakeLocalProtection("tpm", 0x77);
        var moved = OffDomainIdentity.Reprotect(local, _pc1, tpm);
        Assert.Equal("tpm", moved.Protection);
        using var opened = OffDomainIdentity.Open(moved, tpm);
        Assert.Equal(record.Sid, opened.Id);
    }

    [Fact]
    public void EnvelopeOpensOnlyForItsRecipient()
    {
        var (aliceRec, aliceLocal, _) = NewIdentity("Alice", _pc1);
        var (_, bobLocal, _) = NewIdentity("Bob", _pc1);
        var secret = RandomNumberGenerator.GetBytes(32);
        var blob = OffDomainIdentity.Wrap(aliceRec.Sid, aliceRec.AgreementPublicKey!, secret);
        Assert.True(OffDomainIdentity.IsEnvelope(blob));

        using var alice = OffDomainIdentity.Open(aliceLocal, _pc1);
        using var bob = OffDomainIdentity.Open(bobLocal, _pc1);
        Assert.Equal(secret, OffDomainIdentity.TryUnwrap(alice, blob));
        Assert.Null(OffDomainIdentity.TryUnwrap(bob, blob));

        blob[^1] ^= 1;
        Assert.Null(OffDomainIdentity.TryUnwrap(alice, blob));
    }

    [Fact]
    public void ForgedRecordsAreRefused()
    {
        var (alice, _, _) = NewIdentity("Alice", _pc1);
        var (mallory, _, _) = NewIdentity("Mallory", _pc1);

        // Clé d'échange de Mallory glissée dans la fiche d'Alice : signature invalide.
        Assert.Throws<InvalidDataException>(() => OffDomainIdentity.Verify(alice with { AgreementPublicKey = mallory.AgreementPublicKey }));
        // Fiche de Mallory rangée sous l'identifiant d'Alice : identifiant incohérent.
        Assert.Throws<InvalidDataException>(() => OffDomainIdentity.Verify(mallory with { Sid = alice.Sid }));
        // Nom changé : il est couvert par la signature.
        Assert.Throws<InvalidDataException>(() => OffDomainIdentity.Verify(alice with { Name = "Alice (direction)" }));
    }

    [Fact]
    public void DirectoryPublishesListsAndRefusesReplacementByAnotherKey()
    {
        var store = new IdentityStore(TestData.TempDir());
        var (alice, _, _) = NewIdentity("Alice", _pc1);
        var (bob, _, _) = NewIdentity("Bob", _pc1);
        store.PublishOffDomain(alice);
        store.PublishOffDomain(bob);
        store.PublishOffDomain(alice); // republier la même fiche est permis

        Assert.Equal(["Alice", "Bob"], store.ListOffDomain().Select(r => r.Name));
        Assert.Equal(alice.AgreementPublicKey, store.Find(alice.Sid)!.AgreementPublicKey);
        Assert.Throws<InvalidDataException>(() => store.PublishOffDomain(bob with { Sid = alice.Sid }));

        // Fiche falsifiée déposée à la main : ignorée par la liste.
        File.Copy(Path.Combine(store.Directory, bob.Sid + ".json"), Path.Combine(store.Directory, "K-0123456789abcdef0123456789abcdef.json"));
        Assert.Equal(2, store.ListOffDomain().Count);
        Assert.Throws<ArgumentException>(() => store.Find("..\\x"));
    }

    [Fact]
    public void DomainRecordsAreUnchangedOnDisk()
    {
        var store = new IdentityStore(TestData.TempDir());
        store.Create(_claire.Protector);
        var json = File.ReadAllText(Path.Combine(store.Directory, _claire.Sid + ".json"));
        Assert.DoesNotContain("agreement", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("backup", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DomainOwnerSharesWithOffDomainMember()
    {
        var store = new IdentityStore(TestData.TempDir());
        var (aliceRec, aliceLocal, _) = NewIdentity("Alice", _pc1);
        store.PublishOffDomain(aliceRec);

        var claire = new IdentityProtector(_claire.Protector, store, null);
        var (record, ring) = FolderKeys.Create(claire, _claire.Key, [TestData.Recovery.Public], "Comptabilite");
        var journal = FolderJournal.Create(TestData.TempDir(), record);
        Assert.Equal(FolderKeys.CurrentFormat, journal.Current.Format);

        journal.Append(FolderKeys.AddMember(journal.Current, ring, aliceRec.Sid, Role.Writer, aliceRec.PublicKey, claire, _claire.Key));
        Assert.Equal(FolderKeys.KeyIdFormat, journal.Current.Format);

        using var alice = OffDomainIdentity.Open(aliceLocal, _pc1);
        var aliceProtector = new IdentityProtector(null, store, alice);
        using var aliceRing = FolderKeys.Unlock(journal.Current, aliceProtector);
        Assert.Equal(ring.Current, aliceRing.Current);

        // Alice (rédactrice sans domaine) signe avec sa clé ; la chaîne se recharge et se vérifie.
        Assert.NotNull(journal.WriterKey(alice.Signing.Fingerprint, 1));
        var reloaded = FolderJournal.Load(journal.Folder, journal.Entries[0].Hash());
        Assert.Equal(2, reloaded.Entries.Count);

        // Un poste hors domaine ne peut pas chiffrer pour un compte du domaine.
        Assert.Throws<InvalidOperationException>(() => aliceProtector.Protect(_claire.Sid, ring.Current));
    }

    [Fact]
    public void OffDomainOwnerCreatesFolderAndRemovesMember()
    {
        var store = new IdentityStore(TestData.TempDir());
        var (aliceRec, aliceLocal, _) = NewIdentity("Alice", _pc1);
        var (bobRec, bobLocal, _) = NewIdentity("Bob", _pc1);
        store.PublishOffDomain(aliceRec);
        store.PublishOffDomain(bobRec);
        using var alice = OffDomainIdentity.Open(aliceLocal, _pc1);
        using var bob = OffDomainIdentity.Open(bobLocal, _pc1);
        var aliceP = new IdentityProtector(null, store, alice);
        var bobP = new IdentityProtector(null, store, bob);

        var (record, ring) = FolderKeys.Create(aliceP, alice.Signing, [TestData.Recovery.Public], "Association");
        Assert.Equal(FolderKeys.KeyIdFormat, record.Format);
        var journal = FolderJournal.Create(TestData.TempDir(), record);
        journal.Append(FolderKeys.AddMember(journal.Current, ring, bob.Id, Role.Reader, bob.Signing.PublicKey, aliceP, alice.Signing));
        using (var b = FolderKeys.Unlock(journal.Current, bobP)) Assert.Equal(ring.Current, b.Current);

        var (removed, ring2) = FolderKeys.RemoveMember(journal.Current, ring, bob.Id, aliceP, alice.Signing);
        journal.Append(removed);
        Assert.Throws<NotAMemberException>(() => FolderKeys.Unlock(journal.Current, bobP));
        using var a = FolderKeys.Unlock(journal.Current, aliceP);
        Assert.Equal(ring2.Current, a.Current);
        Assert.Equal(ring.Current, a.ForVersion(1));
    }

    [Fact]
    public void KeyIdNotMatchingItsSigningKeyIsRefused()
    {
        var store = new IdentityStore(TestData.TempDir());
        var (aliceRec, _, _) = NewIdentity("Alice", _pc1);
        var (malloryRec, _, _) = NewIdentity("Mallory", _pc1);
        store.PublishOffDomain(aliceRec);
        var claire = new IdentityProtector(_claire.Protector, store, null);
        var (record, ring) = FolderKeys.Create(claire, _claire.Key, [TestData.Recovery.Public]);
        var journal = FolderJournal.Create(TestData.TempDir(), record);

        // Entrée qui donne l'identifiant d'Alice mais la clé de signature de Mallory : Mallory signerait au nom d'Alice.
        var forged = journal.Current with
        {
            Sequence = 2, PreviousHash = journal.Current.Hash(), Signature = null, Format = FolderKeys.KeyIdFormat,
            Members = journal.Current.Members.Append(new MemberEntry(aliceRec.Sid, Role.Writer, malloryRec.PublicKey,
                claire.Protect(aliceRec.Sid, ring.Current))).ToList(),
        };
        forged = forged with { Signature = _claire.Key.Sign(forged.SignedBytes()) };
        Assert.Throws<InvalidDataException>(() => journal.Append(forged));

        // Même entrée correcte mais avec l'ancien format : refusée aussi.
        var oldFormat = journal.Current with
        {
            Sequence = 2, PreviousHash = journal.Current.Hash(), Signature = null,
            Members = journal.Current.Members.Append(new MemberEntry(aliceRec.Sid, Role.Writer, aliceRec.PublicKey,
                claire.Protect(aliceRec.Sid, ring.Current))).ToList(),
        };
        oldFormat = oldFormat with { Signature = _claire.Key.Sign(oldFormat.SignedBytes()) };
        Assert.Throws<InvalidDataException>(() => journal.Append(oldFormat));
    }

    [Fact]
    public void PcIdentityFilePublishesItsRecordAndOpensOwnSigningKey()
    {
        var store = new IdentityStore(TestData.TempDir());
        var (aliceRec, aliceLocal, _) = NewIdentity("Alice", _pc1);
        var path = Path.Combine(TestData.TempDir(), "identite-sans-domaine.json");
        new PcIdentityFile(aliceLocal, aliceRec).Save(path);
        Assert.Throws<InvalidOperationException>(() => new PcIdentityFile(aliceLocal, aliceRec).Save(path));
        var file = PcIdentityFile.Load(path)!;
        Assert.Equal(aliceRec.Sid, file.Public.Sid);
        Assert.Equal(aliceRec.Backup!.Encrypted, file.Public.Backup!.Encrypted);

        using var alice = OffDomainIdentity.Open(file.Local, _pc1);
        var protector = file.ProtectorFor(store, alice);
        Assert.NotNull(store.Find(aliceRec.Sid)); // publiée à la première ouverture
        Assert.Equal(aliceRec.Sid, protector.CurrentUserSid);

        using var key = store.OpenOwn(protector);
        Assert.Equal(aliceRec.PublicKey, key.PublicKey);
        Assert.Throws<InvalidOperationException>(() => store.Create(protector));
    }

    [Fact]
    public void ProtectorWithoutDirectoryCannotWrapForOffDomainMember()
    {
        var (aliceRec, _, _) = NewIdentity("Alice", _pc1);
        var p = new IdentityProtector(_claire.Protector, null, null);
        Assert.Throws<InvalidOperationException>(() => p.Protect(aliceRec.Sid, new byte[32]));
        Assert.NotNull(p.TryUnprotect(p.Protect(_claire.Sid, new byte[32])));
    }

    [Fact]
    public void ShareWindowFlowAddsOffDomainPersonWithSpokenFingerprint()
    {
        var root = TestData.TempDir();
        var store = new IdentityStore(Path.Combine(root, "annuaire"));
        var folder = Path.Combine(root, "dossier");
        store.Create(_claire.Protector);
        var (aliceRec, aliceLocal, _) = NewIdentity("Alice", _pc1);
        var (bobRec, _, _) = NewIdentity("Bob", _pc1);
        store.PublishOffDomain(aliceRec);
        store.PublishOffDomain(bobRec);
        var claire = new IdentityProtector(_claire.Protector, store, null);
        using (var key = store.OpenOwn(claire))
        {
            var (genesis, ring) = FolderKeys.Create(claire, key, [TestData.Recovery.Public], "Essai");
            ring.Dispose();
            FolderJournal.Create(folder, genesis);
        }
        var access = new FolderAccess(() => FolderJournal.Load(folder), claire, store);

        Assert.Equal(["Alice", "Bob"], access.OffDomainCandidates().Select(r => r.Name));
        var spoken = FolderAccess.Fingerprint(aliceRec.PublicKey);
        Assert.Throws<UnauthorizedAccessException>(() => access.Add(aliceRec.Sid, Role.Reader, FolderAccess.Fingerprint(bobRec.PublicKey)[..19]));
        access.Add(aliceRec.Sid, Role.Reader, spoken[..19]);
        Assert.Equal(["Bob"], access.OffDomainCandidates().Select(r => r.Name));

        using var alice = OffDomainIdentity.Open(aliceLocal, _pc1);
        using var ring2 = FolderKeys.Unlock(access.Current, new IdentityProtector(null, store, alice));
        Assert.Equal(FolderKeys.KeyIdFormat, access.Current.Format);
    }

    [Fact]
    public void TamperedDirectoryRecordIsRefusedWhenAdding()
    {
        var store = new IdentityStore(TestData.TempDir());
        var (aliceRec, _, _) = NewIdentity("Alice", _pc1);
        store.PublishOffDomain(aliceRec);
        // Quelqu'un qui écrit dans l'annuaire remplace le nom de la fiche : la signature ne correspond plus.
        var path = Path.Combine(store.Directory, aliceRec.Sid + ".json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"Alice\"", "\"Alice (direction)\""));
        var access = new FolderAccess(() => throw new InvalidOperationException(), _claire.Protector, store);
        Assert.Throws<InvalidDataException>(() => access.PublicKeyOf(aliceRec.Sid));
        Assert.Empty(store.ListOffDomain());
    }
}
