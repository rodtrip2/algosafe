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
/// <param name="Marks">Attributs « lecture seule », « caché », « système » (0.58.0). Null : jamais notés (fichier ordinaire, ou
/// écrit par une version plus ancienne) ; <see cref="FileMarks.None"/> : retirés par quelqu'un.</param>
public sealed record FileMetadata(string Name, long Length, DateTimeOffset Modified, Guid? Location = null, string? ReencryptedFrom = null, long? Revision = null, FileMarks? Marks = null);

/// <summary>Informations lisibles d'un fichier .sec, une fois l'en-tête déchiffré.</summary>
public sealed record FileInfoSec(Guid FileId, uint FolderKeyVersion, byte[] AuthorFingerprint, FileMetadata Metadata);

/// <summary>
/// Format de fichier chiffré Algosafe (.sec), versions 1 et 2.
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
/// <para>
/// Version 2 (auteur à clé de signature hybride post-quantique, voir <see cref="Crypto.PostQuantum"/>) : même structure,
/// mais empreinte de l'auteur sur 48 octets (SHA-384) à 100, taille des métadonnées à 148, métadonnées à 152 ;
/// empreintes de l'en-tête et du corps en SHA-384 ; signature hybride ECDSA P-384 + ML-DSA-87 à la fin. La version
/// suit la clé de l'auteur : une clé P-256 écrit la version 1, une clé hybride la version 2.
/// </para>
/// Chaque bloc est authentifié avec l'empreinte de l'en-tête, son numéro et un indicateur de
/// dernier bloc : on ne peut ni modifier l'en-tête, ni réordonner, ni tronquer sans être détecté.
/// <para>
/// Métadonnées en clair (avant chiffrement) : taille 8, date 8, longueur du nom 2, nom, puis extensions facultatives
/// (marqueur, valeur), dans cet ordre : 1 = sous-dossier parent (16), 2 = « rechiffré depuis » (32), 3 = numéro de
/// version (8, depuis l'audit du 30/11, M5), 4 = attributs Windows (1 : 1 lecture seule, 2 caché, 4 système ; 0.58.0). Le bourrage de zéros termine la liste ; un poste plus ancien s'arrête à la
/// première extension qu'il ne connaît pas et lit le reste comme avant.
/// </para>
/// </summary>
public static class EncryptedFile
{
    public const int ChunkSize = 64 * 1024;
    public const ushort FormatVersion = 1;
    public const ushort HybridFormatVersion = 2;
    /// <summary>Taille de la signature d'un fichier de version 1 (ECDSA P-256).</summary>
    public const int SignatureSize = SigningKey.SignatureSize;
    private static readonly byte[] Magic = "ALGS"u8.ToArray();
    private const int MinFixedSize = 136;

    /// <summary>Disposition propre à chaque version du format.</summary>
    private sealed record Layout(ushort Version, int FingerprintSize, HashAlgorithmName Hash, int SignatureSize, byte[] SignatureDomain)
    {
        public int MetaLengthOffset => 100 + FingerprintSize;
        public int FixedSize => MetaLengthOffset + 4;
        public byte[] HashOf(byte[] data) => Version == 1 ? SHA256.HashData(data) : SHA384.HashData(data);
    }

    private static readonly Layout V1 = new(FormatVersion, 32, HashAlgorithmName.SHA256, SigningKey.SignatureSize, "ALGS-signature-v1"u8.ToArray());
    private static readonly Layout V2 = new(HybridFormatVersion, 48, HashAlgorithmName.SHA384, PostQuantum.SignatureSize, "ALGS-signature-v2"u8.ToArray());

    private static Layout LayoutFor(ushort version) => version switch
    {
        FormatVersion => V1,
        HybridFormatVersion => V2,
        _ => throw new InvalidDataException(T($"Version de format non prise en charge : {version}.", $"Unsupported format version: {version}.")),
    };

    /// <summary>Version du format écrite pour un auteur donné.</summary>
    public static ushort FormatVersionFor(SigningKey author) => author.IsHybrid ? HybridFormatVersion : FormatVersion;

    /// <summary>Taille de la signature finale d'un fichier écrit par <paramref name="author"/>.</summary>
    public static int SignatureSizeFor(SigningKey author) => LayoutFor(FormatVersionFor(author)).SignatureSize;
    private const int NamePadding = 256;
    private const uint MetadataIndex = uint.MaxValue;

    /// <summary>Chiffre <paramref name="plaintext"/> vers <paramref name="output"/> et renvoie l'identifiant utilisé.</summary>
    /// <param name="fileId">Identifiant à conserver d'une version à l'autre ; nouveau si null.</param>
    public static Guid Encrypt(Stream plaintext, Stream output, FileMetadata metadata,
        byte[] folderKey, uint folderKeyVersion, SigningKey author, Guid? fileId = null)
    {
        var id = fileId ?? Guid.NewGuid();
        var layout = LayoutFor(FormatVersionFor(author));
        var fek = Primitives.RandomKey();
        try
        {
            var header = new byte[layout.FixedSize];
            Magic.CopyTo(header, 0);
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), layout.Version);
            id.TryWriteBytes(header.AsSpan(8, 16), bigEndian: true, out _);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(24), folderKeyVersion);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(28), ChunkSize);
            RandomNumberGenerator.Fill(header.AsSpan(32, 8));

            var wrappedFek = Primitives.Seal(folderKey, fek, header.AsSpan(0, 40));
            wrappedFek.CopyTo(header, 40);
            author.Fingerprint.CopyTo(header, 100);

            var encMeta = SealMetadata(fek, header, layout, metadata);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(layout.MetaLengthOffset), (uint)encMeta.Length);
            var fullHeader = Primitives.Concat(header, encMeta);
            var headerHash = layout.HashOf(fullHeader);
            output.Write(fullHeader);

            using var bodyHash = IncrementalHash.CreateHash(layout.Hash);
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

            output.Write(author.Sign(SignedData(layout, headerHash, bodyHash.GetHashAndReset())));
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
        var (fixedPart, layout) = ReadFixed(input);
        var metaLen = BinaryPrimitives.ReadUInt32BigEndian(fixedPart.AsSpan(layout.MetaLengthOffset));
        if (metaLen > 64 * 1024) throw new InvalidDataException(T("Métadonnées trop grandes.", "Metadata too large."));
        var encMeta = new byte[metaLen];
        input.ReadExactly(encMeta);
        // Identifiant de version (32 octets dans les deux formats, pas une garantie d'intégrité) : SHA-256.
        return Convert.ToHexString(Primitives.Sha256(Primitives.Concat(fixedPart, encMeta)));
    }

    /// <summary>
    /// Version de clé de dossier d'un fichier .sec dont la signature de l'auteur est valide, sans aucune clé de dossier
    /// (null si l'auteur est inconnu ou la signature invalide). Sert à repérer, à la première ouverture sur un poste,
    /// un journal raccourci : un fichier signé par un rédacteur avec une version de clé que le journal ne connaît pas encore.
    /// </summary>
    public static uint? SignedKeyVersion(Stream input, Func<byte[], byte[]?> authorPublicKey)
    {
        var (fixedPart, layout) = ReadFixed(input);
        var metaLen = BinaryPrimitives.ReadUInt32BigEndian(fixedPart.AsSpan(layout.MetaLengthOffset));
        if (metaLen > 64 * 1024) return null;
        var encMeta = new byte[metaLen];
        input.ReadExactly(encMeta);
        var pub = authorPublicKey(fixedPart.AsSpan(100, layout.FingerprintSize).ToArray());
        if (pub is null || !SigningPublicKey.FingerprintOf(pub).AsSpan().SequenceEqual(fixedPart.AsSpan(100, layout.FingerprintSize))) return null;
        long bodyLength = input.Length - input.Position - layout.SignatureSize;
        if (bodyLength < Primitives.TagSize) return null;
        using var bodyHash = IncrementalHash.CreateHash(layout.Hash);
        var buffer = new byte[81920];
        while (bodyLength > 0)
        {
            int n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, bodyLength));
            if (n == 0) return null;
            bodyHash.AppendData(buffer, 0, n);
            bodyLength -= n;
        }
        var signature = new byte[layout.SignatureSize];
        input.ReadExactly(signature);
        var headerHash = layout.HashOf(Primitives.Concat(fixedPart, encMeta));
        return SigningPublicKey.Verify(pub, SignedData(layout, headerHash, bodyHash.GetHashAndReset()), signature)
            ? BinaryPrimitives.ReadUInt32BigEndian(fixedPart.AsSpan(24))
            : null;
    }

    /// <summary>Lit la partie fixe de l'en-tête, dont la taille dépend de la version du format.</summary>
    private static (byte[] Fixed, Layout Layout) ReadFixed(Stream input)
    {
        var start = new byte[MinFixedSize];
        input.ReadExactly(start);
        if (!start.AsSpan(0, 4).SequenceEqual(Magic)) throw new InvalidDataException(T("Ce n'est pas un fichier Algosafe.", "This is not an Algosafe file."));
        var layout = LayoutFor(BinaryPrimitives.ReadUInt16BigEndian(start.AsSpan(4)));
        if (layout.FixedSize == MinFixedSize) return (start, layout);
        var fixedPart = new byte[layout.FixedSize];
        start.CopyTo(fixedPart, 0);
        input.ReadExactly(fixedPart.AsSpan(MinFixedSize));
        return (fixedPart, layout);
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
        var (header, info, fek, layout) = ReadHeaderAndLayout(input, folderKeyForVersion);
        try
        {
            long bodyStart = input.Position;
            long bodyLength = input.Length - bodyStart - layout.SignatureSize;
            if (bodyLength < Primitives.TagSize) throw new InvalidDataException(T("Fichier tronqué.", "Truncated file."));
            var headerHash = layout.HashOf(header);

            // 1er passage : signature de l'auteur, avant de livrer le moindre octet en clair.
            var pub = authorPublicKey(info.AuthorFingerprint)
                ?? throw new UnauthorizedAccessException(T("Auteur inconnu ou sans droit d'écriture dans ce dossier.", "Unknown author, or author without write access to this folder."));
            if (!SigningPublicKey.FingerprintOf(pub).AsSpan().SequenceEqual(info.AuthorFingerprint))
                throw new UnauthorizedAccessException(T("La clé publique fournie ne correspond pas à l'auteur.", "The public key given does not match the author."));
            using (var bodyHash = IncrementalHash.CreateHash(layout.Hash))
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
                var signature = new byte[layout.SignatureSize];
                input.ReadExactly(signature);
                if (!SigningPublicKey.Verify(pub, SignedData(layout, headerHash, bodyHash.GetHashAndReset()), signature))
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
        var (header, info, fek, _) = ReadHeaderAndLayout(input, folderKeyForVersion);
        return (header, info, fek);
    }

    private static (byte[] Header, FileInfoSec Info, byte[] Fek, Layout Layout) ReadHeaderAndLayout(Stream input, Func<uint, byte[]?> folderKeyForVersion)
    {
        var (fixedPart, layout) = ReadFixed(input);
        if (BinaryPrimitives.ReadUInt32BigEndian(fixedPart.AsSpan(28)) != ChunkSize)
            throw new InvalidDataException(T("Taille de bloc non prise en charge.", "Unsupported block size."));
        var fileId = new Guid(fixedPart.AsSpan(8, 16), bigEndian: true);
        var keyVersion = BinaryPrimitives.ReadUInt32BigEndian(fixedPart.AsSpan(24));
        var metaLen = BinaryPrimitives.ReadUInt32BigEndian(fixedPart.AsSpan(layout.MetaLengthOffset));
        if (metaLen > 64 * 1024) throw new InvalidDataException(T("Métadonnées trop grandes.", "Metadata too large."));
        var encMeta = new byte[metaLen];
        input.ReadExactly(encMeta);

        var folderKey = folderKeyForVersion(keyVersion)
            ?? throw new UnauthorizedAccessException(T($"Clé de dossier version {keyVersion} indisponible.", $"Folder key version {keyVersion} unavailable."));
        var fek = Primitives.Open(folderKey, fixedPart.AsSpan(40, 60), fixedPart.AsSpan(0, 40));
        var metadata = OpenMetadata(fek, fixedPart, layout, encMeta);
        var info = new FileInfoSec(fileId, keyVersion, fixedPart.AsSpan(100, layout.FingerprintSize).ToArray(), metadata);
        return (Primitives.Concat(fixedPart, encMeta), info, fek, layout);
    }

    private const byte LocationMarker = 1, ReencryptedMarker = 2, RevisionMarker = 3, MarksMarker = 4;

    private static byte[] SealMetadata(byte[] fek, byte[] fixedHeader, Layout layout, FileMetadata m)
    {
        var name = Encoding.UTF8.GetBytes(m.Name);
        if (name.Length > ushort.MaxValue) throw new ArgumentException(T("Nom de fichier trop long.", "File name too long."));
        byte[]? from = m.ReencryptedFrom is null ? null : Convert.FromHexString(m.ReencryptedFrom);
        if (from is { Length: not 32 }) throw new ArgumentException(T("Étiquette de version invalide.", "Invalid version tag."));
        if (m.Revision is < 1) throw new ArgumentException(T("Numéro de version invalide.", "Invalid revision number."));
        int raw = 8 + 8 + 2 + name.Length + (m.Location is null ? 0 : 1 + 16) + (from is null ? 0 : 1 + 32) + (m.Revision is null ? 0 : 1 + 8) + (m.Marks is null ? 0 : 1 + 1);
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
        if (m.Revision is { } rev)
        {
            plain[at] = RevisionMarker;
            BinaryPrimitives.WriteInt64BigEndian(plain.AsSpan(at + 1), rev);
            at += 9;
        }
        // La plus récente toujours en dernier : un poste plus ancien s'arrête à la première extension qu'il ne connaît pas.
        if (m.Marks is { } marks)
        {
            plain[at] = MarksMarker;
            plain[at + 1] = (byte)(marks & FileMarks.All);
        }

        var ct = new byte[padded + Primitives.TagSize];
        using var aes = new AesGcm(fek, Primitives.TagSize);
        aes.Encrypt(ChunkNonce(fixedHeader.AsSpan(32, 8).ToArray(), MetadataIndex), plain,
            ct.AsSpan(0, padded), ct.AsSpan(padded), MetadataAad(fixedHeader, layout));
        return ct;
    }

    private static FileMetadata OpenMetadata(byte[] fek, byte[] fixedHeader, Layout layout, byte[] encMeta)
    {
        if (encMeta.Length < Primitives.TagSize + 18) throw new InvalidDataException(T("Métadonnées tronquées.", "Truncated metadata."));
        int len = encMeta.Length - Primitives.TagSize;
        var plain = new byte[len];
        using var aes = new AesGcm(fek, Primitives.TagSize);
        aes.Decrypt(ChunkNonce(fixedHeader.AsSpan(32, 8).ToArray(), MetadataIndex), encMeta.AsSpan(0, len),
            encMeta.AsSpan(len), plain, MetadataAad(fixedHeader, layout));
        var length = BinaryPrimitives.ReadInt64BigEndian(plain.AsSpan(0));
        var modified = DateTimeOffset.FromUnixTimeMilliseconds(BinaryPrimitives.ReadInt64BigEndian(plain.AsSpan(8)));
        int nameLen = BinaryPrimitives.ReadUInt16BigEndian(plain.AsSpan(16));
        if (18 + nameLen > len) throw new InvalidDataException(T("Nom de fichier corrompu.", "Corrupted file name."));
        Guid? location = null;
        string? reencryptedFrom = null;
        long? revision = null;
        FileMarks? marks = null;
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
            else if (plain[ext] == MarksMarker && ext + 2 <= len) { marks = (FileMarks)plain[ext + 1] & FileMarks.All; ext += 2; }
            else break; // bourrage, ou extension inconnue d'une version plus récente
        }
        return new FileMetadata(Encoding.UTF8.GetString(plain, 18, nameLen), length, modified, location, reencryptedFrom, revision, marks);
    }

    // Les métadonnées sont liées à la partie fixe de l'en-tête, hors champ « taille » (écrit après).
    private static byte[] MetadataAad(byte[] fixedHeader, Layout layout) =>
        Primitives.Concat(fixedHeader.AsSpan(0, layout.MetaLengthOffset).ToArray(), "meta"u8.ToArray());

    private static byte[] ChunkNonce(byte[] prefix, uint index) => Primitives.Concat(prefix, Primitives.UInt32BE(index));

    private static byte[] ChunkAad(byte[] headerHash, uint index, bool isFinal) =>
        Primitives.Concat(headerHash, Primitives.UInt32BE(index), [isFinal ? (byte)1 : (byte)0]);

    private static byte[] SignedData(Layout layout, byte[] headerHash, byte[] bodyHash) =>
        Primitives.Concat(layout.SignatureDomain, headerHash, bodyHash);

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
