using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;

namespace Algosafe.Tests;

/// <summary>0.22.0 : liste des clés possédées, export, et import de sa clé de signature.</summary>
public class KeyInventoryTests
{
    [Fact]
    public void ListsMyKeysExportsThemAndImportsTheSigningKeyBack()
    {
        var dir = TestData.TempDir();
        var guard = new OwnIdentityGuard(new PinStore(Path.Combine(dir, "epingles")));
        var me = new InsecureSimulationProtector("S-1-5-21-9-9-9-730");
        var store = new IdentityStore(Path.Combine(dir, ".algosafe-annuaire")) { OwnGuard = guard };
        var record = store.Create(me);
        using var key = store.OpenOwn(me);

        // Deux clés de récupération : l'une de mon rôle (fichier privé sur la « clé USB »), l'autre trouvée seule.
        var usb = Path.Combine(dir, "usb", "Algosafe-cles");
        var (pub, priv, _) = RecoveryKeyFiles.Create("Responsable des services", usb, TestData.FastArgon);
        RecoveryKeyFiles.Create("Ancienne clé", usb, TestData.FastArgon);
        var list = ServiceRules.Create(key, me.CurrentUserSid, RecoveryKeyFiles.ReadPublic(pub), null);
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        list = ServiceRules.Sign(ServiceRules.AddService(list, "Cardiologie", me.CurrentUserSid, record.PublicKey, new RecoveryPublicKey("Cadre cardio", rsa.ExportSubjectPublicKeyInfo())), me.CurrentUserSid, key);

        var keys = KeyInventory.Gather(store, me.CurrentUserSid, list, null, null, [usb]);
        var signing = Assert.Single(keys, k => k.Kind == OwnedKeyKind.Signing);
        Assert.Contains(signing.Uses, u => u.Contains("responsable des services"));
        var role = Assert.Single(keys, k => k.Label.Contains("Responsable des services"));
        Assert.Null(role.Missing);
        Assert.True(role.HasPrivatePart);
        var cardio = Assert.Single(keys, k => k.Label.Contains("Cadre cardio"));
        Assert.NotNull(cardio.Missing); // fichier privé introuvable : seule la partie publique s'exporte
        Assert.False(cardio.HasPrivatePart);
        Assert.Single(keys, k => k.Label.Contains("Ancienne clé"));

        var export = KeyInventory.Export(keys, Path.Combine(dir, "export"), new DateTime(2026, 12, 5, 17, 30, 0));
        Assert.True(File.Exists(Path.Combine(export, $"cle-de-signature-{me.CurrentUserSid}.json")));
        Assert.Equal(File.ReadAllBytes(priv), File.ReadAllBytes(Path.Combine(export, "Responsable des services.prive.json")));
        Assert.Equal(list.Services[0].CadreRecovery.PublicKey, RecoveryKeyFiles.ReadPublic(Path.Combine(export, "Cadre cardio.pub.json")).PublicKey);
        Assert.True(File.Exists(Path.Combine(export, "LISEZMOI.txt")));

        // L'annuaire disparaît, la copie du poste aussi : la clé exportée remet la même clé.
        store.DeleteOwn(me.CurrentUserSid);
        var json = File.ReadAllText(Path.Combine(export, $"cle-de-signature-{me.CurrentUserSid}.json"));
        Assert.True(store.ImportOwn(me, json));
        using (var back = store.OpenOwn(me)) Assert.Equal(record.PublicKey, back.PublicKey);
        Assert.False(store.ImportOwn(me, json)); // déjà là
        var other = new InsecureSimulationProtector("S-1-5-21-9-9-9-731");
        Assert.Throws<InvalidDataException>(() => store.ImportOwn(other, json)); // la clé d'un autre compte
    }
}
