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
internal sealed unsafe class CloudFilesView(string root, Func<bool> readOnly) : ILocalView
{
    private const uint FILE_ATTRIBUTE_READONLY = 0x1;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x80;

    public IReadOnlyList<LocalFile> Enumerate()
    {
        var result = new List<LocalFile>();
        foreach (var path in Directory.EnumerateFiles(root))
        {
            var fi = new FileInfo(path);
            var (id, onDisk) = PlaceholderInfo(path);
            // Fichier ordinaire : forcément présent. Espace réservé : présent si tout son contenu est sur le disque.
            bool hydrated = id is null || (fi.Length > 0 && onDisk >= fi.Length);
            bool inUse = hydrated && IsInUse(path);
            result.Add(new LocalFile(fi.Name, id, hydrated, fi.LastWriteTimeUtc, fi.Length, inUse));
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
        var isPlaceholder = PlaceholderInfo(path).Id is not null;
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
    private static (Guid? Id, long OnDisk) PlaceholderInfo(string path)
    {
        try
        {
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> buffer = stackalloc byte[sizeof(CF_PLACEHOLDER_STANDARD_INFO) + 64];
            var hr = PInvoke.CfGetPlaceholderInfo(h, CF_PLACEHOLDER_INFO_CLASS.CF_PLACEHOLDER_INFO_STANDARD, buffer, out _);
            if (hr.Failed) return (null, 0);
            fixed (byte* p = buffer)
            {
                var info = (CF_PLACEHOLDER_STANDARD_INFO*)p;
                if (info->FileIdentityLength != 16) return (null, 0);
                return (new Guid(new ReadOnlySpan<byte>(&info->FileIdentity, 16)), info->OnDiskDataSize);
            }
        }
        catch (IOException) { return (null, 0); }
        catch (UnauthorizedAccessException) { return (null, 0); }
    }

    private static bool IsInUse(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
