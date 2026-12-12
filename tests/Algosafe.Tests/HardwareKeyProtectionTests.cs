using System.Security.Cryptography;
using Algosafe.Core.Keys;

namespace Algosafe.Tests;

/// <summary>Clé RSA logicielle à la place du TPM ou de la clé de sécurité : même format, mêmes vérifications.</summary>
internal sealed class SoftwareRsaProtection(RSA key, string kind = "essai-rsa", bool pkcs1 = false) : RsaKeyProtection
{
    public override string Kind => kind;
    protected override RSAEncryptionPadding Padding => pkcs1 ? RSAEncryptionPadding.Pkcs1 : RSAEncryptionPadding.OaepSHA1;
    protected override RSA OpenPublic() { var r = RSA.Create(); r.ImportRSAPublicKey(key.ExportRSAPublicKey(), out _); return r; }
    protected override RSA OpenPrivate() { var r = RSA.Create(); r.ImportRSAPrivateKey(key.ExportRSAPrivateKey(), out _); return r; }
}

/// <summary>Clé ECDH logicielle à la place du TPM ou de la clé de sécurité (format ALP2).</summary>
internal sealed class SoftwareEcdhProtection(ECDiffieHellman key, string kind = "essai-ecdh") : EcdhKeyProtection
{
    public override string Kind => kind;
    protected override ECDiffieHellman OpenPublic() => Copy(includePrivate: false);
    protected override ECDiffieHellman OpenPrivate() => Copy(includePrivate: true);
    private ECDiffieHellman Copy(bool includePrivate) { var e = ECDiffieHellman.Create(); e.ImportParameters(key.ExportParameters(includePrivate)); return e; }
}

/// <summary>Protection qui ne fonctionne pas (matériel qui refuse l'algorithme).</summary>
internal sealed class BrokenProtection(string kind) : ILocalKeyProtection
{
    public string Kind => kind;
    public byte[] Protect(ReadOnlySpan<byte> secret) => throw new CryptographicException("algorithme refusé");
    public byte[] Unprotect(byte[] blob) => throw new CryptographicException("algorithme refusé");
}

public class HardwareKeyProtectionTests
{
    [Theory]
    [InlineData("nistP256")]
    [InlineData("nistP384")]
    public void EcdhRoundTripAndOtherKeyIsRefused(string curve)
    {
        var c = ECCurve.CreateFromFriendlyName(curve);
        using var key = ECDiffieHellman.Create(c);
        using var other = ECDiffieHellman.Create(c);
        var p = new SoftwareEcdhProtection(key);
        var secret = RandomNumberGenerator.GetBytes(138);
        var blob = p.Protect(secret);
        Assert.Equal("ALP2"u8.ToArray(), blob[..4]);
        Assert.Equal(secret, p.Unprotect(blob));
        Assert.NotEqual(blob, p.Protect(secret)); // clé éphémère neuve à chaque fois
        Assert.Throws<UnauthorizedAccessException>(() => new SoftwareEcdhProtection(other).Unprotect(blob));
        Assert.Throws<UnauthorizedAccessException>(() => new SoftwareEcdhProtection(key, "autre").Unprotect(blob));
        blob[^1] ^= 1;
        Assert.Throws<UnauthorizedAccessException>(() => p.Unprotect(blob));
        Assert.Throws<InvalidDataException>(() => p.Unprotect([1, 2, 3]));
        Assert.Throws<InvalidDataException>(() => p.Unprotect([.. "ALP2"u8, 0xFF, 0xFF, 1, 2]));
    }

    [Fact]
    public void TheMostModernWorkingProtectionIsChosen()
    {
        using var ec = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var rsa = RSA.Create(2048);
        var legacy = new SoftwareRsaProtection(rsa, "tpm");
        Assert.Equal("tpm-ecdh", HardwareProtection.FirstWorking(new SoftwareEcdhProtection(ec, "tpm-ecdh"), legacy).Kind);
        Assert.Equal("tpm", HardwareProtection.FirstWorking(new BrokenProtection("tpm-ecdh"), new BrokenProtection("tpm-oaep256"), legacy).Kind);
        Assert.True(HardwareProtection.IsLegacy("tpm"));
        Assert.True(HardwareProtection.IsLegacy("cle-de-securite:ABCD"));
        Assert.False(HardwareProtection.IsLegacy("tpm-ecdh"));
        Assert.False(HardwareProtection.IsLegacy("cle-de-securite-ecdh:ABCD"));
        Assert.False(HardwareProtection.IsLegacy("cle-de-securite-oaep256:ABCD"));
    }

    [Fact]
    public void IdentityMovesFromTheOldTpmProtectionToEcdh()
    {
        using var rsa = RSA.Create(2048);
        using var ec = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var windows = new FakeLocalProtection("compte-windows");
        var oldTpm = new SoftwareRsaProtection(rsa, "tpm");
        var newTpm = new SoftwareEcdhProtection(ec, "tpm-ecdh");
        var (record, local, _) = OffDomainIdentity.Create("Alice", windows, TestData.FastArgon);
        var legacy = OffDomainIdentity.Reprotect(local, windows, oldTpm);
        var moved = OffDomainIdentity.Reprotect(legacy, oldTpm, newTpm);
        Assert.Equal("tpm-ecdh", moved.Protection);
        using var opened = OffDomainIdentity.Open(moved, newTpm);
        Assert.Equal(record.Sid, opened.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoundTripAndOtherKeyIsRefused(bool pkcs1)
    {
        using var rsa = RSA.Create(2048);
        using var other = RSA.Create(2048);
        var p = new SoftwareRsaProtection(rsa, pkcs1: pkcs1);
        var secret = RandomNumberGenerator.GetBytes(138);
        var blob = p.Protect(secret);
        Assert.Equal(secret, p.Unprotect(blob));
        Assert.Throws<UnauthorizedAccessException>(() => new SoftwareRsaProtection(other, pkcs1: pkcs1).Unprotect(blob));
        // Même clé RSA mais autre protection annoncée : les données associées diffèrent.
        Assert.Throws<UnauthorizedAccessException>(() => new SoftwareRsaProtection(rsa, "autre", pkcs1).Unprotect(blob));
        blob[^1] ^= 1;
        Assert.Throws<UnauthorizedAccessException>(() => p.Unprotect(blob));
        Assert.Throws<InvalidDataException>(() => p.Unprotect([1, 2, 3]));
    }

    [Fact]
    public void IdentityMovesToHardwareProtectionAndBack()
    {
        using var rsa = RSA.Create(2048);
        var windows = new FakeLocalProtection("compte-windows");
        var tpm = new SoftwareRsaProtection(rsa, "tpm");
        var (record, local, _) = OffDomainIdentity.Create("Alice", windows, TestData.FastArgon);

        var moved = OffDomainIdentity.Reprotect(local, windows, tpm);
        Assert.Equal("tpm", moved.Protection);
        Assert.Throws<InvalidOperationException>(() => OffDomainIdentity.Open(moved, windows));
        using (var opened = OffDomainIdentity.Open(moved, tpm)) Assert.Equal(record.Sid, opened.Id);

        var back = OffDomainIdentity.Reprotect(moved, tpm, windows);
        using var again = OffDomainIdentity.Open(back, windows);
        Assert.Equal(record.PublicKey, again.Signing.PublicKey);
    }
}
