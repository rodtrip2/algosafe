using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Services;

namespace Algosafe.Tests;

/// <summary>Identités certifiées dans le parc (0.43.0) : une vérification de l'empreinte par personne, pour tout le parc.</summary>
public class IdentityCertificateTests
{
    private sealed class Env : IDisposable
    {
        public User Owner = new("S-1-5-21-7-7-7-1001");
        public User Colleague = new("S-1-5-21-7-7-7-1002");
        public User Manager = new("S-1-5-21-7-7-7-1003");
        public User Other = new("S-1-5-21-7-7-7-1004");
        public string Dir = TestData.TempDir();
        public IdentityStore Store;

        public Env()
        {
            Store = new IdentityStore(Path.Combine(Dir, "annuaire"));
            foreach (var u in new[] { Owner, Colleague, Manager, Other }) Store.Create(u.Protector);
            using var ownerKey = Store.OpenOwn(Owner.Protector);
            var (genesis, ring) = FolderKeys.Create(Owner.Protector, ownerKey, [TestData.Recovery.Public], "Essai");
            ring.Dispose();
            FolderJournal.Create(Path.Combine(Dir, "dossier"), genesis);
        }

        public FolderAccess As(User u) => new(() => FolderJournal.Load(Path.Combine(Dir, "dossier")), u.Protector, Store);
        public byte[] KeyOf(User u) => Store.Find(u.Sid)!.PublicKey;
        public string FingerprintOf(User u) => FolderAccess.Fingerprint(KeyOf(u));

        /// <summary>Réglages du parc dont <paramref name="installer"/> est l'installateur (clé de son identité).</summary>
        public FleetRecord FleetOf(User installer)
        {
            using var key = Store.OpenOwn(installer.Protector);
            return FleetRules.Create(key, installer.Sid, "Installateur");
        }

        /// <summary>Liste des services : <see cref="Owner"/> responsable des services, <paramref name="cadre"/> responsable du service « Soins » avec <paramref name="members"/>.</summary>
        public ServiceListRecord ServicesWith(User cadre, params User[] members)
        {
            using var poleKey = Store.OpenOwn(Owner.Protector);
            var list = ServiceRules.Create(poleKey, Owner.Sid, TestData.Recovery.Public, null);
            list = ServiceRules.AddService(list, "Soins", cadre.Sid, KeyOf(cadre), TestData.Recovery.Public);
            foreach (var m in members) list = ServiceRules.SetMember(list, "Soins", m.Sid, member: true);
            return list;
        }

        public void Dispose() { Owner.Dispose(); Colleague.Dispose(); Manager.Dispose(); Other.Dispose(); }
    }

    [Fact]
    public void AnInstallerCertifiesOnceAndMembersAddWithoutTheFingerprint()
    {
        using var e = new Env();
        var trust = new CertificationTrust(e.FleetOf(e.Manager), null);
        // Sans réglages du parc ni liste des services : personne ne certifie, l'empreinte reste exigée.
        Assert.Throws<UnauthorizedAccessException>(() => e.As(e.Manager).Certify(e.Colleague.Sid, e.FingerprintOf(e.Colleague), CertificationTrust.None, DateTimeOffset.UtcNow));
        Assert.Throws<UnauthorizedAccessException>(() => e.As(e.Owner).AddCertified(e.Colleague.Sid, Role.Reader, trust));
        // Mauvaise empreinte : pas de certificat.
        Assert.Throws<UnauthorizedAccessException>(() => e.As(e.Manager).Certify(e.Colleague.Sid, "0000 0000 0000 0000", trust, DateTimeOffset.UtcNow));
        // Un non-installateur ne certifie pas.
        Assert.Throws<UnauthorizedAccessException>(() => e.As(e.Other).Certify(e.Colleague.Sid, e.FingerprintOf(e.Colleague), trust, DateTimeOffset.UtcNow));
        // On ne se certifie pas soi-même.
        Assert.False(e.As(e.Manager).CanCertify(e.Manager.Sid, trust));

        e.As(e.Manager).Certify(e.Colleague.Sid, e.FingerprintOf(e.Colleague), trust, DateTimeOffset.UtcNow);
        var owner = e.As(e.Owner);
        Assert.NotNull(owner.CertificateOf(e.Colleague.Sid, trust));
        // Le certificat ne vaut que si son auteur est installateur dans les réglages épinglés sur ce poste.
        Assert.Null(owner.CertificateOf(e.Colleague.Sid, new CertificationTrust(e.FleetOf(e.Other), null)));
        Assert.Throws<UnauthorizedAccessException>(() => owner.AddCertified(e.Colleague.Sid, Role.Reader, CertificationTrust.None));
        owner.AddCertified(e.Colleague.Sid, Role.Writer, trust);
        Assert.Equal(Role.Writer, owner.Current.Member(e.Colleague.Sid)!.Role);
        Assert.False(owner.OwnKeyMismatch(e.KeyOf(e.Owner)));
        Assert.True(owner.OwnKeyMismatch(e.KeyOf(e.Other)));
    }

    [Fact]
    public void ACertificateOnlyCoversTheKeyThatWasChecked()
    {
        using var e = new Env();
        var trust = new CertificationTrust(e.FleetOf(e.Manager), null);
        var certificates = CertificateStore.For(e.Store);
        // Certificat d'une autre clé que celle de l'annuaire (fiche remplacée depuis, clé glissée) : sans effet.
        using (var managerKey = e.Store.OpenOwn(e.Manager.Protector))
            certificates.Certify(e.Colleague.Sid, e.KeyOf(e.Other), managerKey, e.Manager.Sid, DateTimeOffset.UtcNow);
        Assert.Null(e.As(e.Owner).CertificateOf(e.Colleague.Sid, trust));
        Assert.Throws<UnauthorizedAccessException>(() => e.As(e.Owner).AddCertified(e.Colleague.Sid, Role.Reader, trust));
        // Certificat falsifié (signé par une clé qui n'est pas celle de l'installateur) : ignoré.
        using (var otherKey = e.Store.OpenOwn(e.Other.Protector))
        {
            var forged = certificates.Certify(e.Colleague.Sid, e.KeyOf(e.Colleague), otherKey, e.Other.Sid, DateTimeOffset.UtcNow);
            File.WriteAllBytes(Path.Combine(certificates.Directory, $"{e.Colleague.Sid}.{e.Manager.Sid}.json"),
                (forged with { CertifierSid = e.Manager.Sid }).ToJson());
        }
        Assert.Null(e.As(e.Owner).CertificateOf(e.Colleague.Sid, trust));
    }

    [Fact]
    public void ManagersCertifyOnlyTheMembersOfTheirDepartment()
    {
        using var e = new Env();
        var trust = new CertificationTrust(null, e.ServicesWith(e.Manager, e.Colleague));
        // Responsable du service : ses membres seulement.
        Assert.True(e.As(e.Manager).CanCertify(e.Colleague.Sid, trust));
        Assert.False(e.As(e.Manager).CanCertify(e.Other.Sid, trust));
        Assert.Throws<UnauthorizedAccessException>(() => e.As(e.Manager).Certify(e.Other.Sid, e.FingerprintOf(e.Other), trust, DateTimeOffset.UtcNow));
        e.As(e.Manager).Certify(e.Colleague.Sid, e.FingerprintOf(e.Colleague), trust, DateTimeOffset.UtcNow);
        Assert.NotNull(e.As(e.Owner).CertificateOf(e.Colleague.Sid, trust));
        // Le responsable des services certifie tout le monde.
        Assert.True(e.As(e.Owner).CanCertify(e.Other.Sid, trust));
        // Le responsable n'est plus celui du service : son certificat ne vaut plus.
        Assert.Null(e.As(e.Owner).CertificateOf(e.Colleague.Sid, new CertificationTrust(null, e.ServicesWith(e.Other, e.Colleague))));
    }

    [Fact]
    public void AManagerCannotCertifySomeoneWhoHoldsARole()
    {
        using var e = new Env();
        // Le responsable du service inscrit l'installateur (Other) comme membre de son service : son certificat ne vaut pas.
        var fleet = e.FleetOf(e.Other);
        var trust = new CertificationTrust(fleet, e.ServicesWith(e.Manager, e.Colleague, e.Other));
        Assert.True(e.As(e.Manager).CanCertify(e.Colleague.Sid, trust));
        Assert.False(e.As(e.Manager).CanCertify(e.Other.Sid, trust));
        // Le responsable des services et l'installateur, eux, le peuvent.
        Assert.True(e.As(e.Owner).CanCertify(e.Other.Sid, trust));
    }
}
