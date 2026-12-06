using Algosafe.Core.Crypto;
using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;

namespace Algosafe.Tests;

/// <summary>Clé post-quantique des comptes du domaine : enveloppes imbriquées (hybride autour de DPAPI-NG).</summary>
public class DomainPostQuantumTests
{
    private readonly FakeLocalProtection _pc = new();

    private sealed record Account(User User, IdentityRecord Record, IdentityProtector Protector);

    private static IdentityStore NewStore() => new(TestData.TempDir()) { OwnGuard = null };

    private static Account Domain(IdentityStore store, string sid)
    {
        var user = new User(sid);
        var record = new IdentityRecord(sid, user.Key.PublicKey, user.Protector.Protect(sid, user.Key.ExportPrivate()));
        Directory.CreateDirectory(store.Directory);
        File.WriteAllText(Path.Combine(store.Directory, sid + ".json"), System.Text.Json.JsonSerializer.Serialize(record,
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }));
        return new Account(user, store.Find(sid)!, new IdentityProtector(user.Protector, store, null));
    }

    private Account WithPostQuantum(IdentityStore store, Account a, out LocalPostQuantumKey local, out string code)
    {
        (var record, local, code) = DomainPostQuantum.Create(a.Record, a.User.Key, _pc, TestData.FastArgon);
        store.PublishPostQuantum(record);
        var key = DomainPostQuantum.Open(local, _pc);
        return a with { Record = record, Protector = new IdentityProtector(a.User.Protector, store, null) { DomainPostQuantumKey = key } };
    }

    [Fact]
    public void KeyIsSignedRestorableAndReprotectable()
    {
        var store = NewStore();
        var claire = Domain(store, "S-1-5-21-1-1-1-1001");
        var (record, local, code) = DomainPostQuantum.Create(claire.Record, claire.User.Key, _pc, TestData.FastArgon);
        Assert.Equal(record.AgreementPublicKey, DomainPostQuantum.VerifiedPublicKey(record));
        Assert.Null(DomainPostQuantum.VerifiedPublicKey(claire.Record));

        var pc2 = new FakeLocalProtection("essai", 0x44);
        var restored = DomainPostQuantum.Restore(record, code, pc2);
        Assert.Equal(DomainPostQuantum.Open(local, _pc), DomainPostQuantum.Open(restored, pc2));
        var wrong = code.Replace('1', '7').Replace('2', '1');
        if (wrong != code) Assert.Throws<UnauthorizedAccessException>(() => DomainPostQuantum.Restore(record, wrong, pc2));

        var tpm = new FakeLocalProtection("tpm", 0x77);
        Assert.Equal(DomainPostQuantum.Open(local, _pc), DomainPostQuantum.Open(DomainPostQuantum.Reprotect(local, _pc, tpm), tpm));
    }

    [Fact]
    public void ForgedKeysAreNotTrusted()
    {
        var store = NewStore();
        var claire = Domain(store, "S-1-5-21-1-1-1-1001");
        var marc = Domain(store, "S-1-5-21-1-1-1-1002");
        var (marcPq, _, _) = DomainPostQuantum.Create(marc.Record, marc.User.Key, _pc, TestData.FastArgon);
        // Clé de Marc collée dans la fiche de Claire : signature (qui porte le SID) invalide.
        Assert.Null(DomainPostQuantum.VerifiedPublicKey(claire.Record with { AgreementPublicKey = marcPq.AgreementPublicKey, AgreementSignature = marcPq.AgreementSignature }));
        Assert.Throws<InvalidOperationException>(() => DomainPostQuantum.Create(claire.Record, marc.User.Key, _pc, TestData.FastArgon));
        Assert.Throws<InvalidDataException>(() => store.PublishPostQuantum(claire.Record with { AgreementPublicKey = marcPq.AgreementPublicKey, AgreementSignature = marcPq.AgreementSignature }));
    }

    [Fact]
    public void NestedEnvelopeNeedsBothTheAccountAndThePostQuantumKey()
    {
        var store = NewStore();
        var claire = Domain(store, "S-1-5-21-1-1-1-1001");
        var marc = WithPostQuantum(store, Domain(store, "S-1-5-21-1-1-1-1002"), out _, out _);

        var (record, ring) = FolderKeys.Create(claire.Protector, claire.User.Key, [TestData.Recovery.Public], "Cardiologie");
        var journal = FolderJournal.Create(TestData.TempDir(), record);
        journal.Append(FolderKeys.AddMember(journal.Current, ring, marc.User.Sid, Role.Writer, marc.User.Key.PublicKey, claire.Protector, claire.User.Key));

        var envelope = journal.Current.Member(marc.User.Sid)!.Envelope;
        Assert.True(PostQuantum.IsEnvelope(envelope));
        Assert.False(PostQuantum.IsEnvelope(journal.Current.Member(claire.User.Sid)!.Envelope)); // Claire n'a pas de clé post-quantique

        using (var marcRing = FolderKeys.Unlock(journal.Current, marc.Protector))
            Assert.Equal(ring.Current, marcRing.Current);
        // Compte de Marc sans sa clé post-quantique (nouveau poste pas encore restauré) : refusé.
        Assert.Throws<UnauthorizedAccessException>(() => FolderKeys.Unlock(journal.Current, new IdentityProtector(marc.User.Protector, store, null)));
        // Clé post-quantique de Marc sans son compte : l'enveloppe intérieure reste au nom de Marc.
        var thief = new IdentityProtector(new InsecureSimulationProtector("S-1-5-21-1-1-1-1666"), store, null) { DomainPostQuantumKey = marc.Protector.DomainPostQuantumKey };
        Assert.Null(thief.TryUnprotect(envelope));
    }

    [Fact]
    public void ForgedRecordOnlyFallsBackToDpapi()
    {
        var store = NewStore();
        var claire = Domain(store, "S-1-5-21-1-1-1-1001");
        var marc = Domain(store, "S-1-5-21-1-1-1-1002");
        // Mallory remplace la fiche de Marc par une fiche de sa propre clé de signature, avec sa clé post-quantique.
        using var mallory = new User("S-1-5-21-1-1-1-1666");
        var forgedBase = new IdentityRecord(marc.User.Sid, mallory.Key.PublicKey, []);
        var (forged, _, _) = DomainPostQuantum.Create(forgedBase, mallory.Key, _pc, TestData.FastArgon);
        File.WriteAllText(Path.Combine(store.Directory, marc.User.Sid + ".json"), System.Text.Json.JsonSerializer.Serialize(forged,
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }));

        var (record, ring) = FolderKeys.Create(claire.Protector, claire.User.Key, [TestData.Recovery.Public], "Cardiologie");
        var journal = FolderJournal.Create(TestData.TempDir(), record);
        // La liste d'accès connaît la vraie clé de signature de Marc : la fiche falsifiée est ignorée.
        journal.Append(FolderKeys.AddMember(journal.Current, ring, marc.User.Sid, Role.Writer, marc.User.Key.PublicKey, claire.Protector, claire.User.Key));
        Assert.False(PostQuantum.IsEnvelope(journal.Current.Member(marc.User.Sid)!.Envelope));
        using var marcRing = FolderKeys.Unlock(journal.Current, marc.Protector);
        Assert.Equal(ring.Current, marcRing.Current);
    }

    [Fact]
    public void MigrationRenewsTheKeyThenAsksForReencryption()
    {
        var store = NewStore();
        var claire = Domain(store, "S-1-5-21-1-1-1-1001");
        var marc = Domain(store, "S-1-5-21-1-1-1-1002");
        var (record, ring) = FolderKeys.Create(claire.Protector, claire.User.Key, [TestData.Recovery.Public], "Cardiologie");
        var journal = FolderJournal.Create(TestData.TempDir(), record);
        journal.Append(FolderKeys.AddMember(journal.Current, ring, marc.User.Sid, Role.Writer, marc.User.Key.PublicKey, claire.Protector, claire.User.Key));
        Assert.Empty(FolderKeys.PostQuantumUpgradable(journal.Current, claire.Protector));
        Assert.Null(FolderKeys.UpgradeToPostQuantum(journal.Current, ring, claire.Protector, claire.User.Key));
        Assert.Equal(0u, journal.RevokedBelow());

        // Marc reçoit sa clé post-quantique (réglage du parc) : l'agent de Claire renouvelle la clé du dossier.
        marc = WithPostQuantum(store, marc, out _, out _);
        Assert.Equal([marc.User.Sid], FolderKeys.PostQuantumUpgradable(journal.Current, claire.Protector).Select(m => m.Sid));
        var (next, newRing) = FolderKeys.UpgradeToPostQuantum(journal.Current, ring, claire.Protector, claire.User.Key)!.Value;
        journal.Append(next);
        Assert.Equal(record.KeyVersion + 1, next.KeyVersion);
        Assert.True(PostQuantum.IsEnvelope(next.Member(marc.User.Sid)!.Envelope));
        Assert.Equal(Role.Writer, next.Member(marc.User.Sid)!.Role);
        Assert.Equal(next.KeyVersion, journal.RevokedBelow()); // fichiers existants à rechiffrer
        Assert.Empty(FolderKeys.PostQuantumUpgradable(next, claire.Protector));
        var (done, total) = FolderKeys.PostQuantumCoverage(next);
        Assert.Equal(3, total);
        Assert.Equal(Algosafe.Core.Recovery.RecoveryKeys.IsHybrid(TestData.Recovery.Public.PublicKey) ? 2 : 1, done);

        using var marcRing = FolderKeys.Unlock(journal.Current, marc.Protector);
        Assert.Equal(newRing.Current, marcRing.Current);
        Assert.Equal(ring.Current, marcRing.ForVersion(record.KeyVersion)); // anciennes versions toujours lisibles
        newRing.Dispose();
    }

    [Fact]
    public void RecoveryKeyUpgradeKeepsTheCodeAndOldEnvelopes()
    {
        var (pub, priv, code) = Algosafe.Core.Recovery.RecoveryKeys.Generate("Cadre", TestData.FastArgon, hybrid: false);
        var secret = new byte[32]; secret[0] = 42;
        var oldEnvelope = Algosafe.Core.Recovery.RecoveryKeys.Wrap(pub.PublicKey, secret);

        var (newPub, newPriv) = Algosafe.Core.Recovery.RecoveryKeys.Upgrade(priv, code);
        Assert.True(Algosafe.Core.Recovery.RecoveryKeys.IsHybrid(newPub.PublicKey));
        Assert.Equal(pub.PublicKey, Algosafe.Core.Recovery.RecoveryKeys.RsaPublicKey(newPub.PublicKey)); // même clé RSA (avis signés)
        Assert.Equal(48, newPub.Fingerprint.Length);
        var newEnvelope = Algosafe.Core.Recovery.RecoveryKeys.Wrap(newPub.PublicKey, secret);
        Assert.True(PostQuantum.IsEnvelope(newEnvelope));

        using var opened = Algosafe.Core.Recovery.RecoveryKeys.Open(newPriv, code);
        Assert.Equal(secret, opened.Unwrap(oldEnvelope));
        Assert.Equal(secret, opened.Unwrap(newEnvelope));
        Assert.Throws<UnauthorizedAccessException>(() => Algosafe.Core.Recovery.RecoveryKeys.Upgrade(priv, "0".PadLeft(48, '0') == code ? "1".PadLeft(48, '1') : "0".PadLeft(48, '0')));
        Assert.Throws<InvalidOperationException>(() => Algosafe.Core.Recovery.RecoveryKeys.Upgrade(newPriv, code));

        // Fichiers : la clé privée est réécrite à sa place, la clé publique à côté, l'ancienne gardée.
        var dir = TestData.TempDir();
        var path = Path.Combine(dir, "Cadre.prive.json");
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(priv, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }));
        var pubPath = Algosafe.Core.Recovery.RecoveryKeyFiles.Upgrade(path, code);
        Assert.Equal(Path.Combine(dir, "Cadre.pub.json"), pubPath);
        Assert.True(Algosafe.Core.Recovery.RecoveryKeys.IsHybrid(Algosafe.Core.Recovery.RecoveryKeyFiles.ReadPublic(pubPath).PublicKey));
        Assert.True(File.Exists(Path.Combine(dir, "Cadre.prive.ancienne.json")));
        using var reopened = Algosafe.Core.Recovery.RecoveryKeys.Open(Algosafe.Core.Recovery.RecoveryKeyFiles.ReadPrivate(path), code);
        Assert.True(reopened.IsHybrid);
    }

    [Fact]
    public void FleetSettingIsOptionalStrictAndDescribed()
    {
        Assert.DoesNotContain("postQuantum", System.Text.Json.JsonSerializer.Serialize(FleetSettings.None,
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }));
        var on = new FleetSettings { PostQuantum = true };
        Assert.True(FleetSettings.Strictest(on, new FleetSettings { PostQuantum = false }).PostQuantum);
        Assert.True(FleetSettings.None.With(on).PostQuantum);
        Assert.Contains("post-quantique", on.DescribeIn(english: false));
    }
}
