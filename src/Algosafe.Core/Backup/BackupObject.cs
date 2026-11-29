using System.Buffers.Binary;
using System.Security.Cryptography;
using Algosafe.Core.Crypto;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Backup;

/// <summary>
/// Objet d'une sauvegarde de dossier personnel, chiffré par morceaux de 1 Mio (AES-256-GCM) pour ne jamais tenir
/// un fichier entier en mémoire. Format : « ASB2 », puis des enregistrements [fin (1)] [longueur (4)] [nonce] [chiffré] [étiquette].
/// Chaque morceau est authentifié avec l'empreinte de l'objet, son rang et l'indicateur de fin : ni réordonnancement,
/// ni troncature. Les objets du premier format (un seul bloc scellé) restent lisibles.
/// </summary>
public static class BackupObject
{
    public const int ChunkSize = 1 << 20;
    private static readonly byte[] Magic = "ASB2"u8.ToArray();

    public static void Seal(ReadOnlySpan<byte> key, Stream input, Stream output, byte[] objectHash)
    {
        output.Write(Magic);
        using var aes = new AesGcm(key, Primitives.TagSize);
        var current = new byte[ChunkSize];
        var next = new byte[ChunkSize];
        var cipher = new byte[ChunkSize];
        var tag = new byte[Primitives.TagSize];
        var nonce = new byte[Primitives.NonceSize];
        var head = new byte[5];
        int len = ReadFull(input, current);
        for (ulong index = 0; ; index++)
        {
            int nextLen = len == ChunkSize ? ReadFull(input, next) : 0;
            bool final = nextLen == 0;
            RandomNumberGenerator.Fill(nonce);
            aes.Encrypt(nonce, current.AsSpan(0, len), cipher.AsSpan(0, len), tag, Aad(objectHash, index, final));
            head[0] = final ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(1), len);
            output.Write(head);
            output.Write(nonce);
            output.Write(cipher, 0, len);
            output.Write(tag);
            if (final) break;
            (current, next) = (next, current);
            len = nextLen;
        }
        CryptographicOperations.ZeroMemory(current);
        CryptographicOperations.ZeroMemory(next);
    }

    public static void Open(ReadOnlySpan<byte> key, Stream input, Stream output, byte[] objectHash)
    {
        var magic = new byte[Magic.Length];
        int m = ReadFull(input, magic);
        if (m < Magic.Length || !magic.AsSpan().SequenceEqual(Magic))
        {
            // Premier format : un seul bloc scellé.
            using var all = new MemoryStream();
            all.Write(magic, 0, m);
            input.CopyTo(all);
            output.Write(Primitives.Open(key, all.ToArray(), objectHash));
            return;
        }
        using var aes = new AesGcm(key, Primitives.TagSize);
        var head = new byte[5];
        var nonce = new byte[Primitives.NonceSize];
        var tag = new byte[Primitives.TagSize];
        var cipher = new byte[ChunkSize];
        var plain = new byte[ChunkSize];
        for (ulong index = 0; ; index++)
        {
            if (ReadFull(input, head) != head.Length) throw new InvalidDataException(T("Objet de sauvegarde tronqué.", "Truncated backup object."));
            bool final = head[0] == 1;
            if (head[0] > 1) throw new InvalidDataException(T("Objet de sauvegarde altéré.", "Altered backup object."));
            int len = BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(1));
            if (len < 0 || len > ChunkSize || (!final && len != ChunkSize)) throw new InvalidDataException(T("Objet de sauvegarde altéré.", "Altered backup object."));
            if (ReadFull(input, nonce) != nonce.Length || ReadFull(input, cipher.AsSpan(0, len)) != len || ReadFull(input, tag) != tag.Length)
                throw new InvalidDataException(T("Objet de sauvegarde tronqué.", "Truncated backup object."));
            try { aes.Decrypt(nonce, cipher.AsSpan(0, len), tag, plain.AsSpan(0, len), Aad(objectHash, index, final)); }
            catch (AuthenticationTagMismatchException) { throw new InvalidDataException(T("Objet de sauvegarde altéré.", "Altered backup object.")); }
            output.Write(plain, 0, len);
            if (final)
            {
                if (input.ReadByte() != -1) throw new InvalidDataException(T("Objet de sauvegarde altéré (données après la fin).", "Altered backup object (data after the end)."));
                break;
            }
        }
        CryptographicOperations.ZeroMemory(plain);
    }

    private static byte[] Aad(byte[] hash, ulong index, bool final)
    {
        var aad = new byte[hash.Length + 9];
        hash.CopyTo(aad, 0);
        BinaryPrimitives.WriteUInt64BigEndian(aad.AsSpan(hash.Length), index);
        aad[^1] = final ? (byte)1 : (byte)0;
        return aad;
    }

    private static int ReadFull(Stream s, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length) { int n = s.Read(buffer[total..]); if (n == 0) break; total += n; }
        return total;
    }
}
