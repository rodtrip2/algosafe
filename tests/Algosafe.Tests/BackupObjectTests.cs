using System.Security.Cryptography;
using Algosafe.Core.Backup;
using Algosafe.Core.Crypto;

namespace Algosafe.Tests;

public class BackupObjectTests
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);

    private static byte[] Sealed(byte[] plain, byte[] hash)
    {
        var o = new MemoryStream();
        BackupObject.Seal(Key, new MemoryStream(plain), o, hash);
        return o.ToArray();
    }

    private static byte[] Opened(byte[] stored, byte[] hash)
    {
        var o = new MemoryStream();
        BackupObject.Open(Key, new MemoryStream(stored), o, hash);
        return o.ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(BackupObject.ChunkSize)]
    [InlineData(2 * BackupObject.ChunkSize + 12345)]
    public void RoundTripInChunks(int size)
    {
        var plain = RandomNumberGenerator.GetBytes(size);
        var hash = SHA256.HashData(plain);
        Assert.Equal(plain, Opened(Sealed(plain, hash), hash));
    }

    [Fact]
    public void TruncatedReorderedOrForeignObjectsAreRefused()
    {
        var plain = RandomNumberGenerator.GetBytes(2 * BackupObject.ChunkSize + 7);
        var hash = SHA256.HashData(plain);
        var stored = Sealed(plain, hash);
        int record = 5 + Primitives.NonceSize + BackupObject.ChunkSize + Primitives.TagSize;

        // Dernier morceau retiré : la fin manque.
        Assert.Throws<InvalidDataException>(() => Opened(stored[..(4 + 2 * record)], hash));
        // Deux premiers morceaux échangés.
        var swapped = (byte[])stored.Clone();
        Array.Copy(stored, 4 + record, swapped, 4, record);
        Array.Copy(stored, 4, swapped, 4 + record, record);
        Assert.Throws<InvalidDataException>(() => Opened(swapped, hash));
        // Objet présenté sous l'empreinte d'un autre.
        Assert.Throws<InvalidDataException>(() => Opened(stored, SHA256.HashData([1, 2, 3])));
        // Un octet de plus après la fin.
        Assert.Throws<InvalidDataException>(() => Opened([.. stored, 0], hash));
    }

    [Fact]
    public void FirstFormatObjectsStayReadable()
    {
        var plain = RandomNumberGenerator.GetBytes(5000);
        var hash = SHA256.HashData(plain);
        Assert.Equal(plain, Opened(Primitives.Seal(Key, plain, hash), hash));
    }

    [Fact]
    public void HashingReadStreamHashesWhatIsRead()
    {
        var data = RandomNumberGenerator.GetBytes(300_000);
        using var s = new HashingReadStream(new MemoryStream(data));
        Assert.Equal(data.Length, s.Length);
        s.CopyTo(Stream.Null);
        Assert.Equal(SHA256.HashData(data), s.Hash());
    }
}
