using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;

namespace Algosafe.Core.Sync;

/// <summary>Un fichier chiffré du partage, vu avec la clé : nom réel, taille, date, étiquette de version.</summary>
public sealed record RemoteEntry(Guid FileId, string Name, long Length, DateTimeOffset Modified,
    uint KeyVersion, string? AuthorSid, string VersionTag, string SecPath);

/// <summary>Le fichier .sec a changé sur le partage depuis la version attendue.</summary>
public sealed class RemoteChangedException(string message) : IOException(message);

/// <summary>
/// Un dossier Algosafe ouvert : lecture et écriture de ses fichiers chiffrés sur le partage.
/// Les versions remplacées et les fichiers supprimés sont conservés dans <c>.algosafe\versions</c>
/// et <c>.algosafe\corbeille</c> (gérés par le client, le serveur n'a rien à installer).
/// </summary>
public sealed class SecureFolder : IDisposable
{
    public const int KeptVersions = 10;
    private readonly FolderKeyRing _ring;
    private readonly SigningKey _me;

    public SecureFolder(string path, FolderJournal journal, FolderKeyRing ring, SigningKey me, string mySid)
    {
        Path = path; Journal = journal; _ring = ring; _me = me; MySid = mySid;
    }

    public string Path { get; }
    public FolderJournal Journal { get; }
    public string MySid { get; }
    public bool CanWrite => Journal.Current.Member(MySid)?.Role.CanWrite() == true;

    /// <summary>Ouvre un dossier avec l'identité du compte courant (DPAPI-NG en production).</summary>
    public static SecureFolder Open(string path, IMemberKeyProtector protector, IdentityStore identities, PinStore? pins = null)
    {
        FolderJournal journal;
        if (pins is null) journal = FolderJournal.Load(path);
        else
        {
            var first = FolderJournal.Load(path);
            var pinned = pins.Get(first.Current.FolderId);
            if (pinned is null) { pins.Set(first.Current.FolderId, first.Entries[0].Hash()); journal = first; }
            else journal = FolderJournal.Load(path, pinned);
        }
        var ring = FolderKeys.Unlock(journal.Current, protector);
        var me = identities.OpenOwn(protector);
        return new SecureFolder(path, journal, ring, me, protector.CurrentUserSid);
    }

    /// <summary>Fichiers lisibles du dossier. Les fichiers illisibles sont listés dans <paramref name="errors"/>.</summary>
    public List<RemoteEntry> List(List<string>? errors = null)
    {
        var result = new List<RemoteEntry>();
        foreach (var sec in Directory.GetFiles(Path, "*.sec"))
        {
            try { result.Add(Read(sec)); }
            catch (Exception ex) when (IsReadError(ex)) { errors?.Add($"{System.IO.Path.GetFileName(sec)} : {ex.Message}"); }
        }
        return result;
    }

    public RemoteEntry? Find(Guid fileId)
    {
        var sec = SecPath(fileId);
        return File.Exists(sec) ? Read(sec) : null;
    }

    /// <summary>Vérifie la signature et déchiffre vers <paramref name="output"/>.</summary>
    public RemoteEntry DecryptTo(Guid fileId, Stream output)
    {
        var sec = SecPath(fileId);
        using var input = new FileStream(sec, FileMode.Open, FileAccess.Read, FileShare.Read);
        var tag = EncryptedFile.VersionTag(input);
        var keyVersion = KeyVersionOf(input);
        input.Position = 0;
        var info = EncryptedFile.Decrypt(input, output, _ring.ForVersion, fp => Journal.WriterKey(fp, keyVersion));
        return ToEntry(info, tag, sec);
    }

    /// <summary>
    /// Chiffre et dépose un fichier. Avec <paramref name="fileId"/>, remplace ce fichier à condition qu'il soit
    /// encore à la version <paramref name="expectedTag"/> (sinon <see cref="RemoteChangedException"/>).
    /// </summary>
    public RemoteEntry Write(string name, Stream content, DateTimeOffset modified, Guid? fileId = null, string? expectedTag = null)
    {
        if (!CanWrite) throw new UnauthorizedAccessException("Vous n'avez pas le droit d'écrire dans ce dossier.");
        var id = fileId ?? Guid.NewGuid();
        var tmpDir = MetaDir("tmp");
        var tmp = System.IO.Path.Combine(tmpDir, $"{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            {
                long length = content.CanSeek ? content.Length - content.Position : -1;
                if (length < 0)
                {
                    var buffer = new MemoryStream();
                    content.CopyTo(buffer);
                    buffer.Position = 0; content = buffer; length = buffer.Length;
                }
                EncryptedFile.Encrypt(content, output, new FileMetadata(name, length, modified), _ring.Current, _ring.CurrentVersion, _me, id);
            }
            var sec = SecPath(id);
            if (File.Exists(sec))
            {
                if (expectedTag is not null && TagOf(sec) != expectedTag)
                    throw new RemoteChangedException($"« {name} » a été modifié sur le partage entre-temps.");
                ArchiveVersion(id, sec);
            }
            else if (expectedTag is not null)
                throw new RemoteChangedException($"« {name} » a été supprimé du partage entre-temps.");
            File.Move(tmp, sec, overwrite: true);
            return Read(sec);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    /// <summary>Déplace un fichier vers la corbeille du dossier (si encore à la version attendue).</summary>
    public void Delete(Guid fileId, string? expectedTag = null)
    {
        if (!CanWrite) throw new UnauthorizedAccessException("Vous n'avez pas le droit de supprimer dans ce dossier.");
        var sec = SecPath(fileId);
        if (!File.Exists(sec)) return;
        if (expectedTag is not null && TagOf(sec) != expectedTag)
            throw new RemoteChangedException("Le fichier a été modifié sur le partage entre-temps.");
        File.Move(sec, System.IO.Path.Combine(MetaDir("corbeille"), $"{fileId}-{DateTime.UtcNow:yyyyMMddHHmmssfff}.sec"));
    }

    public string SecPath(Guid fileId) => System.IO.Path.Combine(Path, $"{fileId}.sec");

    public static string TagOf(string secPath)
    {
        using var s = new FileStream(secPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return EncryptedFile.VersionTag(s);
    }

    private RemoteEntry Read(string sec)
    {
        using var s = new FileStream(sec, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var tag = EncryptedFile.VersionTag(s);
        s.Position = 0;
        return ToEntry(EncryptedFile.ReadInfo(s, _ring.ForVersion), tag, sec);
    }

    private RemoteEntry ToEntry(FileInfoSec info, string tag, string sec) =>
        new(info.FileId, info.Metadata.Name, info.Metadata.Length, info.Metadata.Modified, info.FolderKeyVersion,
            Journal.AuthorSid(info.AuthorFingerprint), tag, sec);

    private void ArchiveVersion(Guid id, string sec)
    {
        var dir = MetaDir(System.IO.Path.Combine("versions", id.ToString()));
        File.Move(sec, System.IO.Path.Combine(dir, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}.sec"));
        foreach (var old in Directory.GetFiles(dir, "*.sec").Order(StringComparer.Ordinal).SkipLast(KeptVersions))
            File.Delete(old);
    }

    private string MetaDir(string sub)
    {
        var d = System.IO.Path.Combine(Path, FolderJournal.MetaDirectory, sub);
        Directory.CreateDirectory(d);
        return d;
    }

    private static uint KeyVersionOf(Stream s)
    {
        long pos = s.Position;
        s.Position = 24;
        var b = new byte[4];
        s.ReadExactly(b);
        s.Position = pos;
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(b);
    }

    internal static bool IsReadError(Exception ex) =>
        ex is UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException or EndOfStreamException;

    public void Dispose() { _ring.Dispose(); _me.Dispose(); }
}
