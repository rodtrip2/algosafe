using System.Buffers.Binary;
using System.Security.Cryptography;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Crypto;

/// <summary>Petits utilitaires cryptographiques communs (AES-256-GCM, aléa, empreintes).</summary>
public static class Primitives
{
    public const int KeySize = 32;
    public const int NonceSize = 12;
    public const int TagSize = 16;

    public static byte[] RandomKey() => RandomNumberGenerator.GetBytes(KeySize);

    /// <summary>Chiffre avec AES-256-GCM. Résultat : nonce (12) || chiffré || tag (16).</summary>
    public static byte[] Seal(ReadOnlySpan<byte> key, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> aad)
    {
        var output = new byte[NonceSize + plaintext.Length + TagSize];
        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintext, output.AsSpan(NonceSize, plaintext.Length),
            output.AsSpan(NonceSize + plaintext.Length, TagSize), aad);
        return output;
    }

    /// <summary>Déchiffre un résultat de <see cref="Seal"/>. Lève <see cref="CryptographicException"/> si altéré.</summary>
    public static byte[] Open(ReadOnlySpan<byte> key, ReadOnlySpan<byte> sealedData, ReadOnlySpan<byte> aad)
    {
        if (sealedData.Length < NonceSize + TagSize)
            throw new CryptographicException(T("Données chiffrées tronquées.", "Truncated encrypted data."));
        int len = sealedData.Length - NonceSize - TagSize;
        var plaintext = new byte[len];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(sealedData[..NonceSize], sealedData.Slice(NonceSize, len),
            sealedData.Slice(NonceSize + len, TagSize), plaintext, aad);
        return plaintext;
    }

    public static byte[] Sha256(ReadOnlySpan<byte> data) => SHA256.HashData(data);

    public static byte[] Sha384(ReadOnlySpan<byte> data) => SHA384.HashData(data);

    public static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        int offset = 0;
        foreach (var p in parts) { p.CopyTo(result, offset); offset += p.Length; }
        return result;
    }

    public static byte[] UInt32BE(uint value)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, value);
        return b;
    }
}
