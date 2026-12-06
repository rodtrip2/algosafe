using System.Buffers.Binary;
using System.Security.Cryptography;
using Algosafe.Core.Crypto;
using Algosafe.Core.Files;
using Algosafe.Core.Signing;

namespace Algosafe.Tests;

/// <summary>Format .sec version 2 : auteur à clé de signature hybride (ECDSA P-384 + ML-DSA-87).</summary>
public class HybridEncryptedFileTests
{
    private static readonly byte[] FolderKey = Primitives.RandomKey();
    private static readonly SigningKey Hybrid = SigningKey.GenerateHybrid();

    private static byte[] Encrypt(byte[] data, SigningKey author)
    {
        using var output = new MemoryStream();
        EncryptedFile.Encrypt(new MemoryStream(data), output, new FileMetadata("Compte-rendu.docx", data.Length, DateTimeOffset.UtcNow, Revision: 3),
            FolderKey, 1, author);
        return output.ToArray();
    }

    private static byte[] Decrypt(byte[] sec, SigningKey author, out FileInfoSec info)
    {
        using var output = new MemoryStream();
        info = EncryptedFile.Decrypt(new MemoryStream(sec), output, v => v == 1 ? FolderKey : null,
            fp => fp.AsSpan().SequenceEqual(author.Fingerprint) ? author.PublicKey : null);
        return output.ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(EncryptedFile.ChunkSize)]
    [InlineData(2 * EncryptedFile.ChunkSize + 7)]
    public void HybridAuthorWritesVersion2AndRoundTrips(int size)
    {
        var data = RandomNumberGenerator.GetBytes(size);
        var sec = Encrypt(data, Hybrid);
        Assert.Equal(EncryptedFile.HybridFormatVersion, BinaryPrimitives.ReadUInt16BigEndian(sec.AsSpan(4)));
        Assert.Equal(data, Decrypt(sec, Hybrid, out var info));
        Assert.Equal("Compte-rendu.docx", info.Metadata.Name);
        Assert.Equal(3, info.Metadata.Revision);
        Assert.Equal(48, info.AuthorFingerprint.Length);
        Assert.Equal(Hybrid.Fingerprint, info.AuthorFingerprint);
    }

    [Fact]
    public void LegacyAuthorStillWritesVersion1()
    {
        using var legacy = SigningKey.Generate();
        var sec = Encrypt([1, 2, 3], legacy);
        Assert.Equal(EncryptedFile.FormatVersion, BinaryPrimitives.ReadUInt16BigEndian(sec.AsSpan(4)));
        Assert.Equal([1, 2, 3], Decrypt(sec, legacy, out _));
    }

    [Fact]
    public void InfoAndVersionTagWorkOnVersion2()
    {
        var sec = Encrypt(new byte[1000], Hybrid);
        Assert.Equal("Compte-rendu.docx", EncryptedFile.ReadInfo(new MemoryStream(sec), _ => FolderKey).Metadata.Name);
        var tag = EncryptedFile.VersionTag(new MemoryStream(sec));
        Assert.Equal(64, tag.Length);
        Assert.NotEqual(tag, EncryptedFile.VersionTag(new MemoryStream(Encrypt(new byte[1000], Hybrid))));
    }

    [Theory]
    [InlineData(10)]      // en-tête
    [InlineData(110)]     // empreinte de l'auteur (48 octets)
    [InlineData(160)]     // métadonnées chiffrées
    [InlineData(-5000)]   // dernier bloc
    [InlineData(-4700)]   // signature ECDSA P-384
    [InlineData(-1)]      // signature ML-DSA-87
    public void AnyModificationIsDetected(int offset)
    {
        var sec = Encrypt(RandomNumberGenerator.GetBytes(70_000), Hybrid);
        sec[offset >= 0 ? offset : sec.Length + offset] ^= 0x01;
        Assert.ThrowsAny<Exception>(() => Decrypt(sec, Hybrid, out _));
    }

    [Fact]
    public void TruncationIsDetected()
    {
        var sec = Encrypt(RandomNumberGenerator.GetBytes(3 * EncryptedFile.ChunkSize), Hybrid);
        int sig = EncryptedFile.SignatureSizeFor(Hybrid);
        var truncated = sec[..^(sig + EncryptedFile.ChunkSize + Primitives.TagSize)].Concat(sec[^sig..]).ToArray();
        Assert.ThrowsAny<Exception>(() => Decrypt(truncated, Hybrid, out _));
    }

    [Fact]
    public void Version2CannotBePassedOffAsVersion1()
    {
        var sec = Encrypt([1, 2, 3], Hybrid);
        BinaryPrimitives.WriteUInt16BigEndian(sec.AsSpan(4), EncryptedFile.FormatVersion);
        Assert.ThrowsAny<Exception>(() => Decrypt(sec, Hybrid, out _));
    }

    [Fact]
    public void UnknownVersionIsRefused()
    {
        var sec = Encrypt([1, 2, 3], Hybrid);
        BinaryPrimitives.WriteUInt16BigEndian(sec.AsSpan(4), 3);
        Assert.Throws<InvalidDataException>(() => Decrypt(sec, Hybrid, out _));
    }
}
