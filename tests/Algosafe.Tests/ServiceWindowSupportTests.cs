using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;
using Algosafe.Core.Signing;

namespace Algosafe.Tests;

/// <summary>Ce dont ont besoin les fenêtres « Services et responsables » et « Ajouter une personne ».</summary>
public class ServiceWindowSupportTests
{
    [Fact]
    public void DirectoryListsTheDomainAccountsThatHaveAKey()
    {
        using var a = new User("S-1-5-21-4-4-4-1001");
        using var b = new User("S-1-5-21-4-4-4-1002");
        var store = new IdentityStore(TestData.TempDir());
        Assert.Empty(store.ListDomainSids()); // annuaire pas encore créé
        store.Create(a.Protector);
        store.Create(b.Protector);
        File.WriteAllText(Path.Combine(store.Directory, "notes.json"), "{}");
        Assert.Equal([a.Sid, b.Sid], store.ListDomainSids());
    }

    [Fact]
    public void ManagerKeyIsAcceptedOnlyWithTheFingerprintReadAloud()
    {
        using var cadre = new User("S-1-5-21-4-4-4-1003");
        var store = new IdentityStore(TestData.TempDir());
        var record = store.Create(cadre.Protector);
        var spoken = Convert.ToHexString(SigningPublicKey.FingerprintOf(record.PublicKey))[..32].ToLowerInvariant();
        Assert.Equal(record.PublicKey, ServiceRules.VerifiedKey(store, cadre.Sid, spoken));
        Assert.Throws<UnauthorizedAccessException>(() => ServiceRules.VerifiedKey(store, cadre.Sid, "00000000"));
        Assert.Throws<UnauthorizedAccessException>(() => ServiceRules.VerifiedKey(store, cadre.Sid, spoken[..16])); // trop court pour un responsable (revue du 12/12, F3)
        Assert.Throws<ArgumentException>(() => ServiceRules.VerifiedKey(store, cadre.Sid, "  ")); // rien de saisi : pas d'alerte de substitution
        Assert.Throws<InvalidOperationException>(() => ServiceRules.VerifiedKey(store, "S-1-5-21-4-4-4-1999", spoken));
    }

    [Fact]
    public void RecoveryKeyFilesRoundTripAndOpenWithTheirCode()
    {
        var dir = TestData.TempDir();
        var (pub, priv, code) = RecoveryKeyFiles.Create("Responsable : cardio", dir, TestData.FastArgon);
        Assert.Equal(Path.Combine(dir, "Responsable _ cardio.pub.json"), pub);
        var key = RecoveryKeyFiles.ReadPublic(pub);
        Assert.Equal("Responsable : cardio", key.Label);
        var file = System.Text.Json.JsonSerializer.Deserialize<RecoveryPrivateFile>(File.ReadAllText(priv), new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase })!;
        using var rsa = RecoveryKeys.Open(file, code);
        Assert.Equal(key.PublicKey, rsa.PublicKey);
        // Jamais d'écrasement d'une clé existante (le code papier de l'ancienne serait perdu).
        Assert.Throws<IOException>(() => RecoveryKeyFiles.Create("Responsable : cardio", dir, TestData.FastArgon));
        File.WriteAllText(Path.Combine(dir, "x.pub.json"), "pas du json");
        Assert.Throws<InvalidDataException>(() => RecoveryKeyFiles.ReadPublic(Path.Combine(dir, "x.pub.json")));
    }

    [Fact]
    public void TechnicalFoldersAreHiddenWithoutTouchingTheirContent()
    {
        var parent = TestData.TempDir();
        var annuaire = Directory.CreateDirectory(Path.Combine(parent, TechnicalFolders.Directory));
        File.WriteAllText(Path.Combine(annuaire.FullName, "S-1-5-21-1.json"), "{}");
        Directory.CreateDirectory(Path.Combine(parent, ".algosafe-postes"));
        var user = Directory.CreateDirectory(Path.Combine(parent, "Comptabilite"));
        int changed = TechnicalFolders.Hide(parent);
        if (!OperatingSystem.IsWindows()) return; // l'attribut « caché » n'existe que sous Windows
        Assert.Equal(2, changed);
        Assert.True(new DirectoryInfo(annuaire.FullName).Attributes.HasFlag(FileAttributes.Hidden));
        Assert.True(new DirectoryInfo(Path.Combine(parent, ".algosafe-postes")).Attributes.HasFlag(FileAttributes.Hidden));
        Assert.False(new DirectoryInfo(user.FullName).Attributes.HasFlag(FileAttributes.Hidden)); // dossiers des personnes : jamais
        Assert.Equal("{}", File.ReadAllText(Path.Combine(annuaire.FullName, "S-1-5-21-1.json")));
        Assert.Equal(0, TechnicalFolders.Hide(parent)); // déjà cachés
    }
}
