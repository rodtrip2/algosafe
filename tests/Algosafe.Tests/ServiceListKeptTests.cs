using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;

namespace Algosafe.Tests;

/// <summary>
/// 0.20.0 : la liste des services et la clé de signature de son responsable survivent à la suppression des dossiers
/// (liste remise depuis la copie du poste, liste déplacée reconnue, fiche d'identité remise).
/// </summary>
public class ServiceListKeptTests
{
    private static (ServiceDirectory List, PinStore Pins) PinnedList(User pole, int extraVersions)
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var recovery = new RecoveryPublicKey("Responsable des services", rsa.ExportSubjectPublicKeyInfo());
        var path = Path.Combine(TestData.TempDir(), "partage", ServiceDirectory.DefaultName);
        var list = ServiceDirectory.Create(path, ServiceRules.Create(pole.Key, pole.Sid, recovery, null));
        for (int i = 0; i < extraVersions; i++)
            list.Append(ServiceRules.Sign(ServiceRules.AddService(list.Current, "Service " + i, pole.Sid, pole.Key.PublicKey, recovery with { Label = "Cadre " + i }), pole.Sid, pole.Key));
        var pins = new PinStore(TestData.TempDir());
        ServiceDirectory.PinExplicit(path, pins, Convert.ToHexString(list.Versions[0].Hash()));
        return (ServiceDirectory.LoadPinned(path, pins), pins); // copies gardées sur le poste
    }

    private static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
    }

    [Fact]
    public void DeletedListIsPutBackFromThePcCopyWithTheSameFingerprint()
    {
        using var pole = new User("S-1-5-21-9-9-9-700");
        var (list, pins) = PinnedList(pole, 2);
        var genesis = list.Versions[0].Hash();
        Directory.Delete(Path.GetDirectoryName(list.Path)!, recursive: true); // dossiers et liste supprimés

        var saved = Assert.Single(ServiceDirectory.SavedCopies(pins));
        Assert.Equal(3, saved.Latest.Sequence);
        Assert.Equal(3, saved.Chain.Count);
        Assert.Equal(genesis, saved.Genesis);

        var elsewhere = Path.Combine(TestData.TempDir(), "racine", ServiceDirectory.DefaultName);
        var restored = ServiceDirectory.RestoreFromCopies(pins, saved, elsewhere);
        Assert.Equal(3, restored.Versions.Count);
        Assert.Equal(genesis, restored.Versions[0].Hash());
        Assert.True(ServiceDirectory.IsPinned(elsewhere, pins));
        Assert.Throws<InvalidOperationException>(() => ServiceDirectory.RestoreFromCopies(pins, saved, elsewhere)); // jamais par-dessus
    }

    /// <summary>
    /// 0.50.2 : deux listes gardées par le poste (la vraie, et une liste d'essai plus récente ailleurs). Une fois la vraie
    /// supprimée, seule sa copie peut être remise à son emplacement ; la liste d'essai y est refusée.
    /// </summary>
    [Fact]
    public void OnlyTheListSeenAtALocationCanBePutBackThere()
    {
        using var pole = new User("S-1-5-21-9-9-9-704");
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var recovery = new RecoveryPublicKey("Responsable des services", rsa.ExportSubjectPublicKeyInfo());
        var pins = new PinStore(TestData.TempDir());
        ServiceDirectory Make(string service)
        {
            var path = Path.Combine(TestData.TempDir(), "partage", ServiceDirectory.DefaultName);
            var list = ServiceDirectory.Create(path, ServiceRules.Create(pole.Key, pole.Sid, recovery, null));
            list.Append(ServiceRules.Sign(ServiceRules.AddService(list.Current, service, pole.Sid, pole.Key.PublicKey, recovery with { Label = "Cadre" }), pole.Sid, pole.Key));
            ServiceDirectory.PinExplicit(path, pins, Convert.ToHexString(list.Versions[0].Hash()));
            return ServiceDirectory.LoadPinned(path, pins);
        }
        var real = Make("UHP");
        var trial = Make("Essai");
        File.SetLastWriteTimeUtc(Directory.GetFiles(ChainCopies.CopiesDirectory(pins, ServiceDirectory.PinName(trial.Path))).Max()!, DateTime.UtcNow.AddMinutes(5)); // l'essai est le plus récent
        Directory.Delete(real.Path, recursive: true);

        var saved = ServiceDirectory.SavedCopies(pins);
        Assert.Equal(2, saved.Count);
        var here = ServiceDirectory.PinName(real.Path);
        var trialCopy = saved.Single(s => s.Latest.Service("Essai") is not null);
        var realCopy = saved.Single(s => s.Latest.Service("UHP") is not null);
        Assert.Same(trialCopy, saved[0]); // le plus récent d'abord…
        Assert.Equal(-1, ChainCopies.Fits(pins, trialCopy.Chain, here));
        Assert.Equal(1, ChainCopies.Fits(pins, realCopy.Chain, here));

        Assert.Throws<InvalidOperationException>(() => ServiceDirectory.RestoreFromCopies(pins, trialCopy, real.Path)); // … mais refusé ici
        Assert.False(File.Exists(Path.Combine(real.Path, "000001.json")));
        var restored = ServiceDirectory.RestoreFromCopies(pins, realCopy, real.Path);
        Assert.NotNull(restored.Current.Service("UHP"));
        Assert.Equal(2, ServiceDirectory.LoadPinned(real.Path, pins).Versions.Count);
    }

    [Fact]
    public void MovedListIsRecognisedButAnOlderCopyIsNotAccepted()
    {
        using var pole = new User("S-1-5-21-9-9-9-701");
        var (list, pins) = PinnedList(pole, 2);
        var moved = Path.Combine(TestData.TempDir(), ServiceDirectory.DefaultName);
        CopyDir(list.Path, moved);
        Assert.True(ServiceDirectory.IsPinned(moved, pins)); // même première version : pas d'empreinte à ressaisir
        Assert.Equal(3, ServiceDirectory.LoadPinned(moved, pins).Versions.Count);

        // Copie plus ancienne déposée ailleurs : reconnue, mais complétée depuis les copies du poste (jamais un retour en arrière).
        var older = Path.Combine(TestData.TempDir(), ServiceDirectory.DefaultName);
        CopyDir(list.Path, older);
        File.Delete(Path.Combine(older, "000003.json"));
        Assert.Equal(3, ServiceDirectory.LoadPinned(older, pins).Versions.Count);
    }

    [Fact]
    public void AnotherListAtANewPlaceIsNotAdopted()
    {
        using var pole = new User("S-1-5-21-9-9-9-702");
        using var intruder = new User("S-1-5-21-9-9-9-703");
        var (_, pins) = PinnedList(pole, 0);
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var other = Path.Combine(TestData.TempDir(), ServiceDirectory.DefaultName);
        ServiceDirectory.Create(other, ServiceRules.Create(intruder.Key, intruder.Sid, new RecoveryPublicKey("x", rsa.ExportSubjectPublicKeyInfo()), null));
        Assert.False(ServiceDirectory.IsPinned(other, pins));
        Assert.Null(pins.GetNamed(ServiceDirectory.PinName(other)));
    }

    [Fact]
    public void DeletedDirectoryGetsTheSameSigningKeyBack()
    {
        var dir = TestData.TempDir();
        var guard = new OwnIdentityGuard(new PinStore(Path.Combine(dir, "epingles")));
        var user = new InsecureSimulationProtector("S-1-5-21-9-9-9-704");
        var first = new IdentityStore(Path.Combine(dir, "partage", ".algosafe-annuaire")) { OwnGuard = guard };
        var created = first.Create(user);
        Directory.Delete(Path.Combine(dir, "partage"), recursive: true);

        var again = new IdentityStore(Path.Combine(dir, "ailleurs", ".algosafe-annuaire")) { OwnGuard = guard };
        var (record, restored) = again.CreateOrRestore(user);
        Assert.True(restored);
        Assert.Equal(created.PublicKey, record.PublicKey);
        using (var key = again.OpenOwn(user)) Assert.Equal(created.PublicKey, key.PublicKey);
        Assert.False(again.CreateOrRestore(user).Restored); // déjà là : rien ne change

        // Un autre compte du même poste n'hérite pas de cette clé : il en reçoit une nouvelle.
        var other = new InsecureSimulationProtector("S-1-5-21-9-9-9-705");
        var (otherRecord, otherRestored) = again.CreateOrRestore(other);
        Assert.False(otherRestored);
        Assert.NotEqual(created.PublicKey, otherRecord.PublicKey);
    }

    [Fact]
    public void DeletedFleetSettingsArePutBackAndAMovedCopyIsRecognised()
    {
        using var installer = new User("S-1-5-21-9-9-9-706");
        var pins = new PinStore(TestData.TempDir());
        var share = Path.Combine(TestData.TempDir(), "partage");
        var path = Path.Combine(share, Algosafe.Core.Fleet.FleetDirectory.DefaultName);
        var fleet = Algosafe.Core.Fleet.FleetDirectory.Create(path, Algosafe.Core.Fleet.FleetRules.Create(installer.Key, installer.Sid, "Installateur"), pins);
        Assert.NotNull(Algosafe.Core.Fleet.FleetDirectory.LoadPinned(path, pins)); // copies gardées
        var genesis = fleet.Versions[0].Hash();
        Directory.Delete(share, recursive: true);

        var saved = Assert.Single(Algosafe.Core.Fleet.FleetDirectory.SavedCopies(pins));
        Assert.Equal(installer.Sid, Assert.Single(saved.Latest.Installers).Sid);
        var elsewhere = Path.Combine(TestData.TempDir(), Algosafe.Core.Fleet.FleetDirectory.DefaultName);
        var restored = Algosafe.Core.Fleet.FleetDirectory.RestoreFromCopies(pins, saved, elsewhere);
        Assert.Equal(genesis, restored.Versions[0].Hash());

        var moved = Path.Combine(TestData.TempDir(), Algosafe.Core.Fleet.FleetDirectory.DefaultName);
        CopyDir(elsewhere, moved);
        Assert.True(Algosafe.Core.Fleet.FleetDirectory.IsPinned(moved, pins));
    }
}
