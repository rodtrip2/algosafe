using System.Security.Cryptography;
using System.Text;
using Algosafe.Core.Crypto;
using Algosafe.Core.Files;
using Algosafe.Core.Signing;

namespace Algosafe.Tests;

public class EncryptedFileTests
{
    private static readonly byte[] FolderKey = Primitives.RandomKey();

    private static byte[] Encrypt(byte[] data, SigningKey author, string name = "Planning des gardes 2027.xlsx", uint version = 1)
    {
        using var output = new MemoryStream();
        EncryptedFile.Encrypt(new MemoryStream(data), output, new FileMetadata(name, data.Length, DateTimeOffset.UtcNow),
            FolderKey, version, author);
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
    [InlineData(EncryptedFile.ChunkSize - 1)]
    [InlineData(EncryptedFile.ChunkSize)]
    [InlineData(EncryptedFile.ChunkSize + 1)]
    [InlineData(3 * EncryptedFile.ChunkSize + 12345)]
    public void RoundTrip(int size)
    {
        using var author = SigningKey.Generate();
        var data = RandomNumberGenerator.GetBytes(size);
        var back = Decrypt(Encrypt(data, author), author, out var info);
        Assert.Equal(data, back);
        Assert.Equal("Planning des gardes 2027.xlsx", info.Metadata.Name);
        Assert.Equal(size, info.Metadata.Length);
    }

    [Fact]
    public void NameIsHiddenAndPadded()
    {
        using var author = SigningKey.Generate();
        var shortName = Encrypt([1, 2, 3], author, "a.txt");
        var longerName = Encrypt([1, 2, 3], author, "Évaluation annuelle Dupont.docx");
        Assert.Equal(shortName.Length, longerName.Length); // la longueur ne trahit pas le nom
        Assert.DoesNotContain("Dupont", Encoding.UTF8.GetString(longerName));
        Assert.DoesNotContain("valuation", Encoding.Latin1.GetString(longerName));
    }

    [Fact]
    public void ReadInfoGivesNameWithoutContent()
    {
        using var author = SigningKey.Generate();
        var sec = Encrypt(new byte[100_000], author, "compte-rendu.pdf");
        var info = EncryptedFile.ReadInfo(new MemoryStream(sec), _ => FolderKey);
        Assert.Equal("compte-rendu.pdf", info.Metadata.Name);
        Assert.Equal(author.Fingerprint, info.AuthorFingerprint);
    }

    [Theory]
    [InlineData(10)]      // en-tête (identifiant du fichier)
    [InlineData(140)]     // métadonnées chiffrées
    [InlineData(-100)]    // dernier bloc
    [InlineData(-1)]      // signature
    public void AnyModificationIsDetected(int offset)
    {
        using var author = SigningKey.Generate();
        var sec = Encrypt(RandomNumberGenerator.GetBytes(150_000), author);
        sec[offset >= 0 ? offset : sec.Length + offset] ^= 0x01;
        Assert.ThrowsAny<Exception>(() => Decrypt(sec, author, out _));
    }

    [Fact]
    public void TruncationIsDetected()
    {
        using var author = SigningKey.Generate();
        var sec = Encrypt(RandomNumberGenerator.GetBytes(3 * EncryptedFile.ChunkSize), author);
        // Retire le dernier bloc en gardant la signature à la fin.
        var truncated = sec[..^(EncryptedFile.SignatureSize + EncryptedFile.ChunkSize + Primitives.TagSize)]
            .Concat(sec[^EncryptedFile.SignatureSize..]).ToArray();
        Assert.ThrowsAny<Exception>(() => Decrypt(truncated, author, out _));
    }

    [Fact]
    public void UnknownAuthorIsRefused()
    {
        using var author = SigningKey.Generate();
        using var intruder = SigningKey.Generate();
        var sec = Encrypt([1, 2, 3], intruder);
        Assert.Throws<UnauthorizedAccessException>(() => Decrypt(sec, author, out _));
    }

    [Fact]
    public void WrongFolderKeyIsRefused()
    {
        using var author = SigningKey.Generate();
        var sec = Encrypt([1, 2, 3], author);
        Assert.ThrowsAny<CryptographicException>(() =>
            EncryptedFile.ReadInfo(new MemoryStream(sec), _ => Primitives.RandomKey()));
    }

    [Fact]
    public void FileIdIsKeptAcrossVersions()
    {
        using var author = SigningKey.Generate();
        var id = Guid.NewGuid();
        using var o1 = new MemoryStream();
        using var o2 = new MemoryStream();
        var meta = new FileMetadata("x.txt", 1, DateTimeOffset.UtcNow);
        EncryptedFile.Encrypt(new MemoryStream([1]), o1, meta, FolderKey, 1, author, id);
        EncryptedFile.Encrypt(new MemoryStream([1]), o2, meta, FolderKey, 1, author, id);
        Assert.Equal(id, EncryptedFile.ReadInfo(new MemoryStream(o1.ToArray()), _ => FolderKey).FileId);
        Assert.NotEqual(o1.ToArray(), o2.ToArray()); // nouvelle FEK et nouveau nonce à chaque version
    }
}
