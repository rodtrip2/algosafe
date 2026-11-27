using Algosafe.Core.Sync;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Storage.CloudFilters;
using Windows.Win32.Storage.FileSystem;

namespace Algosafe.Agent.CloudFiles;

/// <summary>
/// Vue en clair d'un dossier Algosafe dans une racine Cloud Files. Les fichiers y sont des espaces réservés :
/// nom, taille et date visibles, contenu déchiffré seulement à l'ouverture.
/// </summary>
internal sealed unsafe class CloudFilesView(string root, Func<bool> readOnly, Action<string>? log = null) : ILocalView
{
    private static readonly int ErrorNotACloudFile = unchecked((int)0x80070178);

    private const uint FILE_ATTRIBUTE_READONLY = 0x1;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x80;

    public IReadOnlyList<LocalFile> Enumerate()
    {
        var result = new List<LocalFile>();
        foreach (var path in Directory.EnumerateFiles(root))
        {
            try
            {
                var fi = new FileInfo(path);
                var (kind, id, onDisk) = PlaceholderInfo(path);
                if (kind == Kind.Gone) continue;
                if (kind == Kind.Unknown)
                {
                    // Impossible de savoir si c'est un espace réservé (fichier verrouillé par l'antivirus, l'indexation…) :
                    // surtout ne pas le lire, ce qui le ferait télécharger. On le traite comme ouvert : repris au passage suivant.
                    result.Add(new LocalFile(fi.Name, null, true, fi.LastWriteTimeUtc, fi.Length, InUse: true));
                    continue;
                }
                // Fichier ordinaire : forcément présent. Espace réservé : présent si tout son contenu est sur le disque.
                bool hydrated = kind == Kind.Plain || (fi.Length > 0 && onDisk >= fi.Length);
                bool inUse = hydrated && IsInUse(path);
                result.Add(new LocalFile(fi.Name, id, hydrated, fi.LastWriteTimeUtc, fi.Length, inUse));
            }
            catch (FileNotFoundException) { } // supprimé pendant l'énumération
        }
        return result;
    }

    public void CreatePlaceholder(RemoteEntry entry)
    {
        var identity = entry.FileId.ToByteArray();
        long time = entry.Modified.UtcDateTime.ToFileTimeUtc();
        fixed (char* name = entry.Name)
        fixed (byte* id = identity)
        {
            var info = new CF_PLACEHOLDER_CREATE_INFO
            {
                RelativeFileName = name,
                FsMetadata = new CF_FS_METADATA
                {
                    FileSize = entry.Length,
                    BasicInfo = new FILE_BASIC_INFO
                    {
                        CreationTime = time, LastWriteTime = time, ChangeTime = time, LastAccessTime = time,
                        FileAttributes = readOnly() ? FILE_ATTRIBUTE_READONLY : FILE_ATTRIBUTE_NORMAL,
                    },
                },
                FileIdentity = id,
                FileIdentityLength = (uint)identity.Length,
                Flags = CF_PLACEHOLDER_CREATE_FLAGS.CF_PLACEHOLDER_CREATE_FLAG_MARK_IN_SYNC
                        | CF_PLACEHOLDER_CREATE_FLAGS.CF_PLACEHOLDER_CREATE_FLAG_SUPERSEDE,
            };
            SyncRoot.Check(PInvoke.CfCreatePlaceholders(root, new ReadOnlySpan<CF_PLACEHOLDER_CREATE_INFO>(&info, 1),
                CF_CREATE_FLAGS.CF_CREATE_FLAG_NONE), $"CfCreatePlaceholders({entry.Name})");
            SyncRoot.Check(info.Result, $"création de l'espace réservé {entry.Name}");
        }
    }

    public void ReplacePlaceholder(string localName, RemoteEntry entry)
    {
        // Le plus sûr : supprimer la copie locale (déjà envoyée en copie de conflit si besoin) et recréer.
        Remove(localName);
        CreatePlaceholder(entry);
    }

    public void Remove(string name)
    {
        var path = Path.Combine(root, name);
        if (!File.Exists(path)) return;
        File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        File.Delete(path);
    }

    public void Dehydrate(string name)
    {
        using var h = File.OpenHandle(Path.Combine(root, name), FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        SyncRoot.Check(PInvoke.CfDehydratePlaceholder(h, 0, -1, CF_DEHYDRATE_FLAGS.CF_DEHYDRATE_FLAG_NONE), $"CfDehydratePlaceholder({name})");
    }

    public Stream OpenRead(string name) =>
        new FileStream(Path.Combine(root, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public void MarkInSync(string name, RemoteEntry entry)
    {
        var path = Path.Combine(root, name);
        var identity = entry.FileId.ToByteArray();
        var isPlaceholder = PlaceholderInfo(path).Kind == Kind.Placeholder;
        using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        if (!isPlaceholder)
            SyncRoot.Check(PInvoke.CfConvertToPlaceholder(h, identity, CF_CONVERT_FLAGS.CF_CONVERT_FLAG_MARK_IN_SYNC), $"CfConvertToPlaceholder({name})");
        else
            SyncRoot.Check(PInvoke.CfUpdatePlaceholder(h, null, identity, default, CF_UPDATE_FLAGS.CF_UPDATE_FLAG_MARK_IN_SYNC), $"CfUpdatePlaceholder({name})");
    }

    /// <summary>
    /// Identifiant Algosafe porté par l'espace réservé (null pour un fichier ordinaire) et taille du contenu
    /// présent sur le disque. On interroge Cloud Files directement plutôt que les attributs, que Windows
    /// peut masquer selon le mode de compatibilité du processus.
    /// </summary>
    private enum Kind { Plain, Placeholder, Unknown, Gone }

    private (Kind Kind, Guid? Id, long OnDisk) PlaceholderInfo(string path)
    {
        try
        {
            using var h = OpenNoRecall(path, FILE_READ_ATTRIBUTES, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> buffer = stackalloc byte[sizeof(CF_PLACEHOLDER_STANDARD_INFO) + 64];
            var hr = PInvoke.CfGetPlaceholderInfo(h, CF_PLACEHOLDER_INFO_CLASS.CF_PLACEHOLDER_INFO_STANDARD, buffer, out _);
            if (hr.Value == ErrorNotACloudFile) return (Kind.Plain, null, 0);
            if (hr.Failed)
            {
                log?.Invoke($"État de {Path.GetFileName(path)} illisible ({hr}) : repris au passage suivant.");
                return (Kind.Unknown, null, 0);
            }
            fixed (byte* p = buffer)
            {
                var info = (CF_PLACEHOLDER_STANDARD_INFO*)p;
                if (info->FileIdentityLength != 16) return (Kind.Plain, null, 0); // espace réservé d'un autre fournisseur
                return (Kind.Placeholder, new Guid(new ReadOnlySpan<byte>(&info->FileIdentity, 16)), info->OnDiskDataSize);
            }
        }
        catch (FileNotFoundException) { return (Kind.Gone, null, 0); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"État de {Path.GetFileName(path)} illisible ({ex.Message}) : repris au passage suivant.");
            return (Kind.Unknown, null, 0);
        }
    }

    /// <summary>Ouvert par une application ? (ouverture exclusive qui ne déclenche jamais le téléchargement)</summary>
    private static bool IsInUse(string path)
    {
        try
        {
            using var _ = OpenNoRecall(path, FILE_READ_DATA, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private const uint FILE_READ_DATA = 0x0001;
    private const uint FILE_READ_ATTRIBUTES = 0x0080;
    private const uint OPEN_EXISTING = 3;
    /// <summary>FILE_FLAG_OPEN_NO_RECALL : l'ouverture ne fait pas venir le contenu d'un espace réservé.</summary>
    private const uint FILE_FLAG_OPEN_NO_RECALL = 0x00100000;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

    /// <summary>
    /// Ouvre un fichier sans jamais déclencher son téléchargement : l'agent ne doit pas déchiffrer un fichier
    /// en inspectant le dossier (la copie en clair resterait sur le disque sans que personne l'ait ouvert).
    /// </summary>
    private static SafeFileHandle OpenNoRecall(string path, uint access, FileShare share)
    {
        var h = CreateFileW(path, access, (uint)share, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OPEN_NO_RECALL | FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (h.IsInvalid)
        {
            int err = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            h.Dispose();
            throw err switch
            {
                2 or 3 => new FileNotFoundException("Fichier introuvable.", path),
                5 => new UnauthorizedAccessException("Accès refusé : " + path),
                _ => new IOException($"Ouverture de {Path.GetFileName(path)} impossible (erreur {err}).", unchecked((int)0x80070000 | err)),
            };
        }
        return h;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
}
