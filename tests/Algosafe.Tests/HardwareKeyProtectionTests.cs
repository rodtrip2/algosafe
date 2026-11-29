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

public class HardwareKeyProtectionTests
{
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
