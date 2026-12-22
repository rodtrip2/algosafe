using Algosafe.Core.Keys;
using Algosafe.Core.Updates;

namespace Algosafe.Tests;

/// <summary>
/// 0.40.0 : fiche d'identité remise d'elle-même dans un annuaire supprimé, et ménage des anciennes mises à jour sur le poste.
/// </summary>
public class LocalCopiesTests
{
    [Fact]
    public void DeletedDirectoryGetsTheOwnRecordBackWithoutANewKey()
    {
        var dir = TestData.TempDir();
        var guard = new OwnIdentityGuard(new PinStore(Path.Combine(dir, "epingles")));
        var user = new InsecureSimulationProtector("S-1-5-21-9-9-9-710");
        var annuaire = Path.Combine(dir, "partage", ".algosafe-annuaire");
        var store = new IdentityStore(annuaire) { OwnGuard = guard };
        var created = store.Create(user);
        Assert.False(store.RestoreOwnIfMissing(user)); // déjà là

        Directory.Delete(annuaire, recursive: true); // annuaire supprimé avec les dossiers ; le partage est toujours là
        Assert.True(store.RestoreOwnIfMissing(user));
        Assert.Equal(created.PublicKey, store.Find(user.CurrentUserSid)!.PublicKey);
        using (var key = store.OpenOwn(user)) Assert.Equal(created.PublicKey, key.PublicKey);

        // Un autre compte sans copie : rien n'est créé (seule une action de la personne crée une clé).
        var other = new InsecureSimulationProtector("S-1-5-21-9-9-9-711");
        Assert.False(store.RestoreOwnIfMissing(other));
        Assert.Null(store.Find(other.CurrentUserSid));
    }

    [Fact]
    public void UnreachableShareIsNotRecreated()
    {
        var dir = TestData.TempDir();
        var guard = new OwnIdentityGuard(new PinStore(Path.Combine(dir, "epingles")));
        var user = new InsecureSimulationProtector("S-1-5-21-9-9-9-712");
        var share = Path.Combine(dir, "partage");
        var store = new IdentityStore(Path.Combine(share, ".algosafe-annuaire")) { OwnGuard = guard };
        store.Create(user);
        Directory.Delete(share, recursive: true); // partage injoignable (ou supprimé en entier)
        Assert.False(store.RestoreOwnIfMissing(user));
        Assert.False(Directory.Exists(share));
    }

    [Fact]
    public void AfterAFullResetNothingIsPutBack()
    {
        var dir = TestData.TempDir();
        var guard = new OwnIdentityGuard(new PinStore(Path.Combine(dir, "epingles")));
        var user = new InsecureSimulationProtector("S-1-5-21-9-9-9-713");
        var annuaire = Path.Combine(dir, "partage", ".algosafe-annuaire");
        var store = new IdentityStore(annuaire) { OwnGuard = guard };
        store.Create(user);
        guard.Forget(user.CurrentUserSid); // réinitialisation « clés comprises »
        Directory.Delete(annuaire, recursive: true);
        Assert.False(store.RestoreOwnIfMissing(user));
    }

    [Fact]
    public void OwnRecordIsAlsoRegisteredInTheFleetDirectoryWithTheSameKey()
    {
        var dir = TestData.TempDir();
        var guard = new OwnIdentityGuard(new PinStore(Path.Combine(dir, "epingles")));
        var user = new InsecureSimulationProtector("S-1-5-21-9-9-9-714");
        var main = new IdentityStore(Path.Combine(dir, "service", ".algosafe-annuaire")) { OwnGuard = guard };
        var fleet = new IdentityStore(Path.Combine(dir, "commun", ".algosafe-annuaire")) { OwnGuard = guard };
        var own = main.Create(user);

        Assert.Throws<IOException>(() => fleet.PublishCopy(own)); // partage du parc injoignable : rien n'est créé
        Assert.False(Directory.Exists(Path.Combine(dir, "commun")));
        Directory.CreateDirectory(Path.Combine(dir, "commun"));
        Assert.True(fleet.PublishCopy(own));
        Assert.False(fleet.PublishCopy(own)); // déjà inscrite
        using (var key = fleet.OpenOwn(user)) Assert.Equal(own.PublicKey, key.PublicKey);
        using (var key = main.OpenOwn(user)) Assert.Equal(own.PublicKey, key.PublicKey); // l'annuaire habituel reste reconnu

        // Clé post-quantique ajoutée ensuite : reportée aussi.
        using (var signing = main.OpenOwn(user)) main.PublishPostQuantum(DomainPostQuantum.Create(own, signing, new FakeLocalProtection(), TestData.FastArgon).Record);
        var updated = main.Find(own.Sid)!;
        Assert.True(fleet.PublishCopy(updated));
        Assert.Equal(DomainPostQuantum.VerifiedPublicKey(updated), DomainPostQuantum.VerifiedPublicKey(fleet.Find(own.Sid)!));
        Assert.False(fleet.PublishCopy(updated));
    }

    [Fact]
    public void AnotherKeyAlreadyInTheFleetDirectoryIsKept()
    {
        var dir = TestData.TempDir();
        var user = new InsecureSimulationProtector("S-1-5-21-9-9-9-715");
        var own = new IdentityStore(Path.Combine(dir, "a")) { OwnGuard = null }.Create(user);
        var fleet = new IdentityStore(Path.Combine(dir, "b")) { OwnGuard = null };
        var other = fleet.Create(user);
        Assert.Throws<InvalidOperationException>(() => fleet.PublishCopy(own));
        Assert.Equal(other.PublicKey, fleet.Find(own.Sid)!.PublicKey);
    }

    [Fact]
    public void InstalledAndBrokenStagingCopiesAreRemovedNewerOnesKept()
    {
        var root = TestData.TempDir();
        foreach (var name in new[] { "0.38.0", "0.39.0.github", "0.39.0-1a2b3c4d", "0.39.0", "brouillon", "0.40.0", "0.40.0.github" })
        {
            Directory.CreateDirectory(Path.Combine(root, name));
            File.WriteAllText(Path.Combine(root, name, "algosafe-agent.exe"), "x");
        }
        File.WriteAllText(Path.Combine(root, "reste.tmp"), "x");

        var removed = Updater.ClearStaging(root, new Version(0, 39, 0, 0)); // version de l'exécutable : 4 nombres
        Assert.Equal(new[] { "0.38.0", "0.39.0", "0.39.0-1a2b3c4d", "0.39.0.github", "brouillon", "reste.tmp" }, removed.Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "0.40.0", "0.40.0.github" }, Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Empty(Updater.ClearStaging(Path.Combine(root, "absent"), new Version(1, 0)));
    }

    [Fact]
    public void ReplacedExecutablesAreRemoved()
    {
        var dir = TestData.TempDir();
        File.WriteAllText(Path.Combine(dir, "algosafe-agent.exe"), "nouveau");
        File.WriteAllText(Path.Combine(dir, "algosafe-agent.exe" + Updater.ReplacedSuffix), "ancien");
        File.WriteAllText(Path.Combine(dir, "algosafe.exe" + Updater.ReplacedSuffix), "ancien");
        var removed = Updater.ClearReplaced(dir);
        Assert.Equal(2, removed.Count);
        Assert.Equal(new[] { "algosafe-agent.exe" }, Directory.EnumerateFiles(dir).Select(Path.GetFileName));
    }
}
