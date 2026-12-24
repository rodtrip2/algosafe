using System.Net;
using Algosafe.Core.Remote;
using SMBLibrary;
using SMBLibrary.Client;
using static Algosafe.Core.Text.Lang;
using FileAttributes = SMBLibrary.FileAttributes;

namespace Algosafe.Remote.Smb;

/// <summary>Emplacement d'un partage réseau : <c>\\serveur\partage\sous\dossier</c> ou <c>smb://serveur/partage/sous/dossier</c>.</summary>
public sealed record SmbLocation(string Server, string Share, string BasePath)
{
    public static SmbLocation Parse(string text)
    {
        var t = text.Trim();
        if (t.StartsWith("smb://", StringComparison.OrdinalIgnoreCase)) t = t[6..];
        else if (t.StartsWith(@"\\", StringComparison.Ordinal) || t.StartsWith("//", StringComparison.Ordinal)) t = t[2..];
        else throw new ArgumentException(T("Partage attendu sous la forme \\\\serveur\\partage\\dossier.", "Share expected as \\\\server\\share\\folder."));
        var parts = t.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) throw new ArgumentException(T("Indiquez au moins le serveur et le partage.", "Give at least the server and the share."));
        return new SmbLocation(parts[0], parts[1], string.Join('\\', parts.Skip(2)));
    }

    /// <summary>Chemin dans le partage d'un chemin relatif à <see cref="BasePath"/> (« / » → « \ »).</summary>
    public string Full(string relative)
    {
        var rel = relative.Replace('/', '\\').Trim('\\');
        return BasePath.Length == 0 ? rel : rel.Length == 0 ? BasePath : BasePath + "\\" + rel;
    }

    public override string ToString() => $@"\\{Server}\{Share}" + (BasePath.Length > 0 ? @"\" + BasePath : "");
}

/// <summary>
/// Partage réseau Windows (SMB 2/3) atteint sans Windows (0.28.0), par exemple depuis l'application Android en Wi-Fi
/// interne ou par VPN. Connexion avec un compte du domaine (ou un compte local du serveur) et son mot de passe ; les
/// fichiers restent chiffrés par Algosafe. Étiquette de version = date d'écriture et taille. Une création se fait en
/// « création seulement » (refusée si le fichier existe), un remplacement après vérification de la version, toujours par
/// renommage d'un fichier complet.
/// </summary>
public sealed class SmbStore : IRemoteStore, IDisposable
{
    private readonly SmbLocation _location;
    private readonly SMB2Client _client = new();
    private readonly ISMBFileStore _store;
    private readonly object _gate = new(); // SMBLibrary n'est pas prévu pour des appels simultanés

    public SmbStore(SmbLocation location, string domain, string user, string password)
    {
        _location = location;
        var address = IPAddress.TryParse(location.Server, out var ip) ? ip
            : Dns.GetHostAddresses(location.Server).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
              ?? throw new IOException(T($"Serveur « {location.Server} » introuvable.", $"Server \"{location.Server}\" not found."));
        if (!_client.Connect(address, SMBTransportType.DirectTCPTransport))
            throw new IOException(T($"Serveur « {location.Server} » injoignable (réseau interne ou VPN ?).", $"Server \"{location.Server}\" unreachable (internal network or VPN?)."));
        var status = _client.Login(domain, user, password);
        if (status != NTStatus.STATUS_SUCCESS)
        {
            _client.Disconnect();
            throw new UnauthorizedAccessException(T($"Connexion au partage refusée ({status}).", $"Share login refused ({status})."));
        }
        _store = _client.TreeConnect(location.Share, out status);
        if (status != NTStatus.STATUS_SUCCESS)
        {
            _client.Logoff();
            _client.Disconnect();
            throw new UnauthorizedAccessException(T($"Partage « {location.Share} » inaccessible ({status}).", $"Share \"{location.Share}\" not accessible ({status})."));
        }
    }

    public static string ETagOf(DateTime lastWrite, long length) => $"lw:{lastWrite.ToUniversalTime().Ticks}:{length}";

    /// <summary>Fichier en cours d'envoi (« .tmp » : ignoré par la synchronisation et par les agents).</summary>
    private const string PendingSuffix = ".envoi.tmp";

    private static void Check(NTStatus status, string path)
    {
        if (status == NTStatus.STATUS_SUCCESS) return;
        if (status is NTStatus.STATUS_ACCESS_DENIED) throw new UnauthorizedAccessException(T($"Accès refusé à « {path} ».", $"Access denied to \"{path}\"."));
        if (status is NTStatus.STATUS_OBJECT_NAME_COLLISION) throw new RemoteConflictException(path);
        if (status is NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND) throw new FileNotFoundException(path);
        throw new IOException(T($"SMB : {status} pour « {path} ».", $"SMB: {status} for \"{path}\"."));
    }

    private List<RemoteItem> ListLocked(string directory)
    {
        var full = _location.Full(directory);
        var status = _store.CreateFile(out var handle, out _, full, AccessMask.GENERIC_READ, FileAttributes.Directory,
            ShareAccess.Read | ShareAccess.Write, CreateDisposition.FILE_OPEN, CreateOptions.FILE_DIRECTORY_FILE, null);
        if (status is NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND) return [];
        Check(status, full);
        try
        {
            status = _store.QueryDirectory(out var entries, handle, "*", FileInformationClass.FileDirectoryInformation);
            if (status != NTStatus.STATUS_NO_MORE_FILES) Check(status, full);
            var items = new List<RemoteItem>();
            foreach (var e in entries.OfType<FileDirectoryInformation>())
            {
                if (e.FileName is "." or "..") continue;
                var rel = directory.Length == 0 ? e.FileName : directory + "/" + e.FileName;
                bool isDir = (e.FileAttributes & FileAttributes.Directory) != 0;
                items.Add(new RemoteItem(rel, isDir, isDir ? null : ETagOf(e.LastWriteTime, e.EndOfFile), e.EndOfFile,
                    new DateTimeOffset(e.LastWriteTime.ToUniversalTime(), TimeSpan.Zero)));
            }
            return items;
        }
        finally { _store.CloseFile(handle); }
    }

    public Task<IReadOnlyList<RemoteItem>> ListAsync(string directory, CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<RemoteItem>>(() => { lock (_gate) return ListLocked(directory); }, ct);

    private string? CurrentETag(string path)
    {
        var parent = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
        return ListLocked(parent).FirstOrDefault(i => !i.IsDirectory && i.Path == path)?.ETag;
    }

    public Task<string?> DownloadAsync(string path, Stream destination, CancellationToken ct = default) => Task.Run<string?>(() =>
    {
        lock (_gate)
        {
            var full = _location.Full(path);
            var status = _store.CreateFile(out var handle, out _, full, AccessMask.GENERIC_READ | AccessMask.SYNCHRONIZE, FileAttributes.Normal,
                ShareAccess.Read, CreateDisposition.FILE_OPEN, CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null);
            Check(status, full);
            try
            {
                long offset = 0;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    status = _store.ReadFile(out var data, handle, offset, (int)_client.MaxReadSize);
                    if (status == NTStatus.STATUS_END_OF_FILE || (status == NTStatus.STATUS_SUCCESS && data.Length == 0)) break;
                    Check(status, full);
                    destination.Write(data, 0, data.Length);
                    offset += data.Length;
                }
            }
            finally { _store.CloseFile(handle); }
            return CurrentETag(path);
        }
    }, ct);

    public Task<string?> UploadAsync(string path, Stream content, string? expectedETag, CancellationToken ct = default) => Task.Run<string?>(() =>
    {
        lock (_gate)
        {
            var full = _location.Full(path);
            if (expectedETag is null) { if (CurrentETag(path) is not null) throw new RemoteConflictException(path); }
            else if (expectedETag.Length > 0 && CurrentETag(path) != expectedETag) throw new RemoteConflictException(path);
            // Écrit à côté puis renommé : une connexion coupée pendant l'envoi (Wi-Fi, VPN) laissait sinon un fichier tronqué
            // à la place du bon, pour tout le monde. Même nom à chaque essai : un reste est repris, pas accumulé.
            var pending = full + PendingSuffix;
            var status = _store.CreateFile(out var handle, out _, pending, AccessMask.GENERIC_WRITE | AccessMask.DELETE | AccessMask.SYNCHRONIZE, FileAttributes.Normal,
                ShareAccess.None, CreateDisposition.FILE_OVERWRITE_IF, CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null);
            Check(status, full);
            long offset = 0;
            bool placed = false;
            try
            {
                var buffer = new byte[(int)_client.MaxWriteSize];
                int n;
                while ((n = content.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    var chunk = n == buffer.Length ? buffer : buffer[..n];
                    status = _store.WriteFile(out var written, handle, offset, chunk);
                    Check(status, full);
                    if (written != n) throw new IOException(T($"SMB : écriture incomplète de « {full} ».", $"SMB: incomplete write of \"{full}\"."));
                    offset += n;
                }
                // Création : le serveur refuse si le fichier est apparu entre-temps (STATUS_OBJECT_NAME_COLLISION → conflit).
                Check(_store.SetFileInformation(handle, new FileRenameInformationType2 { ReplaceIfExists = expectedETag is not null, FileName = full }), full);
                placed = true;
            }
            finally
            {
                if (!placed) _store.SetFileInformation(handle, new FileDispositionInformation { DeletePending = true });
                _store.CloseFile(handle);
            }
            // Autre taille : un autre appareil a déjà remplacé le fichier, sa version sera reçue au passage suivant.
            var etag = CurrentETag(path);
            return etag is not null && etag.EndsWith($":{offset}", StringComparison.Ordinal) ? etag : null;
        }
    }, ct);

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => Task.Run(() =>
    {
        lock (_gate)
        {
            var full = _location.Full(path);
            var status = _store.CreateFile(out var handle, out _, full, AccessMask.GENERIC_READ, FileAttributes.Directory,
                ShareAccess.Read | ShareAccess.Write, CreateDisposition.FILE_OPEN_IF, CreateOptions.FILE_DIRECTORY_FILE, null);
            Check(status, full);
            _store.CloseFile(handle);
        }
    }, ct);

    public Task DeleteAsync(string path, string? expectedETag, CancellationToken ct = default) => Task.Run(() =>
    {
        lock (_gate)
        {
            var full = _location.Full(path);
            bool directory = expectedETag is null;
            if (!directory && expectedETag!.Length > 0)
            {
                var current = CurrentETag(path);
                if (current is null) return;
                if (current != expectedETag) throw new RemoteConflictException(path);
            }
            var status = _store.CreateFile(out var handle, out _, full, AccessMask.GENERIC_WRITE | AccessMask.DELETE | AccessMask.SYNCHRONIZE,
                directory ? FileAttributes.Directory : FileAttributes.Normal, ShareAccess.None, CreateDisposition.FILE_OPEN,
                (directory ? CreateOptions.FILE_DIRECTORY_FILE : CreateOptions.FILE_NON_DIRECTORY_FILE) | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null);
            if (status is NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND) return;
            Check(status, full);
            try { Check(_store.SetFileInformation(handle, new FileDispositionInformation { DeletePending = true }), full); }
            finally { _store.CloseFile(handle); }
        }
    }, ct);

    public void Dispose()
    {
        lock (_gate)
        {
            try { _store.Disconnect(); _client.Logoff(); } catch (Exception) { }
            _client.Disconnect();
        }
    }
}
