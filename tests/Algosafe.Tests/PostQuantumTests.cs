using System.Security.Cryptography;
using Algosafe.Core.Crypto;
using Algosafe.Core.Signing;

namespace Algosafe.Tests;

public class PostQuantumTests
{
    [Fact]
    public void HybridKemRoundTripsAndSeparatesContexts()
    {
        var (pub, priv) = PostQuantum.GenerateKemKeyPair();
        Assert.True(PostQuantum.IsKemPublicKey(pub));
        Assert.Equal(pub, PostQuantum.KemPublicKeyOf(priv));

        var (ct, key) = PostQuantum.Encapsulate(pub, "membre");
        Assert.Equal(PostQuantum.SharedKeySize, key.Length);
        Assert.Equal(key, PostQuantum.Decapsulate(priv, ct, "membre"));
        Assert.NotEqual(key, PostQuantum.Decapsulate(priv, ct, "recuperation"));

        var (ct2, key2) = PostQuantum.Encapsulate(pub, "membre");
        Assert.NotEqual(ct, ct2);
        Assert.NotEqual(key, key2);
    }

    [Fact]
    public void HybridKemTamperingOrWrongKeyGivesAnotherKey()
    {
        var (pub, priv) = PostQuantum.GenerateKemKeyPair();
        var (_, other) = PostQuantum.GenerateKemKeyPair();
        var (ct, key) = PostQuantum.Encapsulate(pub, "membre");

        // Partie ML-KEM altérée : rejet implicite, clé différente.
        var tampered = (byte[])ct.Clone();
        tampered[^1] ^= 1;
        Assert.NotEqual(key, PostQuantum.Decapsulate(priv, tampered, "membre"));
        // Mauvais destinataire : clé différente.
        Assert.NotEqual(key, PostQuantum.Decapsulate(other, ct, "membre"));
        // Chiffré tronqué : refusé.
        Assert.ThrowsAny<CryptographicException>(() => PostQuantum.Decapsulate(priv, ct[..100], "membre"));
    }

    [Fact]
    public void HybridKemNeedsBothSecrets()
    {
        // Remplacer la partie classique (P-384 éphémère) par une autre change la clé : les deux secrets comptent.
        var (pub, priv) = PostQuantum.GenerateKemKeyPair();
        var (ct, key) = PostQuantum.Encapsulate(pub, "membre");
        var (otherCt, _) = PostQuantum.Encapsulate(pub, "membre");
        int classicalLen = (ct[5] << 8) | ct[6];
        var mixed = ct[..7].Concat(otherCt[7..(7 + classicalLen)]).Concat(ct[(7 + classicalLen)..]).ToArray();
        Assert.NotEqual(key, PostQuantum.Decapsulate(priv, mixed, "membre"));
    }

    [Fact]
    public void HybridSigningKeySignsVerifiesAndRoundTrips()
    {
        using var key = SigningKey.GenerateHybrid();
        Assert.True(key.IsHybrid);
        Assert.True(SigningPublicKey.IsHybrid(key.PublicKey));
        Assert.Equal(48, key.Fingerprint.Length);
        Assert.Equal(SHA384.HashData(key.PublicKey), key.Fingerprint);

        byte[] data = [1, 2, 3, 4];
        var sig = key.Sign(data);
        Assert.Equal(key.SignatureLength, sig.Length);
        Assert.Equal(PostQuantum.SignatureSize, SigningPublicKey.SignatureLengthFor(key.PublicKey));
        Assert.True(SigningPublicKey.Verify(key.PublicKey, data, sig));
        Assert.False(SigningPublicKey.Verify(key.PublicKey, [1, 2, 3, 5], sig));

        using var reopened = SigningKey.ImportPrivate(key.ExportPrivate());
        Assert.Equal(key.PublicKey, reopened.PublicKey);
        Assert.True(SigningPublicKey.Verify(key.PublicKey, data, reopened.Sign(data)));
    }

    [Fact]
    public void HybridSignatureFailsIfEitherHalfIsBroken()
    {
        using var key = SigningKey.GenerateHybrid();
        byte[] data = [9, 8, 7];
        var sig = key.Sign(data);

        var badClassical = (byte[])sig.Clone();
        badClassical[10] ^= 1; // dans la signature ECDSA
        Assert.False(SigningPublicKey.Verify(key.PublicKey, data, badClassical));

        var badPq = (byte[])sig.Clone();
        badPq[^10] ^= 1; // dans la signature ML-DSA
        Assert.False(SigningPublicKey.Verify(key.PublicKey, data, badPq));

        Assert.False(SigningPublicKey.Verify(key.PublicKey, data, sig[..^1]));
    }

    [Fact]
    public void KindsCannotBeMixed()
    {
        using var legacy = SigningKey.Generate();
        using var hybrid = SigningKey.GenerateHybrid();
        byte[] data = [5];
        Assert.False(legacy.IsHybrid);
        Assert.Equal(32, legacy.Fingerprint.Length);
        Assert.Equal(SigningKey.SignatureSize, legacy.SignatureLength);
        Assert.True(SigningPublicKey.Verify(legacy.PublicKey, data, legacy.Sign(data)));
        Assert.False(SigningPublicKey.Verify(legacy.PublicKey, data, hybrid.Sign(data)));
        Assert.False(SigningPublicKey.Verify(hybrid.PublicKey, data, legacy.Sign(data)));

        using var legacyReopened = SigningKey.ImportPrivate(legacy.ExportPrivate());
        Assert.False(legacyReopened.IsHybrid);
        Assert.Equal(legacy.PublicKey, legacyReopened.PublicKey);
    }

    [Fact]
    public void HybridSizesAreAsDocumented()
    {
        using var key = SigningKey.GenerateHybrid();
        Assert.Equal(4 + 1 + 96 + 4627, key.Sign([1]).Length);
        var (pub, _) = PostQuantum.GenerateKemKeyPair();
        var (ct, _) = PostQuantum.Encapsulate(pub, "x");
        Assert.InRange(ct.Length, 1568 + 100, 1568 + 140); // P-384 SPKI (120) + ML-KEM-1024 (1568)
    }
}
