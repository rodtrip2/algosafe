using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;

namespace Algosafe.Tests;

/// <summary>0.21.0 : réinitialisation de la configuration, sans rien détruire.</summary>
public class OrganisationResetTests
{
    [Fact]
    public void ListIsSetAsideAndThePcForgetsIt()
    {
        using var pole = new User("S-1-5-21-9-9-9-720");
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var path = Path.Combine(TestData.TempDir(), ServiceDirectory.DefaultName);
        var list = ServiceDirectory.Create(path, ServiceRules.Create(pole.Key, pole.Sid, new RecoveryPublicKey("Pôle", rsa.ExportSubjectPublicKeyInfo()), null));
        var pins = new PinStore(TestData.TempDir());
        ServiceDirectory.PinExplicit(path, pins, Convert.ToHexString(list.Versions[0].Hash()));
        ServiceDirectory.LoadPinned(path, pins);
        var folderId = Guid.NewGuid();
        pins.Set(folderId, [1, 2, 3]); // épingle d'un dossier : jamais touchée

        var now = new DateTime(2026, 12, 5, 16, 27, 0);
        var aside = OrganisationReset.SetAside(path, now);
        Assert.False(ServiceDirectory.Exists(path));
        Assert.True(ServiceDirectory.Exists(aside!));
        Assert.EndsWith(".algosafe-services.mis-de-cote-20261205-162700", aside);

        var archive = OrganisationReset.ArchivePins(pins, now);
        Assert.NotNull(archive);
        Assert.Null(pins.GetNamed(ServiceDirectory.PinName(path)));
        Assert.Empty(ServiceDirectory.SavedCopies(pins));
        Assert.Equal([1, 2, 3], pins.Get(folderId));

        // Une copie de l'ancienne liste remise ailleurs n'est plus reconnue d'office : son empreinte sera demandée.
        Assert.False(ServiceDirectory.IsPinned(aside!, pins));
        Assert.Null(OrganisationReset.ArchivePins(pins, now.AddSeconds(1))); // plus rien à ranger
    }

    [Fact]
    public void FullResetForgetsTheSigningKeyForGood()
    {
        var dir = TestData.TempDir();
        var guard = new OwnIdentityGuard(new PinStore(Path.Combine(dir, "epingles")));
        var user = new InsecureSimulationProtector("S-1-5-21-9-9-9-721");
        var other = new InsecureSimulationProtector("S-1-5-21-9-9-9-722");
        var store = new IdentityStore(Path.Combine(dir, ".algosafe-annuaire")) { OwnGuard = guard };
        var old = store.Create(user);
        var kept = store.Create(other);

        Assert.True(store.DeleteOwn(user.CurrentUserSid));
        Assert.Null(store.Find(user.CurrentUserSid));
        Assert.Empty(guard.SavedCopies(user.CurrentUserSid));
        Assert.NotNull(store.Find(other.CurrentUserSid)); // la fiche des autres reste
        var (fresh, restored) = store.CreateOrRestore(user);
        Assert.False(restored); // rien à remettre : nouvelle clé
        Assert.NotEqual(old.PublicKey, fresh.PublicKey);
        Assert.Equal(kept.PublicKey, store.Find(other.CurrentUserSid)!.PublicKey);
    }
}
