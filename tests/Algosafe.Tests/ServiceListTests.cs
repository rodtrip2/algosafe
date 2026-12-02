using Algosafe.Core.Fleet;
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

    /// <summary>
    /// Régression 0.15.0 à 0.15.4 : la propriété calculée PoleList partait dans le JSON (« poleList »), donc dans les octets
    /// signés et l'empreinte ; une liste créée avant 0.15.0 était refusée (« La première version doit être signée… »).
    /// Sans pôle ni identifiant partagé, le JSON doit garder exactement les champs d'avant 0.14.0.
    /// </summary>
    [Fact]
    public void ListWithoutPolesKeepsTheFieldsOfOlderVersions()
    {
        using var w = new World();
        using var doc = System.Text.Json.JsonDocument.Parse(w.Dir.Current.ToJson());
        Assert.Equal(new[] { "format", "sequence", "poleSid", "poleSigningKey", "poleRecovery", "lastResort", "services", "change", "previousHash", "timestamp", "signatures" },
            doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(new[] { "name", "cadreSid", "cadreSigningKey", "cadreRecovery", "members" },
            doc.RootElement.GetProperty("services")[0].EnumerateObject().Select(p => p.Name).ToArray());
    }

    /// <summary>Une propriété calculée (sans accesseur set/init) d'un enregistrement signé ne doit jamais partir dans le JSON.</summary>
    [Theory]
    [InlineData(typeof(ServiceListRecord))]
    [InlineData(typeof(ServiceEntry))]
    [InlineData(typeof(PoleEntry))]
    public void ComputedPropertiesAreNotSerialized(Type type)
    {
        var leaking = type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.SetMethod is null && p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract")
            .Where(p => p.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute), false).Length == 0)
            .Select(p => p.Name).ToList();
        Assert.Empty(leaking);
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
    public void CadreImposesSettingsOnTheirMembersAndTheStrictestServiceWins()
    {
        using var w = new World();
        w.Sign(w.A, ServiceRules.SetMember(w.Dir.Current, "Cardiologie", w.Nurse.Sid, true));
        w.Sign(w.B, ServiceRules.SetMember(w.Dir.Current, "Pneumologie", w.Nurse.Sid, true));
        Assert.DoesNotContain("memberSettings", System.Text.Encoding.UTF8.GetString(w.Dir.Current.ToJson()));

        w.Sign(w.A, ServiceRules.SetMemberSettings(w.Dir.Current, "Cardiologie", w.Nurse.Sid, new FleetSettings(MaxOfflineDays: 30, Paranoid: false) { AutoStart = true }));
        w.Sign(w.B, ServiceRules.SetMemberSettings(w.Dir.Current, "Pneumologie", w.Nurse.Sid, new FleetSettings(MaxOfflineDays: 7, Paranoid: true) { PersonalFolders = false }));

        var loaded = ServiceDirectory.Load(w.Dir.Path, w.Dir.Versions[0].Hash());
        Assert.Equal(new FleetSettings(MaxOfflineDays: 7, Paranoid: true) { AutoStart = true, PersonalFolders = false }, loaded.Current.SettingsFor(w.Nurse.Sid));
        Assert.Equal(FleetSettings.None, loaded.Current.SettingsFor(w.A.Sid));

        // L'installateur garde le dernier mot : ses réglages passent devant ceux des responsables.
        Assert.Equal(new FleetSettings(MaxOfflineDays: 14, Paranoid: true) { AutoStart = true, PersonalFolders = false },
            loaded.Current.SettingsFor(w.Nurse.Sid).With(new FleetSettings(MaxOfflineDays: 14)));

        // Un responsable ne règle pas les membres d'un autre service, ni ce qui revient à l'installateur.
        Assert.Throws<InvalidDataException>(() => w.Sign(w.B, ServiceRules.SetMemberSettings(w.Dir.Current, "Cardiologie", w.Nurse.Sid, new FleetSettings(OfflineAllowed: false))));
        Assert.Throws<ArgumentException>(() => ServiceRules.SetMemberSettings(w.Dir.Current, "Cardiologie", w.Nurse.Sid, new FleetSettings(AutoUpdate: false)));
        Assert.Throws<ArgumentException>(() => ServiceRules.SetMemberSettings(w.Dir.Current, "Cardiologie", w.A.Sid, new FleetSettings(Paranoid: true)));
        Assert.Throws<InvalidDataException>(() => ServiceRules.SetMemberSettings(w.Dir.Current, "Cardiologie", w.Nurse.Sid, new FleetSettings(MaxOfflineDays: 9)));
        Assert.Throws<InvalidDataException>(() => ServiceRules.Next(w.Dir.Current, "falsifié", c => c with
        {
            Services = c.Services.Select(s => s.Name == "Cardiologie" ? s with { MemberSettings = [new FleetPerson(w.Nurse.Sid, new FleetSettings(OffDomain: true))] } : s).ToList(),
        }));

        // Le responsable des services peut aussi régler ; retirer le membre retire ses réglages.
        w.Sign(w.PoleUser, ServiceRules.SetMemberSettings(w.Dir.Current, "Pneumologie", w.Nurse.Sid, FleetSettings.None));
        w.Sign(w.A, ServiceRules.SetMember(w.Dir.Current, "Cardiologie", w.Nurse.Sid, false));
        Assert.DoesNotContain("memberSettings", System.Text.Encoding.UTF8.GetString(w.Dir.Current.ToJson()));
    }

    [Fact]
    public void MemberViewShowsEachOriginInOrderAndTheInstallerWins()
    {
        using var w = new World();
        w.Sign(w.A, ServiceRules.SetMember(w.Dir.Current, "Cardiologie", w.Nurse.Sid, true));
        w.Sign(w.A, ServiceRules.SetMemberSettings(w.Dir.Current, "Cardiologie", w.Nurse.Sid, new FleetSettings(MaxOfflineDays: 7, Paranoid: true)));
        var fleet = FleetRules.Create(w.PoleUser.Key, w.PoleUser.Sid, "Installateur");
        fleet = FleetRules.SetSettings(fleet, new FleetSettings(AutoUpdate: true), w.PoleUser.Key, w.PoleUser.Sid);
        fleet = FleetRules.SetPerson(fleet, w.Nurse.Sid, "Infirmière", new FleetSettings(Paranoid: false), w.PoleUser.Key, w.PoleUser.Sid);

        Assert.Equal(new FleetSettings(MaxOfflineDays: 7, Paranoid: false, AutoUpdate: true), MemberSettings.Effective(fleet, w.Dir.Current, w.Nurse.Sid));
        Assert.Equal(3, MemberSettings.Origins(fleet, w.Dir.Current, w.Nurse.Sid).Count);
        Assert.Contains(w.Nurse.Sid, MemberSettings.KnownPeople(fleet, w.Dir.Current));
        Assert.Equal(2, MemberSettings.Roles(fleet, w.Dir.Current, w.PoleUser.Sid).Count); // responsable des services + installateur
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

    // ---------- Pôles (0.15.0) ----------

    [Fact]
    public void PolesAreAbsentFromTheJsonUntilUsed()
    {
        using var w = new World();
        var json = System.Text.Encoding.UTF8.GetString(w.Dir.Current.ToJson());
        Assert.DoesNotContain("\"poles\"", json);
        Assert.DoesNotContain("\"pole\"", json);
    }

    [Fact]
    public void PoleManagerRecoversAndManagesOnlyTheDepartmentsOfTheirPole()
    {
        using var w = new World();
        using var poleCadre = new User("S-1-5-21-9-9-9-600");
        using var c = new User("S-1-5-21-9-9-9-601");
        var poleKey = Fake("Cadre de pôle");
        var cadreC = Fake("Cadre C");

        // Seul le responsable des services crée un pôle et y rattache un service.
        Assert.Throws<InvalidDataException>(() => w.Sign(w.A, ServiceRules.AddPole(w.Dir.Current, "Médecine", poleCadre.Sid, poleCadre.Key.PublicKey, poleKey)));
        w.Sign(w.PoleUser, ServiceRules.AddPole(w.Dir.Current, "Médecine", poleCadre.Sid, poleCadre.Key.PublicKey, poleKey));
        w.Sign(w.PoleUser, ServiceRules.SetServicePole(w.Dir.Current, "Cardiologie", "médecine"));
        Assert.Equal("Médecine", w.Dir.Current.Service("Cardiologie")!.Pole);

        // Récupération : responsable du service + responsable du pôle (au lieu du responsable des services) + dernier recours.
        Assert.Equal(["Cadre A", "Cadre de pôle", "Responsable de service"], w.Dir.Current.RecoveryFor("Cardiologie")!.Select(r => r.Label).ToArray());
        Assert.Equal(["Cadre B", "Responsable des services", "Responsable de service"], w.Dir.Current.RecoveryFor("Pneumologie")!.Select(r => r.Label).ToArray());

        // Le responsable de pôle : ajoute un service à son pôle, change son responsable et ses membres.
        w.Sign(poleCadre, ServiceRules.AddService(w.Dir.Current, "Gériatrie", c.Sid, c.Key.PublicKey, cadreC, "Médecine"));
        w.Sign(poleCadre, ServiceRules.ChangeCadre(w.Dir.Current, "Cardiologie", c.Sid, c.Key.PublicKey, cadreC));
        w.Sign(poleCadre, ServiceRules.SetMember(w.Dir.Current, "Gériatrie", w.Nurse.Sid, true));

        // … mais rien en dehors : service sans pôle, service hors pôle, sortie du pôle, pôles, haut de la liste.
        Assert.Throws<InvalidDataException>(() => w.Sign(poleCadre, ServiceRules.AddService(w.Dir.Current, "Urgences", c.Sid, c.Key.PublicKey, cadreC)));
        Assert.Throws<InvalidDataException>(() => w.Sign(poleCadre, ServiceRules.SetMember(w.Dir.Current, "Pneumologie", w.Nurse.Sid, true)));
        Assert.Throws<InvalidDataException>(() => w.Sign(poleCadre, ServiceRules.SetServicePole(w.Dir.Current, "Gériatrie", null)));
        Assert.Throws<InvalidDataException>(() => w.Sign(poleCadre, ServiceRules.AddPole(w.Dir.Current, "Chirurgie", c.Sid, c.Key.PublicKey, cadreC)));
        Assert.Throws<InvalidDataException>(() => w.Sign(poleCadre, ServiceRules.SetLastResort(w.Dir.Current, null)));

        // Relu depuis le partage avec l'empreinte d'origine : tout se vérifie.
        var loaded = ServiceDirectory.Load(w.Dir.Path, w.Dir.Versions[0].Hash());
        Assert.Equal(2, loaded.Current.Services.Count(s => s.Pole == "Médecine"));
    }

    [Fact]
    public void PoleManagerChangeAndRemovalAreReservedToTheDepartmentsManager()
    {
        using var w = new World();
        using var poleCadre = new User("S-1-5-21-9-9-9-600");
        using var other = new User("S-1-5-21-9-9-9-602");
        w.Sign(w.PoleUser, ServiceRules.AddPole(w.Dir.Current, "Médecine", poleCadre.Sid, poleCadre.Key.PublicKey, Fake("Cadre de pôle")));
        w.Sign(w.PoleUser, ServiceRules.SetServicePole(w.Dir.Current, "Cardiologie", "Médecine"));
        Assert.Throws<InvalidDataException>(() => w.Sign(poleCadre, ServiceRules.ChangePoleManager(w.Dir.Current, "Médecine", other.Sid, other.Key.PublicKey, Fake("Autre"))));
        Assert.Throws<InvalidOperationException>(() => ServiceRules.RemovePole(w.Dir.Current, "Médecine"));
        w.Sign(w.PoleUser, ServiceRules.ChangePoleManager(w.Dir.Current, "Médecine", other.Sid, other.Key.PublicKey, Fake("Autre")));
        Assert.Equal("Autre", w.Dir.Current.RecoveryFor("Cardiologie")![1].Label);
        // L'ancien responsable de pôle ne signe plus rien.
        Assert.Throws<InvalidDataException>(() => w.Sign(poleCadre, ServiceRules.SetMember(w.Dir.Current, "Cardiologie", w.Nurse.Sid, true)));
        w.Sign(w.PoleUser, ServiceRules.SetServicePole(w.Dir.Current, "Cardiologie", null));
        w.Sign(w.PoleUser, ServiceRules.RemovePole(w.Dir.Current, "Médecine"));
        Assert.Null(w.Dir.Current.Poles);
        Assert.DoesNotContain("\"poles\"", System.Text.Encoding.UTF8.GetString(w.Dir.Current.ToJson()));
    }

    [Fact]
    public void DepartmentCannotPointToAnUnknownPole()
    {
        using var w = new World();
        // Refusé dès la préparation, et par toute vérification (même chemin : CheckShape).
        Assert.Throws<InvalidDataException>(() => ServiceRules.Next(w.Dir.Current, "rattachement forgé", c => c with
        {
            Services = c.Services.Select(s => s.Name == "Cardiologie" ? s with { Pole = "Fantôme" } : s).ToList(),
        }));
        Assert.Throws<ArgumentException>(() => ServiceRules.AddService(w.Dir.Current, "Urgences", w.A.Sid, w.A.Key.PublicKey, CadreA, "Fantôme"));
    }
}
