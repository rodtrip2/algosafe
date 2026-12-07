using System.Security.Cryptography;
using System.Text.Json;
using Algosafe.Core.Recovery;

namespace Algosafe.Tests;

/// <summary>Clés de sécurité FIDO2 (YubiKey) qui ouvrent une clé de récupération sans le code papier (0.36.0).</summary>
public class RecoverySecurityKeyTests
{
    /// <summary>Clé de sécurité simulée : un secret par identifiant de clé, PRF = HMAC-SHA256(secret, sel), comme hmac-secret.</summary>
    private sealed class FakeSecurityKey : IPrfSecurityKey
    {
        private readonly Dictionary<string, byte[]> _secrets = [];
        public int Registrations { get; private set; }

        public byte[] Register(string rpId, string label)
        {
            Registrations++;
            var id = RandomNumberGenerator.GetBytes(48);
            _secrets[Convert.ToHexString(id)] = RandomNumberGenerator.GetBytes(32);
            return id;
        }

        public (byte[] CredentialId, byte[] Output) Evaluate(string rpId, IReadOnlyList<byte[]> credentialIds, byte[] salt)
        {
            Assert.Equal(RecoveryKeys.SecurityKeyRpId, rpId);
            foreach (var id in credentialIds)
                if (_secrets.TryGetValue(Convert.ToHexString(id), out var secret)) return (id, HMACSHA256.HashData(secret, salt));
            throw new CryptographicException("Clé de sécurité non reconnue (simulée).");
        }
    }

    private static readonly System.Text.Json.JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    [Fact]
    public void SecurityKeyOpensRecoveryKeyAndCodeStillWorks()
    {
        var (pub, priv, code) = TestData.Recovery;
        var yubikey = new FakeSecurityKey();
        var withKey = RecoveryKeys.AddSecurityKey(priv, code, yubikey, "YubiKey principale");
        Assert.True(RecoveryKeys.HasSecurityKeys(withKey));
        Assert.Equal(pub.PublicKey, withKey.PublicKey); // la clé publique ne change pas : rien à refaire dans les dossiers

        var envelope = RecoveryKeys.Wrap(pub.PublicKey, [1, 2, 3]);
        using (var opened = RecoveryKeys.OpenWithSecurityKey(withKey, yubikey)) Assert.Equal([1, 2, 3], opened.Unwrap(envelope));
        using (var byCode = RecoveryKeys.Open(withKey, code)) Assert.Equal([1, 2, 3], byCode.Unwrap(envelope));
    }

    [Fact]
    public void TwoSecurityKeysEachOpenTheKey()
    {
        var (pub, priv, code) = TestData.Recovery;
        var main = new FakeSecurityKey();
        var spare = new FakeSecurityKey();
        var file = RecoveryKeys.AddSecurityKey(priv, code, main, "Principale");
        file = RecoveryKeys.AddSecurityKey(file, code, spare, "Secours");
        Assert.Equal(2, file.SecurityKeys!.Count);
        var envelope = RecoveryKeys.Wrap(pub.PublicKey, [9]);
        using (var a = RecoveryKeys.OpenWithSecurityKey(file, main)) Assert.Equal([9], a.Unwrap(envelope));
        using (var b = RecoveryKeys.OpenWithSecurityKey(file, spare)) Assert.Equal([9], b.Unwrap(envelope));
    }

    [Fact]
    public void UnknownSecurityKeyAndWrongCodeAreRefused()
    {
        var (_, priv, code) = TestData.Recovery;
        var file = RecoveryKeys.AddSecurityKey(priv, code, new FakeSecurityKey(), "Principale");
        Assert.ThrowsAny<CryptographicException>(() => RecoveryKeys.OpenWithSecurityKey(file, new FakeSecurityKey()));
        var wrong = (code[0] == '0' ? "1" : "0") + code[1..];
        var device = new FakeSecurityKey();
        Assert.Throws<UnauthorizedAccessException>(() => RecoveryKeys.AddSecurityKey(priv, wrong, device, "Autre"));
        Assert.Equal(0, device.Registrations); // rien n'est créé sur la clé de sécurité sans le bon code
        Assert.Throws<InvalidOperationException>(() => RecoveryKeys.OpenWithSecurityKey(priv, device));
    }

    [Fact]
    public void TamperedLockIsRefused()
    {
        var (_, priv, code) = TestData.Recovery;
        var device = new FakeSecurityKey();
        var file = RecoveryKeys.AddSecurityKey(priv, code, device, "Principale");
        var lockEntry = file.SecurityKeys![0];
        var bytes = (byte[])lockEntry.EncryptedPrivateKey.Clone();
        bytes[^1] ^= 1;
        var tampered = file with { SecurityKeys = [lockEntry with { EncryptedPrivateKey = bytes }] };
        Assert.Throws<UnauthorizedAccessException>(() => RecoveryKeys.OpenWithSecurityKey(tampered, device));
        // Une serrure recopiée sur une autre clé de récupération ne l'ouvre pas (liée à la clé publique).
        var (_, otherPriv, _) = RecoveryKeys.Generate("Autre", TestData.FastArgon);
        Assert.Throws<UnauthorizedAccessException>(() => RecoveryKeys.OpenWithSecurityKey(otherPriv with { SecurityKeys = file.SecurityKeys }, device));
    }

    [Fact]
    public void RemoveAndDuplicateNames()
    {
        var (_, priv, code) = TestData.Recovery;
        var device = new FakeSecurityKey();
        var file = RecoveryKeys.AddSecurityKey(priv, code, device, "Principale");
        Assert.Throws<ArgumentException>(() => RecoveryKeys.AddSecurityKey(file, code, device, "principale"));
        var removed = RecoveryKeys.RemoveSecurityKey(file, "Principale");
        Assert.Null(removed.SecurityKeys);
        Assert.Throws<ArgumentException>(() => RecoveryKeys.RemoveSecurityKey(removed, "Principale"));
        using var byCode = RecoveryKeys.Open(removed, code);
    }

    [Fact]
    public void FileFormatStaysCompatible()
    {
        var (_, priv, code) = TestData.Recovery;
        // Sans clé de sécurité, le JSON est exactement celui des versions précédentes (pas de champ securityKeys).
        var plain = JsonSerializer.Serialize(priv, Json);
        Assert.DoesNotContain("securityKeys", plain);

        var dir = TestData.TempDir();
        var path = Path.Combine(dir, "cle.prive.json");
        File.WriteAllText(path, plain);
        var device = new FakeSecurityKey();
        RecoveryKeyFiles.AddSecurityKey(path, code, device, "Principale");
        var json = File.ReadAllText(path);
        Assert.Contains("securityKeys", json);

        // Un agent plus ancien lit ce fichier sans le champ (propriété inconnue ignorée) et l'ouvre avec le code.
        var old = JsonSerializer.Deserialize<OldRecoveryPrivateFile>(json, Json)!;
        using (var opened = RecoveryKeys.Open(new RecoveryPrivateFile(old.Label, old.PublicKey, old.Salt, old.Argon2, old.EncryptedPrivateKey), code)) { }

        using (var viaFile = RecoveryKeys.OpenWithSecurityKey(RecoveryKeyFiles.ReadPrivate(path), device)) { }
        RecoveryKeyFiles.RemoveSecurityKey(path, "Principale");
        Assert.DoesNotContain("securityKeys", File.ReadAllText(path));
    }

    /// <summary>Le fichier tel que le lisent les agents jusqu'à 0.35.</summary>
    private sealed record OldRecoveryPrivateFile(string Label, byte[] PublicKey, byte[] Salt, Argon2Parameters Argon2, byte[] EncryptedPrivateKey);

    [Fact]
    public void UpgradeDropsSecurityKeys()
    {
        var (_, priv, code) = RecoveryKeys.Generate("Ancienne", TestData.FastArgon, hybrid: false);
        var file = RecoveryKeys.AddSecurityKey(priv, code, new FakeSecurityKey(), "Principale");
        var (_, upgraded) = RecoveryKeys.Upgrade(file, code);
        Assert.Null(upgraded.SecurityKeys);
    }
}
