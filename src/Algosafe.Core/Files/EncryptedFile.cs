using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Algosafe.Core.Crypto;
using Algosafe.Core.Signing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Files;

/// <summary>Métadonnées chiffrées d'un fichier : nom réel, taille, date de modification.</summary>
/// <param name="Location">
/// Sous-dossier qui contient l'élément (<see cref="Guid.Empty"/> pour la racine), chiffré et signé avec le nom :
/// un fichier déplacé à la main sur le partage est reconnu. Null pour les fichiers écrits avant cette protection.
/// </param>
/// <param name="ReencryptedFrom">
/// Rechiffrement sans changement de contenu (nouvelle clé après un retrait) : étiquette de version du dernier
/// enregistrement réel de ce contenu. Les postes qui avaient cette version n'ont rien à télécharger ni à comparer.
/// </param>
/// <param name="Revision">Numéro de version signé, augmenté à chaque enregistrement (null : fichier écrit avant cette
/// extension). Un poste refuse une version plus ancienne que la dernière qu'il a acceptée : rejeu d'une ancienne version.</param>
public sealed record FileMetadata(string Name, long Length, DateTimeOffset Modified, Guid? Location = null, string? ReencryptedFrom = null, long? Revision = null);

/// <summary>Informations lisibles d'un fichier .sec, une fois l'en-tête déchiffré.</summary>
public sealed record FileInfoSec(Guid FileId, uint FolderKeyVersion, byte[] AuthorFingerprint, FileMetadata Metadata);

/// <summary>
/// Format de fichier chiffré Algosafe (.sec), version 1.
///
/// Structure (entiers en gros-boutiste) :
/// <code>
///   0  "ALGS"                       4
///   4  version du format (1)        2
///   6  drapeaux (0)                 2
///   8  identifiant du fichier       16   (UUID stable, sert de nom sur le partage)
///  24  version de la clé de dossier 4
///  28  taille des blocs             4    (65 536)
///  32  préfixe de nonce             8    (aléatoire, propre à chaque version du fichier)
///  40  FEK emballée                 60   (AES-GCM par la clé de dossier : nonce 12 + 32 + tag 16)
/// 100  empreinte de l'auteur        32   (SHA-256 de sa clé publique de signature)
/// 132  taille des métadonnées       4
/// 136  métadonnées chiffrées        n    (AES-GCM par la FEK, nom complété à un multiple de 256 octets)
///      blocs                             (chacun : chiffré + tag 16)
///      signature de l'auteur        64   (ECDSA P-256 sur l'empreinte de l'en-tête et du corps)
/// </code>
/// Chaque bloc est authentifié avec l'empreinte de l'en-tête, son numéro et un indicateur de
/// dernier bloc : on ne peut ni modifier l'en-tête, ni réordonner, ni tronquer sans être détecté.
/// <para>
/// Métadonnées en clair (avant chiffrement) : taille 8, date 8, longueur du nom 2, nom, puis extensions facultatives
/// (marqueur, valeur), dans cet ordre : 1 = sous-dossier parent (16), 2 = « rechiffré depuis » (32), 3 = numéro de
/// version (8, depuis l'audit du 30/11, M5). Le bourrage de zéros termine la liste ; un poste plus ancien s'arrête à la
/// première extension qu'il ne connaît pas et lit le reste comme avant.
/// </para>
/// </summary>
public static class EncryptedFile
{
    public const int ChunkSize = 64 * 1024;
    public const ushort FormatVersion = 1;
    public const int SignatureSize = SigningKey.SignatureSize;
    private static readonly byte[] Magic = "ALGS"u8.ToArray();
    private const int FixedHeaderSize = 136;
    private const int NamePadding = 256;
    private const uint MetadataIndex = uint.MaxValue;

    /// <summary>Chiffre <paramref name="plaintext"/> vers <paramref name="output"/> et renvoie l'identifiant utilisé.</summary>
    /// <param name="fileId">Identifiant à conserver d'une version à l'autre ; nouveau si null.</param>
    public static Guid Encrypt(Stream plaintext, Stream output, FileMetadata metadata,
        byte[] folderKey, uint folderKeyVersion, SigningKey author, Guid? fileId = null)
    {
        var id = fileId ?? Guid.NewGuid();
        var fek = Primitives.RandomKey();
        try
        {
            var header = new byte[FixedHeaderSize];
            Magic.CopyTo(header, 0);
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), FormatVersion);
            id.TryWriteBytes(header.AsSpan(8, 16), bigEndian: true, out _);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(24), folderKeyVersion);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(28), ChunkSize);
            RandomNumberGenerator.Fill(header.AsSpan(32, 8));

            var wrappedFek = Primitives.Seal(folderKey, fek, header.AsSpan(0, 40));
            wrappedFek.CopyTo(header, 40);
            author.Fingerprint.CopyTo(header, 100);

            var encMeta = SealMetadata(fek, header, metadata);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(132), (uint)encMeta.Length);
            var fullHeader = Primitives.Concat(header, encMeta);
            var headerHash = Primitives.Sha256(fullHeader);
            output.Write(fullHeader);

            using var bodyHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var aes = new AesGcm(fek, Primitives.TagSize);
            var noncePrefix = header.AsSpan(32, 8).ToArray();
            var current = new byte[ChunkSize];
            var next = new byte[ChunkSize];
            int currentLen = ReadFull(plaintext, current);
            uint index = 0;
            while (true)
            {
                int nextLen = currentLen == ChunkSize ? ReadFull(plaintext, next) : 0;
                bool isFinal = nextLen == 0;
                var chunk = new byte[currentLen + Primitives.TagSize];
                aes.Encrypt(ChunkNonce(noncePrefix, index), current.AsSpan(0, currentLen),
                    chunk.AsSpan(0, currentLen), chunk.AsSpan(currentLen), ChunkAad(headerHash, index, isFinal));
                output.Write(chunk);
                bodyHash.AppendData(chunk);
                if (isFinal) break;
                (current, next) = (next, current);
                currentLen = nextLen;
                index = checked(index + 1);
            }

            output.Write(author.Sign(SignedData(headerHash, bodyHash.GetHashAndReset())));
            return id;
        }
        finally { CryptographicOperations.ZeroMemory(fek); }
    }

    /// <summary>
    /// Étiquette de version d'un fichier .sec, sans aucune clé : empreinte SHA-256 de son en-tête.
    /// Chaque écriture tire une nouvelle FEK et un nouveau nonce, donc chaque version a une étiquette unique.
    /// </summary>
    public static string VersionTag(Stream input)
    {
        var fixedPart = new byte[FixedHeaderSize];
        input.ReadExactly(fixedPart);
        if (!fixedPart.AsSpan(0, 4).SequenceEqual(Magic)) throw new InvalidDataException(T("Ce n'est pas un fichier Algosafe.", "This is not an Algosafe file."));
        var metaLen = BinaryPrimitives.ReadUInt32BigEndian(fixedPart.AsSpan(132));
        if (metaLen > 64 * 1024) throw new InvalidDataException(T("Métadonnées trop grandes.", "Metadata too large."));
        var encMeta = new byte[metaLen];
        input.ReadExactly(encMeta);
        return Convert.ToHexString(Primitives.Sha256(Primitives.Concat(fixedPart, encMeta)));
    }

    /// <summary>Lit l'en-tête et déchiffre les métadonnées (nom réel) sans toucher au contenu.</summary>
    public static FileInfoSec ReadInfo(Stream input, Func<uint, byte[]?> folderKeyForVersion)
    {
        var (_, info, fek) = ReadHeader(input, folderKeyForVersion);
        CryptographicOperations.ZeroMemory(fek);
        return info;
    }

    /// <summary>
    /// Vérifie la signature puis déchiffre. <paramref name="authorPublicKey"/> renvoie la clé publique
    /// de l'auteur si celui-ci a le droit d'écrire dans le dossier, sinon null (fichier refusé).
    /// Le flux d'entrée doit permettre le déplacement (deux passages : vérification, puis déchiffrement).
    /// </summary>
    public static FileInfoSec Decrypt(Stream input, Stream output, Func<uint, byte[]?> folderKeyForVersion,
        Func<byte[], byte[]?> authorPublicKey)
    {
        if (!input.CanSeek) throw new ArgumentException(T("Le flux d'entrée doit permettre le déplacement.", "The input stream must be seekable."), nameof(input));
        var (header, info, fek) = ReadHeader(input, folderKeyForVersion);
        try
        {
            long bodyStart = input.Position;
            long bodyLength = input.Length - bodyStart - SignatureSize;
            if (bodyLength < Primitives.TagSize) throw new InvalidDataException(T("Fichier tronqué.", "Truncated file."));
            var headerHash = Primitives.Sha256(header);

            // 1er passage : signature de l'auteur, avant de livrer le moindre octet en clair.
            var pub = authorPublicKey(info.AuthorFingerprint)
                ?? throw new UnauthorizedAccessException(T("Auteur inconnu ou sans droit d'écriture dans ce dossier.", "Unknown author, or author without write access to this folder."));
            if (!SigningPublicKey.FingerprintOf(pub).AsSpan().SequenceEqual(info.AuthorFingerprint))
                throw new UnauthorizedAccessException(T("La clé publique fournie ne correspond pas à l'auteur.", "The public key given does not match the author."));
            using (var bodyHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                long remaining = bodyLength;
                while (remaining > 0)
                {
                    int n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                    if (n == 0) throw new InvalidDataException(T("Fichier tronqué.", "Truncated file."));
                    bodyHash.AppendData(buffer, 0, n);
                    remaining -= n;
                }
                var signature = new byte[SignatureSize];
                input.ReadExactly(signature);
                if (!SigningPublicKey.Verify(pub, SignedData(headerHash, bodyHash.GetHashAndReset()), signature))
                    throw new CryptographicException(T("Signature de l'auteur invalide : fichier modifié ou falsifié.", "Invalid author signature: file modified or forged."));
            }

            // 2e passage : déchiffrement bloc par bloc.
            input.Position = bodyStart;
            var noncePrefix = header.AsSpan(32, 8).ToArray();
            using var aes = new AesGcm(fek, Primitives.TagSize);
            var chunk = new byte[ChunkSize + Primitives.TagSize];
            var plain = new byte[ChunkSize];
            long left = bodyLength, written = 0;
            uint index = 0;
            while (left > 0)
            {
                int len = (int)Math.Min(chunk.Length, left);
                if (len < Primitives.TagSize) throw new InvalidDataException(T("Bloc tronqué.", "Truncated block."));
                input.ReadExactly(chunk, 0, len);
                left -= len;
                bool isFinal = left == 0;
                int plainLen = len - Primitives.TagSize;
                aes.Decrypt(ChunkNonce(noncePrefix, index), chunk.AsSpan(0, plainLen),
                    chunk.AsSpan(plainLen, Primitives.TagSize), plain.AsSpan(0, plainLen),
                    ChunkAad(headerHash, index, isFinal));
                output.Write(plain, 0, plainLen);
                written += plainLen;
                index++;
            }
            if (written != info.Metadata.Length) throw new InvalidDataException(T("Taille déchiffrée incohérente.", "Inconsistent decrypted size."));
            return info;
        }
        finally { CryptographicOperations.ZeroMemory(fek); }
    }

    private static (byte[] Header, FileInfoSec Info, byte[] Fek) ReadHeader(Stream input, Func<uint, byte[]?> folderKeyForVersion)
    {
        var fixedPart = new byte[FixedHeaderSize];
        input.ReadExactly(fixedPart);
        if (!fixedPart.AsSpan(0, 4).SequenceEqual(Magic)) throw new InvalidDataException(T("Ce n'est pas un fichier Algosafe.", "This is not an Algosafe file."));
        var version = BinaryPrimitives.ReadUInt16BigEndian(fixedPart.AsSpan(4));
        if (version != FormatVersion) throw new InvalidDataException(T($"Version de format non prise en charge : {version}.", $"Unsupported format version: {version}."));
        if (BinaryPrimitives.ReadUInt32BigEndian(fixedPart.AsSpan(28)) != ChunkSize)
            throw new InvalidDataException(T("Taille de bloc non prise en charge.", "Unsupported block size."));
        var fileId = new Guid(fixedPart.AsSpan(8, 16), bigEndian: true);
        var keyVersion = BinaryPrimitives.ReadUInt32BigEndian(fixedPart.AsSpan(24));
        var metaLen = BinaryPrimitives.ReadUInt32BigEndian(fixedPart.AsSpan(132));
        if (metaLen > 64 * 1024) throw new InvalidDataException(T("Métadonnées trop grandes.", "Metadata too large."));
        var encMeta = new byte[metaLen];
        input.ReadExactly(encMeta);

        var folderKey = folderKeyForVersion(keyVersion)
            ?? throw new UnauthorizedAccessException(T($"Clé de dossier version {keyVersion} indisponible.", $"Folder key version {keyVersion} unavailable."));
        var fek = Primitives.Open(folderKey, fixedPart.AsSpan(40, 60), fixedPart.AsSpan(0, 40));
        var metadata = OpenMetadata(fek, fixedPart, encMeta);
        var info = new FileInfoSec(fileId, keyVersion, fixedPart.AsSpan(100, 32).ToArray(), metadata);
        return (Primitives.Concat(fixedPart, encMeta), info, fek);
    }

    private const byte LocationMarker = 1, ReencryptedMarker = 2, RevisionMarker = 3;

    private static byte[] SealMetadata(byte[] fek, byte[] fixedHeader, FileMetadata m)
    {
        var name = Encoding.UTF8.GetBytes(m.Name);
        if (name.Length > ushort.MaxValue) throw new ArgumentException(T("Nom de fichier trop long.", "File name too long."));
        byte[]? from = m.ReencryptedFrom is null ? null : Convert.FromHexString(m.ReencryptedFrom);
        if (from is { Length: not 32 }) throw new ArgumentException(T("Étiquette de version invalide.", "Invalid version tag."));
        if (m.Revision is < 1) throw new ArgumentException(T("Numéro de version invalide.", "Invalid revision number."));
        int raw = 8 + 8 + 2 + name.Length + (m.Location is null ? 0 : 1 + 16) + (from is null ? 0 : 1 + 32) + (m.Revision is null ? 0 : 1 + 8);
        int padded = (raw + NamePadding - 1) / NamePadding * NamePadding;
        var plain = new byte[padded];
        BinaryPrimitives.WriteInt64BigEndian(plain.AsSpan(0), m.Length);
        BinaryPrimitives.WriteInt64BigEndian(plain.AsSpan(8), m.Modified.ToUnixTimeMilliseconds());
        BinaryPrimitives.WriteUInt16BigEndian(plain.AsSpan(16), (ushort)name.Length);
        name.CopyTo(plain, 18);
        // Extensions facultatives après le nom : marqueur puis valeur ; le bourrage (zéros) termine la liste. Un ancien
        // fichier se lit donc sans extension, et un ancien poste ignore ces octets.
        int at = 18 + name.Length;
        if (m.Location is { } loc)
        {
            plain[at] = LocationMarker;
            loc.TryWriteBytes(plain.AsSpan(at + 1, 16));
            at += 17;
        }
        if (from is not null)
        {
            plain[at] = ReencryptedMarker;
            from.CopyTo(plain, at + 1);
            at += 33;
        }
        // Toujours en dernier : un poste plus ancien s'arrête à la première extension qu'il ne connaît pas.
        if (m.Revision is { } rev)
        {
            plain[at] = RevisionMarker;
            BinaryPrimitives.WriteInt64BigEndian(plain.AsSpan(at + 1), rev);
        }

        var ct = new byte[padded + Primitives.TagSize];
        using var aes = new AesGcm(fek, Primitives.TagSize);
        aes.Encrypt(ChunkNonce(fixedHeader.AsSpan(32, 8).ToArray(), MetadataIndex), plain,
            ct.AsSpan(0, padded), ct.AsSpan(padded), MetadataAad(fixedHeader));
        return ct;
    }

    private static FileMetadata OpenMetadata(byte[] fek, byte[] fixedHeader, byte[] encMeta)
    {
        if (encMeta.Length < Primitives.TagSize + 18) throw new InvalidDataException(T("Métadonnées tronquées.", "Truncated metadata."));
        int len = encMeta.Length - Primitives.TagSize;
        var plain = new byte[len];
        using var aes = new AesGcm(fek, Primitives.TagSize);
        aes.Decrypt(ChunkNonce(fixedHeader.AsSpan(32, 8).ToArray(), MetadataIndex), encMeta.AsSpan(0, len),
            encMeta.AsSpan(len), plain, MetadataAad(fixedHeader));
        var length = BinaryPrimitives.ReadInt64BigEndian(plain.AsSpan(0));
        var modified = DateTimeOffset.FromUnixTimeMilliseconds(BinaryPrimitives.ReadInt64BigEndian(plain.AsSpan(8)));
        int nameLen = BinaryPrimitives.ReadUInt16BigEndian(plain.AsSpan(16));
        if (18 + nameLen > len) throw new InvalidDataException(T("Nom de fichier corrompu.", "Corrupted file name."));
        Guid? location = null;
        string? reencryptedFrom = null;
        long? revision = null;
        int ext = 18 + nameLen;
        while (ext < len)
        {
            if (plain[ext] == LocationMarker && ext + 17 <= len) { location = new Guid(plain.AsSpan(ext + 1, 16)); ext += 17; }
            else if (plain[ext] == ReencryptedMarker && ext + 33 <= len) { reencryptedFrom = Convert.ToHexString(plain, ext + 1, 32); ext += 33; }
            else if (plain[ext] == RevisionMarker && ext + 9 <= len)
            {
                revision = BinaryPrimitives.ReadInt64BigEndian(plain.AsSpan(ext + 1));
                if (revision < 1) throw new InvalidDataException(T("Numéro de version corrompu.", "Corrupted revision number."));
                ext += 9;
            }
            else break; // bourrage, ou extension inconnue d'une version plus récente
        }
        return new FileMetadata(Encoding.UTF8.GetString(plain, 18, nameLen), length, modified, location, reencryptedFrom, revision);
    }

    // Les métadonnées sont liées à la partie fixe de l'en-tête, hors champ « taille » (écrit après).
    private static byte[] MetadataAad(byte[] fixedHeader) => Primitives.Concat(fixedHeader.AsSpan(0, 132).ToArray(), "meta"u8.ToArray());

    private static byte[] ChunkNonce(byte[] prefix, uint index) => Primitives.Concat(prefix, Primitives.UInt32BE(index));

    private static byte[] ChunkAad(byte[] headerHash, uint index, bool isFinal) =>
        Primitives.Concat(headerHash, Primitives.UInt32BE(index), [isFinal ? (byte)1 : (byte)0]);

    private static byte[] SignedData(byte[] headerHash, byte[] bodyHash) =>
        Primitives.Concat("ALGS-signature-v1"u8.ToArray(), headerHash, bodyHash);

    private static int ReadFull(Stream s, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = s.Read(buffer, total, buffer.Length - total);
            if (n == 0) break;
            total += n;
        }
        return total;
    }
}
