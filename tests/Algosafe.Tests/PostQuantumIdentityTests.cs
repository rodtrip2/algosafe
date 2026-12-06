using System.Security.Cryptography;
using Algosafe.Core.Crypto;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;

namespace Algosafe.Tests;

/// <summary>Identités sans domaine et clés de récupération hybrides (post-quantiques).</summary>
public class PostQuantumIdentityTests
{
    private readonly FakeLocalProtection _pc = new();

    private (IdentityRecord Public, LocalIdentity Local, string Code) Hybrid(string name) =>
        OffDomainIdentity.Create(name, _pc, TestData.FastArgon, hybrid: true);

    [Fact]
    public void HybridIdentityHasHybridKeysAndOpensRestoresReprotects()
    {
        var (record, local, code) = Hybrid("Alice");
        Assert.True(Algosafe.Core.Signing.SigningPublicKey.IsHybrid(record.PublicKey));
        Assert.True(PostQuantum.IsKemPublicKey(record.AgreementPublicKey));
        Assert.Equal(OffDomainIdentity.IdFor(record.PublicKey), record.Sid);
        Assert.Equal(record.AgreementPublicKey, OffDomainIdentity.Verify(record));

        using (var opened = OffDomainIdentity.Open(local, _pc))
        {
            Assert.True(opened.IsHybrid);
            Assert.Null(opened.Agreement);
            Assert.Equal(record.AgreementPublicKey, opened.AgreementPublicKey);
        }

        var pc2 = new FakeLocalProtection("essai", 0x33);
        using (var restored = OffDomainIdentity.Open(OffDomainIdentity.Restore(record, code, pc2), pc2))
            Assert.Equal(record.AgreementPublicKey, restored.AgreementPublicKey);

        var tpm = new FakeLocalProtection("tpm", 0x77);
        using (var moved = OffDomainIdentity.Open(OffDomainIdentity.Reprotect(local, _pc, tpm), tpm))
            Assert.True(moved.IsHybrid);
    }

    [Fact]
    public void HybridEnvelopeOpensOnlyForItsRecipient()
    {
        var (alice, aliceLocal, _) = Hybrid("Alice");
        var (_, bobLocal, _) = Hybrid("Bob");
        var (_, legacyLocal, _) = OffDomainIdentity.Create("Léa", _pc, TestData.FastArgon, hybrid: false);
        var secret = RandomNumberGenerator.GetBytes(32);
        var blob = OffDomainIdentity.Wrap(alice.Sid, alice.AgreementPublicKey!, secret);
        Assert.True(PostQuantum.IsEnvelope(blob));
        Assert.True(OffDomainIdentity.IsEnvelope(blob));

        using var a = OffDomainIdentity.Open(aliceLocal, _pc);
        using var b = OffDomainIdentity.Open(bobLocal, _pc);
        using var l = OffDomainIdentity.Open(legacyLocal, _pc);
        Assert.Equal(secret, OffDomainIdentity.TryUnwrap(a, blob));
        Assert.Null(OffDomainIdentity.TryUnwrap(b, blob));
        Assert.Null(OffDomainIdentity.TryUnwrap(l, blob));

        // Enveloppe faite pour un autre identifiant avec la même clé : refusée (le contexte porte l'identifiant).
        var misdirected = OffDomainIdentity.Wrap("K-" + new string('0', 32), alice.AgreementPublicKey!, secret);
        Assert.Null(OffDomainIdentity.TryUnwrap(a, misdirected));

        blob[^1] ^= 1;
        Assert.Null(OffDomainIdentity.TryUnwrap(a, blob));
    }

    [Fact]
    public void MixedKindsInARecordAreRefused()
    {
        var (hybrid, _, _) = Hybrid("Alice");
        var (legacy, _, _) = OffDomainIdentity.Create("Bob", _pc, TestData.FastArgon, hybrid: false);
        // Clé d'échange d'une autre sorte : refusée même avant la signature.
        Assert.Throws<InvalidDataException>(() => OffDomainIdentity.Verify(hybrid with { AgreementPublicKey = legacy.AgreementPublicKey }));
        Assert.Throws<InvalidDataException>(() => OffDomainIdentity.Verify(legacy with { AgreementPublicKey = hybrid.AgreementPublicKey }));
    }

    [Fact]
    public void FolderWithHybridAndLegacyMembers()
    {
        var store = new IdentityStore(TestData.TempDir());
        var (alice, aliceLocal, _) = Hybrid("Alice");
        var (bob, bobLocal, _) = OffDomainIdentity.Create("Bob", _pc, TestData.FastArgon, hybrid: false);
        store.PublishOffDomain(alice);
        store.PublishOffDomain(bob);

        using var a = OffDomainIdentity.Open(aliceLocal, _pc);
        using var b = OffDomainIdentity.Open(bobLocal, _pc);
        var asAlice = new IdentityProtector(null, store, a);
        var (record, ring) = FolderKeys.Create(asAlice, a.Signing, [TestData.Recovery.Public], "Projet");
        var journal = FolderJournal.Create(TestData.TempDir(), record);
        journal.Append(FolderKeys.AddMember(journal.Current, ring, bob.Sid, Role.Writer, bob.PublicKey, asAlice, a.Signing));

        using var bobRing = FolderKeys.Unlock(journal.Current, new IdentityProtector(null, store, b));
        Assert.Equal(ring.Current, bobRing.Current);
        Assert.True(PostQuantum.IsEnvelope(journal.Current.Member(alice.Sid)!.Envelope));
        Assert.False(PostQuantum.IsEnvelope(journal.Current.Member(bob.Sid)!.Envelope));
        Assert.Equal(2, FolderJournal.Load(journal.Folder, journal.Entries[0].Hash()).Entries.Count);
    }

    [Fact]
    public void HybridRecoveryKeyUnlocksFolderAndSignsNotices()
    {
        var (pub, priv, code) = RecoveryKeys.Generate("Responsable", TestData.FastArgon, hybrid: true);
        Assert.True(RecoveryKeys.IsHybrid(pub.PublicKey));
        Assert.Equal(48, pub.Fingerprint.Length);

        using var owner = new User("S-1-5-21-1-1-1-1001");
        var (record, ring) = FolderKeys.Create(owner.Protector, owner.Key, [pub, TestData.Recovery.Public], "Cardiologie");
        Assert.True(PostQuantum.IsEnvelope(record.Recovery[0].Envelope));
        var folder = TestData.TempDir();
        var journal = FolderJournal.Create(folder, record);

        using var key = RecoveryKeys.Open(priv, code);
        Assert.True(key.IsHybrid);
        Assert.Equal(pub.PublicKey, key.PublicKey);
        using (var recovered = FolderKeys.UnlockWithRecovery(journal.Current, key))
            Assert.Equal(ring.Current, recovered.Current);
        Assert.True(FolderKeys.RecoveryMatches(journal.Current, key, ring));

        var notice = RecoveryNotices.Create(journal.Current.FolderId, key, "Responsable", "a.txt", null);
        Assert.Null(RecoveryNotices.Problem(notice, journal));
        Assert.NotNull(RecoveryNotices.Problem(notice with { Target = "b.txt" }, journal));
    }

    [Fact]
    public void TamperedHybridRecoveryFileIsRefused()
    {
        var (_, priv, code) = RecoveryKeys.Generate("Responsable", TestData.FastArgon, hybrid: true);
        var (otherPub, _, _) = RecoveryKeys.Generate("Autre", TestData.FastArgon, hybrid: true);
        Assert.ThrowsAny<Exception>(() => RecoveryKeys.Open(priv with { PublicKey = otherPub.PublicKey }, code));
    }
}
