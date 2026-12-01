using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;

namespace Algosafe.Tests;

public class ServiceListTests
{
    private static readonly RecoveryPublicKey CadreA = Fake("Cadre A");
    private static readonly RecoveryPublicKey CadreB = Fake("Cadre B");
    private static readonly RecoveryPublicKey Pole = Fake("Responsable des services");

    /// <summary>Clé publique RSA réelle (les enveloppes de récupération en ont besoin), sans code papier.</summary>
    private static RecoveryPublicKey Fake(string label)
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        return new RecoveryPublicKey(label, rsa.ExportSubjectPublicKeyInfo());
    }

    private sealed class World : IDisposable
    {
        public User PoleUser = new("S-1-5-21-9-9-9-500");
        public User A = new("S-1-5-21-9-9-9-501");
        public User B = new("S-1-5-21-9-9-9-502");
        public User Nurse = new("S-1-5-21-9-9-9-503");
        public ServiceDirectory Dir;

        public World()
        {
            Dir = ServiceDirectory.Create(TestData.TempDir(), ServiceRules.Create(PoleUser.Key, PoleUser.Sid, Pole, TestData.Recovery.Public));
            Sign(PoleUser, ServiceRules.AddService(Dir.Current, "Cardiologie", A.Sid, A.Key.PublicKey, CadreA));
            Sign(PoleUser, ServiceRules.AddService(Dir.Current, "Pneumologie", B.Sid, B.Key.PublicKey, CadreB));
        }

        public void Sign(User u, ServiceListRecord next) => Dir.Append(ServiceRules.Sign(next, u.Sid, u.Key));
        public void Dispose() { PoleUser.Dispose(); A.Dispose(); B.Dispose(); Nurse.Dispose(); }
    }

    [Fact]
    public void ListIsVerifiedFromItsFirstVersionAndPinned()
    {
        using var w = new World();
        var loaded = ServiceDirectory.Load(w.Dir.Path, w.Dir.Versions[0].Hash());
        Assert.Equal(3, loaded.Versions.Count);
        Assert.Equal(["Cadre A", "Responsable des services", "Responsable de service"], loaded.Current.RecoveryFor("cardiologie")!.Select(r => r.Label).ToArray());
        Assert.Throws<InvalidDataException>(() => ServiceDirectory.Load(w.Dir.Path, new byte[32]));
    }

    [Fact]
    public void CadreManagesOnlyTheMembersOfTheirService()
    {
        using var w = new World();
        w.Sign(w.A, ServiceRules.SetMember(w.Dir.Current, "Cardiologie", w.Nurse.Sid, true));
        Assert.Contains(w.Nurse.Sid, w.Dir.Current.Service("Cardiologie")!.Members);
        Assert.Throws<InvalidDataException>(() => w.Sign(w.A, ServiceRules.SetMember(w.Dir.Current, "Pneumologie", w.Nurse.Sid, true)));
        Assert.Throws<InvalidDataException>(() => w.Sign(w.A, ServiceRules.ChangeCadre(w.Dir.Current, "Cardiologie", w.Nurse.Sid, w.Nurse.Key.PublicKey, CadreB)));
        Assert.Throws<InvalidDataException>(() => w.Sign(w.Nurse, ServiceRules.SetMember(w.Dir.Current, "Cardiologie", w.Nurse.Sid, false)));
    }

    [Fact]
    public void SharedAccountIsChosenWhenAddingAMemberAndSigned()
    {
        using var w = new World();
        using var station = new User("S-1-5-21-9-9-9-700");
        w.Sign(w.A, ServiceRules.SetMember(w.Dir.Current, "Cardiologie", w.Nurse.Sid, true));
        w.Sign(w.A, ServiceRules.SetMember(w.Dir.Current, "Cardiologie", station.Sid, true, shared: true));
        var card = w.Dir.Current.Service("Cardiologie")!;
        Assert.True(card.IsShared(station.Sid));
        Assert.False(card.IsShared(w.Nurse.Sid));
        Assert.Equal([station.Sid], w.Dir.Current.SharedAccounts().ToArray());

        // Relu depuis le partage : le type fait partie de la version signée.
        var loaded = ServiceDirectory.Load(w.Dir.Path, w.Dir.Versions[0].Hash());
        Assert.True(loaded.Current.IsSharedAccount(station.Sid));

        // Changer le type, puis retirer le membre : le champ disparaît du JSON quand il est vide.
        w.Sign(w.A, ServiceRules.SetShared(w.Dir.Current, "Cardiologie", station.Sid, false));
        Assert.False(w.Dir.Current.IsSharedAccount(station.Sid));
        Assert.DoesNotContain("sharedMembers", System.Text.Encoding.UTF8.GetString(w.Dir.Current.ToJson()));
        w.Sign(w.A, ServiceRules.SetShared(w.Dir.Current, "Cardiologie", station.Sid, true));
        w.Sign(w.A, ServiceRules.SetMember(w.Dir.Current, "Cardiologie", station.Sid, false));
        Assert.Null(w.Dir.Current.Service("Cardiologie")!.SharedMembers);
    }

    [Fact]
    public void SharedAccountRulesAreEnforced()
    {
        using var w = new World();
        // Un responsable désigne une personne.
        Assert.Throws<InvalidOperationException>(() => ServiceRules.SetMember(w.Dir.Current, "Pneumologie", w.A.Sid, true, shared: true));
        w.Sign(w.A, ServiceRules.SetMember(w.Dir.Current, "Cardiologie", w.Nurse.Sid, true, shared: true));
        Assert.Throws<InvalidDataException>(() => ServiceRules.ChangeCadre(w.Dir.Current, "Pneumologie", w.Nurse.Sid, w.Nurse.Key.PublicKey, CadreB));
        // Un autre responsable de service ne change pas le type d'un membre de Cardiologie.
        Assert.Throws<InvalidDataException>(() => w.Sign(w.B, ServiceRules.SetShared(w.Dir.Current, "Cardiologie", w.Nurse.Sid, false)));
        // Version falsifiée : identifiant partagé qui n'est pas membre.
        Assert.Throws<InvalidDataException>(() => ServiceRules.Next(w.Dir.Current, "falsifié", c => c with
        {
            Services = c.Services.Select(s => s.Name == "Pneumologie" ? s with { SharedMembers = ["S-1-5-21-9-9-9-999"] } : s).ToList(),
        }));
    }

    [Fact]
    public void TwoCadresCanReplaceALostPoleKeyButNotOne()
    {
        using var w = new World();
        using var newPole = new User("S-1-5-21-9-9-9-600");
        var draft = ServiceRules.ChangePole(w.Dir.Current, newPole.Sid, newPole.Key.PublicKey, Fake("Nouveau pôle"));
        var once = ServiceRules.Sign(draft, w.A.Sid, w.A.Key);
        Assert.Throws<InvalidDataException>(() => w.Dir.Append(once));
        w.Dir.Append(ServiceRules.Sign(once, w.B.Sid, w.B.Key));
        Assert.Equal(newPole.Sid, w.Dir.Current.PoleSid);
        // Deux cadres ne peuvent pas en profiter pour changer autre chose.
        var sneaky = ServiceRules.Sign(ServiceRules.Sign(ServiceRules.SetLastResort(w.Dir.Current, null), w.A.Sid, w.A.Key), w.B.Sid, w.B.Key);
        Assert.Throws<InvalidDataException>(() => w.Dir.Append(sneaky));
    }

    [Fact]
    public void NewCadreLeadsAdminsToRewrapTheFolder()
    {
        using var w = new World();
        using var owner = new User("S-1-5-21-9-9-9-700");
        var dir = TestData.TempDir();
        var list = w.Dir.Current;
        var (genesis, ring) = FolderKeys.Create(owner.Protector, owner.Key, list.RecoveryFor("Cardiologie")!, "Cardiologie");
        var journal = FolderJournal.Create(dir, FolderKeys.WithServiceList(genesis, list.Sequence, owner.Key));

        // Changement de responsable de service, puis ré-emballage par le propriétaire.
        using var newCadre = new User("S-1-5-21-9-9-9-504");
        w.Sign(w.PoleUser, ServiceRules.ChangeCadre(w.Dir.Current, "Cardiologie", newCadre.Sid, newCadre.Key.PublicKey, Fake("Cadre A2")));
        var expected = w.Dir.Current.RecoveryFor("Cardiologie")!;
        var (next, newRing) = FolderKeys.Rewrap(journal.Current, ring, expected, "Cardiologie", w.Dir.Current.Sequence, owner.Protector, owner.Key);
        journal.Append(next);
        Assert.Equal(2u, next.KeyVersion);

        var reloaded = FolderJournal.Load(dir, null, w.Dir.At);
        Assert.Contains(reloaded.Current.Recovery, r => r.Label == "Cadre A2");
        Assert.DoesNotContain(reloaded.Current.Recovery, r => r.Label == "Cadre A");
        ring.Dispose(); newRing.Dispose();
    }

    [Fact]
    public void RecoveryKeysCannotBeSwappedOutsideTheServiceList()
    {
        using var w = new World();
        using var owner = new User("S-1-5-21-9-9-9-700");
        var dir = TestData.TempDir();
        var list = w.Dir.Current;
        var (genesis, ring) = FolderKeys.Create(owner.Protector, owner.Key, list.RecoveryFor("Cardiologie")!, "Cardiologie");
        var journal = FolderJournal.Load(FolderJournal.Create(dir, genesis).Folder, null, w.Dir.At);

        // Sans référence à la liste : refusé.
        var mine = Fake("Clé de l'administrateur");
        Assert.Throws<InvalidDataException>(() => journal.Append(
            FolderKeys.Rewrap(journal.Current, ring, [mine], "Cardiologie", null, owner.Protector, owner.Key).Record));
        // Avec une référence mais des clés qui ne correspondent pas : refusé.
        Assert.Throws<InvalidDataException>(() => journal.Append(
            FolderKeys.Rewrap(journal.Current, ring, [mine], "Cardiologie", list.Sequence + 1, owner.Protector, owner.Key).Record));
        ring.Dispose();
    }

    [Fact]
    public void OldFolderEntriesKeepTheirExactBytes()
    {
        using var owner = new User("S-1-5-21-9-9-9-700");
        var (genesis, ring) = FolderKeys.Create(owner.Protector, owner.Key, [TestData.Recovery.Public], "Essai");
        ring.Dispose();
        Assert.DoesNotContain("serviceListSequence", System.Text.Encoding.UTF8.GetString(genesis.ToJson()));
        FolderKeys.VerifyGenesis(FolderKeyRecord.FromJson(genesis.ToJson()));
    }
}
