using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.CloudFilters;

namespace Algosafe.Agent.CloudFiles;

/// <summary>
/// Racine de synchronisation Cloud Files (comme OneDrive) : un dossier local dont les fichiers sont des
/// espaces réservés. Windows nous rappelle (FETCH_DATA) quand une application lit un fichier non présent :
/// on le déchiffre alors depuis le partage. Fonctionne en session ordinaire, sans droits d'administrateur.
/// </summary>
internal sealed unsafe class SyncRoot : IDisposable
{
    /// <summary>Identifiant fixe du fournisseur Algosafe.</summary>
    public static readonly Guid ProviderId = new("6b0f3f2e-6c1d-4f7a-9a51-a1905afe0001");
    private const int ChunkSize = 1 << 20; // 1 Mio, multiple de 4 Ko comme l'exige TRANSFER_DATA

    private readonly Func<Guid, Stream, bool, long> _hydrate;
    private readonly Action<string> _log;
    private readonly Action _onClose;
    // Les délégués doivent rester vivants tant que la racine est connectée.
    private readonly CF_CALLBACK _fetchData;
    private readonly CF_CALLBACK _cancelFetch;
    private readonly CF_CALLBACK _closeCompletion;
    private CF_CONNECTION_KEY _key;
    private bool _connected;

    public string Path { get; }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> SelfFetchAllowed = new();

    /// <summary>Autorise (ou non) l'agent à demander lui-même le contenu d'un fichier : mise hors ligne voulue.</summary>
    internal static void AllowSelfFetch(Guid fileId, bool allow)
    {
        if (allow) SelfFetchAllowed.AddOrUpdate(fileId, 1, (_, n) => n + 1);
        else if (SelfFetchAllowed.AddOrUpdate(fileId, 0, (_, n) => n - 1) <= 0) SelfFetchAllowed.TryRemove(fileId, out _);
    }

    /// <summary>Essais seulement : le processus d'essai est à la fois le fournisseur et l'application qui lit.</summary>
    internal static bool AllowOwnProcessReads { get; set; }

    /// <param name="hydrate">Écrit le contenu en clair du fichier dans le flux et renvoie sa taille.</param>
    public SyncRoot(string path, Func<Guid, Stream, bool, long> hydrate, Action onClose, Action<string> log)
    {
        Path = System.IO.Path.GetFullPath(path);
        _hydrate = hydrate;
        _onClose = onClose;
        _log = log;
        _fetchData = OnFetchData;
        _cancelFetch = (_, _) => { };
        _closeCompletion = (_, _) => { try { _onClose(); } catch { } };
    }

    /// <summary>Nom masqué pour le journal, d'après le chemin dans le dossier (même étiquette que le moteur).</summary>
    private string LogName(string normalizedPath)
    {
        var root = Path.Length > 2 && Path[1] == ':' ? Path[2..] : Path; // NormalizedPath : sans la lettre du disque
        var rel = normalizedPath.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)
            ? normalizedPath[(root.TrimEnd('\\').Length + 1)..].Replace('\\', '/') : System.IO.Path.GetFileName(normalizedPath);
        return FolderAgent.Names.Of(rel);
    }

    /// <summary>
    /// Déclare le dossier comme racine de synchronisation (ou met à jour la déclaration) : auprès de l'Explorateur si
    /// possible (états sur les icônes, voir <see cref="ShellSyncRoot"/>), sinon auprès de Cloud Files seul.
    /// </summary>
    public void Register(Guid folderId, string displayVersion, string? displayName = null, string? icon = null)
    {
        Directory.CreateDirectory(Path);
        if (displayName is not null && ShellSyncRoot.Register(Path, folderId, displayName, displayVersion,
                icon ?? (Environment.ProcessPath is { } exe ? $"{exe},0" : ""), _log)) return;
        var identity = folderId.ToByteArray();
        fixed (char* name = "Algosafe")
        fixed (char* version = displayVersion)
        fixed (byte* id = identity)
        {
            var registration = new CF_SYNC_REGISTRATION
            {
                StructSize = (uint)sizeof(CF_SYNC_REGISTRATION),
                ProviderName = name,
                ProviderVersion = version,
                SyncRootIdentity = id,
                SyncRootIdentityLength = (uint)identity.Length,
                ProviderId = ProviderId,
            };
            var policies = new CF_SYNC_POLICIES
            {
                StructSize = (uint)sizeof(CF_SYNC_POLICIES),
                Hydration = new CF_HYDRATION_POLICY { Primary = CF_HYDRATION_POLICY_PRIMARY.CF_HYDRATION_POLICY_FULL },
                Population = new CF_POPULATION_POLICY { Primary = CF_POPULATION_POLICY_PRIMARY.CF_POPULATION_POLICY_ALWAYS_FULL },
                InSync = CF_INSYNC_POLICY.CF_INSYNC_POLICY_TRACK_ALL,
                HardLink = CF_HARDLINK_POLICY.CF_HARDLINK_POLICY_NONE,
                PlaceholderManagement = CF_PLACEHOLDER_MANAGEMENT_POLICY.CF_PLACEHOLDER_MANAGEMENT_POLICY_DEFAULT,
            };
            Check(PInvoke.CfRegisterSyncRoot(Path, registration, policies, CF_REGISTER_FLAGS.CF_REGISTER_FLAG_UPDATE), "CfRegisterSyncRoot");
        }
    }

    public void Connect()
    {
        CF_CALLBACK_REGISTRATION[] table =
        [
            new() { Type = CF_CALLBACK_TYPE.CF_CALLBACK_TYPE_FETCH_DATA, Callback = _fetchData },
            new() { Type = CF_CALLBACK_TYPE.CF_CALLBACK_TYPE_CANCEL_FETCH_DATA, Callback = _cancelFetch },
            new() { Type = CF_CALLBACK_TYPE.CF_CALLBACK_TYPE_NOTIFY_FILE_CLOSE_COMPLETION, Callback = _closeCompletion },
            new() { Type = CF_CALLBACK_TYPE.CF_CALLBACK_TYPE_NONE },
        ];
        Check(PInvoke.CfConnectSyncRoot(Path, table, null, CF_CONNECT_FLAGS.CF_CONNECT_FLAG_REQUIRE_FULL_FILE_PATH | CF_CONNECT_FLAGS.CF_CONNECT_FLAG_REQUIRE_PROCESS_INFO, out _key), "CfConnectSyncRoot");
        _connected = true;
    }

    public static void Unregister(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        // Déclaration à l'Explorateur d'abord : elle retire aussi celle de Cloud Files.
        bool shell = ShellSyncRoot.Unregister(full);
        try { Check(PInvoke.CfUnregisterSyncRoot(full), "CfUnregisterSyncRoot"); }
        catch (IOException) when (shell) { }
    }

    /// <summary>Rappel de Windows : une application lit un fichier dont le contenu n'est pas sur le disque.</summary>
    private void OnFetchData(CF_CALLBACK_INFO* info, CF_CALLBACK_PARAMETERS* parameters)
    {
        var connectionKey = info->ConnectionKey;
        var transferKey = info->TransferKey;
        var requestKey = info->RequestKey;
        string path = info->NormalizedPath.ToString();
        // Programme qui a demandé le contenu (Word, Explorateur, antivirus…) : utile pour savoir pourquoi un fichier est déchiffré.
        string by = "";
        bool self = false;
        try
        {
            if (info->ProcessInfo != null)
            {
                self = info->ProcessInfo->ProcessId == (uint)Environment.ProcessId;
                if (info->ProcessInfo->ImagePath.Value != null)
                    by = $" (par {System.IO.Path.GetFileName(info->ProcessInfo->ImagePath.ToString())}, PID {info->ProcessInfo->ProcessId})";
            }
        }
        catch { }
        try
        {
            // L'agent ne lit que des fichiers déjà présents : s'il demande lui-même un contenu, c'est une erreur de
            // sa part, et déchiffrer laisserait une copie en clair que personne n'a ouverte. On refuse.
            if (self && !AllowOwnProcessReads && !(info->FileIdentityLength == 16
                    && SelfFetchAllowed.ContainsKey(new Guid(new ReadOnlySpan<byte>(info->FileIdentity, 16))))) throw new InvalidOperationException("lecture par l'agent lui-même refusée");
            if (info->FileIdentityLength != 16) throw new InvalidDataException("Identité de fichier inattendue.");
            var fileId = new Guid(new ReadOnlySpan<byte>(info->FileIdentity, 16));
            // Le contenu part vers Windows au fil du déchiffrement, par blocs de 1 Mio (alignés sur 4 Ko) :
            // un gros fichier n'est jamais tenu entier en mémoire. La signature est vérifiée avant le premier octet.
            using (var transfer = new TransferStream(connectionKey, transferKey, requestKey))
            {
                _hydrate(fileId, transfer, self); // self : lecture par l'agent, pas une ouverture par l'utilisateur
                transfer.Complete();
            }
            _log(self ? $"Téléchargé pour le hors ligne : {LogName(path)}" : $"Ouvert : {LogName(path)}{by}");
        }
        catch (Exception ex)
        {
            // Une exception ne doit jamais remonter d'un rappel de Windows : elle arrêterait l'agent.
            try
            {
                if (ex is IOException { HResult: ErrorRequestCanceled })
                {
                    _log($"Ouverture de {LogName(path)} abandonnée par l'application.");
                    return;
                }
                _log($"Échec d'ouverture de {LogName(path)} : {ex.Message}");
                // STATUS_CLOUD_FILE_UNSUCCESSFUL : l'application reçoit une erreur au lieu d'un contenu non vérifié.
                Transfer(connectionKey, transferKey, requestKey, null,
                    parameters->FetchData.RequiredFileOffset, parameters->FetchData.RequiredLength, new NTSTATUS(unchecked((int)0xC000CF0B)));
            }
            catch (Exception inner) { try { _log("Réponse d'échec impossible : " + inner.Message); } catch { } }
        }
    }

    /// <summary>Envoie à Windows ce qui est écrit, par blocs de <see cref="ChunkSize"/> ; le dernier bloc part à <see cref="Complete"/>.</summary>
    private sealed class TransferStream(CF_CONNECTION_KEY key, long transferKey, long requestKey) : Stream
    {
        private readonly byte[] _buffer = new byte[ChunkSize];
        private int _filled;
        private long _offset;
        private bool _sentAny;

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> data)
        {
            while (data.Length > 0)
            {
                int n = Math.Min(data.Length, ChunkSize - _filled);
                data[..n].CopyTo(_buffer.AsSpan(_filled));
                _filled += n;
                data = data[n..];
                if (_filled == ChunkSize) Send();
            }
        }

        /// <summary>Dernier bloc (éventuellement vide si le fichier l'est).</summary>
        public void Complete() { if (_filled > 0 || !_sentAny) Send(); }

        private void Send()
        {
            fixed (byte* p = _buffer)
                Transfer(key, transferKey, requestKey, p, _offset, _filled, new NTSTATUS(0));
            _offset += _filled;
            _filled = 0;
            _sentAny = true;
        }

        public override void Flush() { }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>ERROR_CLOUD_FILE_REQUEST_CANCELED : l'application a renoncé à la lecture (ou Windows, après 60 s).</summary>
    private const int ErrorRequestCanceled = unchecked((int)0x8007018E);

    private static void Transfer(CF_CONNECTION_KEY key, long transferKey, long requestKey, byte* buffer, long offset, long length, NTSTATUS status)
    {
        var opInfo = new CF_OPERATION_INFO
        {
            StructSize = (uint)sizeof(CF_OPERATION_INFO),
            Type = CF_OPERATION_TYPE.CF_OPERATION_TYPE_TRANSFER_DATA,
            ConnectionKey = key,
            TransferKey = transferKey,
            RequestKey = requestKey,
        };
        var opParams = new CF_OPERATION_PARAMETERS
        {
            ParamSize = (uint)(Marshal.OffsetOf<CF_OPERATION_PARAMETERS>(nameof(CF_OPERATION_PARAMETERS.Anonymous))
                               + sizeof(CF_OPERATION_PARAMETERS._Anonymous_e__Union._TransferData_e__Struct)),
        };
        opParams.TransferData.CompletionStatus = status;
        opParams.TransferData.Buffer = buffer;
        opParams.TransferData.Offset = offset;
        opParams.TransferData.Length = length;
        Check(PInvoke.CfExecute(opInfo, ref opParams), "CfExecute(TRANSFER_DATA)");
    }

    internal static void Check(HRESULT hr, string what)
    {
        if (hr.Failed) throw new IOException($"{what} : {hr}", hr.Value);
    }

    public void Dispose()
    {
        if (_connected) { PInvoke.CfDisconnectSyncRoot(_key); _connected = false; }
    }
}
