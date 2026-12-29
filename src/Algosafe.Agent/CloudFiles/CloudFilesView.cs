using Algosafe.Core.Files;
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

    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
    /// <summary>Case « Autoriser l'indexation du contenu » décochée : Windows Search garde le nom, pas les mots du fichier.</summary>
    private const uint FILE_ATTRIBUTE_NOT_CONTENT_INDEXED = 0x2000;

    /// <summary>
    /// Mode parano : la recherche de Windows ne doit pas garder dans son index (Windows.edb, en clair) les mots d'un fichier
    /// déchiffré quelques minutes. Les noms restent cherchables.
    /// </summary>
    public Func<bool> NoContentIndex { get; init; } = () => false;
    /// <summary>« Toujours conserver sur cet appareil » (Explorateur, attrib +P).</summary>
    private const FileAttributes Pinned = (FileAttributes)0x00080000;
    private static readonly EnumerationOptions Listing = new() { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false };

    /// <summary>Chemin Windows d'un chemin relatif « a/b.txt ».</summary>
    private string Full(string rel) => rel.Length == 0 ? root : Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Sous-dossiers, parents d'abord (parcours manuel : les dossiers de la racine sont des points d'analyse).</summary>
    /// <param name="unreadable">Reçoit les sous-dossiers dont le contenu n'a pas pu être lu.</param>
    private IEnumerable<string> AllDirectories(HashSet<string>? unreadable = null)
    {
        var queue = new Queue<string>([""]);
        while (queue.Count > 0)
        {
            var rel = queue.Dequeue();
            if (rel.Length > 0) yield return rel;
            IEnumerable<string> subs;
            try { subs = Directory.EnumerateDirectories(Full(rel), "*", Listing).ToList(); }
            catch (DirectoryNotFoundException) when (rel.Length > 0) { continue; } // supprimé pendant le parcours
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unreadable?.Add(rel); continue; }
            foreach (var sub in subs) queue.Enqueue(FolderPaths.Combine(rel, Path.GetFileName(sub)));
        }
    }

    private HashSet<string> _unreadableDirectories = [], _unreadableFiles = [];

    public IReadOnlyCollection<string> Unreadable => [.. _unreadableDirectories, .. _unreadableFiles];

    public IReadOnlyList<LocalDirectory> EnumerateDirectories()
    {
        var result = new List<LocalDirectory>();
        var unreadable = new HashSet<string>(FolderPaths.Comparer);
        foreach (var rel in AllDirectories(unreadable))
        {
            var (kind, id, _) = PlaceholderInfo(Full(rel));
            if (kind == Kind.Gone) continue;
            if (kind == Kind.Unknown) unreadable.Add(rel); // surtout pas un dossier supprimé puis recréé
            result.Add(new LocalDirectory(rel, kind == Kind.Placeholder ? id : null));
        }
        _unreadableDirectories = unreadable;
        return result;
    }

    public IReadOnlyList<LocalFile> Enumerate()
    {
        var result = new List<LocalFile>();
        var unreadable = new HashSet<string>(FolderPaths.Comparer);
        foreach (var dir in AllDirectories(unreadable).Prepend(""))
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(Full(dir), "*", Listing).ToList(); }
            catch (DirectoryNotFoundException) when (dir.Length > 0) { continue; } // supprimé pendant le parcours
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unreadable.Add(dir); continue; }
            foreach (var path in files)
                if (Describe(path, dir) is { } file) result.Add(file);
        }
        _unreadableFiles = unreadable;
        return result;
    }

    public LocalFile? Refresh(string name)
    {
        var path = Full(name);
        return File.Exists(path) ? Describe(path, FolderPaths.Parent(name)) : null;
    }

    /// <summary>État d'un fichier du sous-dossier <paramref name="dir"/>, sans faire venir son contenu (null s'il a disparu).</summary>
    private LocalFile? Describe(string path, string dir)
    {
        try
        {
            var fi = new FileInfo(path);
            var rel = FolderPaths.Combine(dir, fi.Name);
            var (kind, id, onDisk) = PlaceholderInfo(path);
            if (kind == Kind.Gone) return null;
            // Impossible de savoir si c'est un espace réservé (fichier verrouillé par l'antivirus, l'indexation…) :
            // surtout ne pas le lire, ce qui le ferait télécharger. On le traite comme ouvert : repris au passage suivant.
            if (kind == Kind.Unknown) return new LocalFile(rel, null, true, fi.LastWriteTimeUtc, fi.Length, InUse: true);
            // Fichier ordinaire : forcément présent. Espace réservé : présent si tout son contenu est sur le disque.
            bool hydrated = kind == Kind.Plain || (fi.Length > 0 && onDisk >= fi.Length);
            bool inUse = hydrated && IsInUse(path);
            return new LocalFile(rel, id, hydrated, fi.LastWriteTimeUtc, fi.Length, inUse, (fi.Attributes & Pinned) != 0, FileMarking.From(fi.Attributes));
        }
        catch (FileNotFoundException) { return null; } // supprimé entre-temps
    }

    public void CreatePlaceholder(RemoteEntry entry) =>
        CreatePlaceholderCore(FolderPaths.Parent(entry.Name), entry.Leaf, entry.FileId, entry.Length, entry.Modified,
            AttributesFor(entry),
            CF_PLACEHOLDER_CREATE_FLAGS.CF_PLACEHOLDER_CREATE_FLAG_MARK_IN_SYNC | CF_PLACEHOLDER_CREATE_FLAGS.CF_PLACEHOLDER_CREATE_FLAG_SUPERSEDE);

    /// <summary>Attributs notés avec le fichier ; pour un lecteur, toujours « lecture seule » en plus.</summary>
    private uint AttributesFor(RemoteEntry entry)
    {
        var marks = (uint)(entry.Marks ?? FileMarks.None) | (readOnly() ? FILE_ATTRIBUTE_READONLY : 0);
        return marks == 0 ? FILE_ATTRIBUTE_NORMAL : marks;
    }

    public void CreateDirectory(RemoteDirectory dir)
    {
        if (Directory.Exists(Full(dir.Path))) { MarkDirectoryInSync(dir.Path, dir); return; }
        // Dossier « entièrement peuplé » : Windows ne nous demandera jamais son contenu, l'agent le crée lui-même.
        CreatePlaceholderCore(FolderPaths.Parent(dir.Path), dir.Leaf, dir.DirId, 0, DateTimeOffset.UtcNow, FILE_ATTRIBUTE_DIRECTORY,
            CF_PLACEHOLDER_CREATE_FLAGS.CF_PLACEHOLDER_CREATE_FLAG_MARK_IN_SYNC | CF_PLACEHOLDER_CREATE_FLAGS.CF_PLACEHOLDER_CREATE_FLAG_DISABLE_ON_DEMAND_POPULATION);
    }

    private void CreatePlaceholderCore(string parent, string leaf, Guid id, long size, DateTimeOffset modified, uint attributes, CF_PLACEHOLDER_CREATE_FLAGS flags)
    {
        var identity = id.ToByteArray();
        long time = modified.UtcDateTime.ToFileTimeUtc();
        fixed (char* name = leaf)
        fixed (byte* idp = identity)
        {
            var info = new CF_PLACEHOLDER_CREATE_INFO
            {
                RelativeFileName = name,
                FsMetadata = new CF_FS_METADATA
                {
                    FileSize = size,
                    BasicInfo = new FILE_BASIC_INFO
                    {
                        CreationTime = time, LastWriteTime = time, ChangeTime = time, LastAccessTime = time,
                        FileAttributes = NoContentIndex() ? attributes | FILE_ATTRIBUTE_NOT_CONTENT_INDEXED : attributes,
                    },
                },
                FileIdentity = idp,
                FileIdentityLength = (uint)identity.Length,
                Flags = flags,
            };
            var label = FolderPaths.Combine(parent, leaf);
            SyncRoot.Check(PInvoke.CfCreatePlaceholders(Full(parent), new ReadOnlySpan<CF_PLACEHOLDER_CREATE_INFO>(&info, 1),
                CF_CREATE_FLAGS.CF_CREATE_FLAG_NONE), $"CfCreatePlaceholders({label})");
            SyncRoot.Check(info.Result, $"création de l'espace réservé {label}");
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
        var path = Full(name);
        if (!File.Exists(path)) return;
        File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        File.Delete(path);
    }

    public void Move(string from, string to) => File.Move(Full(from), Full(to));

    public void CopyToPlain(string name, string copyName)
    {
        // Copie octet par octet (pas File.Copy) : la copie est un fichier ordinaire, sans l'identité de l'espace réservé.
        var dest = Full(copyName);
        using (var src = OpenRead(name))
        using (var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            src.CopyTo(dst);
        File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(Full(name)));
    }

    public void MoveDirectory(string from, string to) => Directory.Move(Full(from), Full(to));

    public void RemoveDirectory(string path)
    {
        var full = Full(path);
        if (!Directory.Exists(full)) return;
        foreach (var f in Directory.EnumerateFiles(full, "*", new EnumerationOptions { AttributesToSkip = 0, RecurseSubdirectories = true }))
            File.SetAttributes(f, File.GetAttributes(f) & ~FileAttributes.ReadOnly);
        Directory.Delete(full, recursive: true);
    }

    public void Dehydrate(string name)
    {
        using var h = OpenToChange(Full(name));
        SyncRoot.Check(PInvoke.CfDehydratePlaceholder(h, 0, -1, CF_DEHYDRATE_FLAGS.CF_DEHYDRATE_FLAG_NONE), $"CfDehydratePlaceholder({name})");
    }

    /// <summary>Fait venir le contenu (dossier disponible hors ligne) : seule lecture que l'agent s'autorise lui-même.</summary>
    public void Hydrate(string name)
    {
        var path = Full(name);
        var (kind, id, _) = PlaceholderInfo(path);
        if (kind != Kind.Placeholder || id is null) return;
        SyncRoot.AllowSelfFetch(id.Value, true);
        try
        {
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            SyncRoot.Check(PInvoke.CfHydratePlaceholder(h, 0, -1, CF_HYDRATE_FLAGS.CF_HYDRATE_FLAG_NONE), $"CfHydratePlaceholder({name})");
        }
        finally { SyncRoot.AllowSelfFetch(id.Value, false); }
    }

    public Stream OpenRead(string name) =>
        new FileStream(Full(name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public void MarkInSync(string name, RemoteEntry entry) => MarkInSyncCore(Full(name), entry.FileId, name, directory: false);

    public void SetMarks(string name, RemoteEntry entry, FileMarks marks)
    {
        var path = Full(name);
        File.SetAttributes(path, FileMarking.With(File.GetAttributes(path), marks)); // ne fait pas venir le contenu
        MarkInSyncCore(path, entry.FileId, name, directory: false); // changer un attribut le marquerait sinon « à envoyer »
    }

    public void MarkDirectoryInSync(string path, RemoteDirectory dir) => MarkInSyncCore(Full(path), dir.DirId, path, directory: true);

    private void MarkInSyncCore(string full, Guid id, string label, bool directory)
    {
        // Un fichier créé par l'utilisateur dans un dossier parano devient espace réservé ici : même réglage d'indexation.
        if (NoContentIndex()) SetContentIndexed(full, false);
        var identity = id.ToByteArray();
        var isPlaceholder = PlaceholderInfo(full).Kind == Kind.Placeholder;
        using var h = OpenToChange(full);
        if (!isPlaceholder)
            SyncRoot.Check(PInvoke.CfConvertToPlaceholder(h, identity, CF_CONVERT_FLAGS.CF_CONVERT_FLAG_MARK_IN_SYNC), $"CfConvertToPlaceholder({label})");
        else
            SyncRoot.Check(PInvoke.CfUpdatePlaceholder(h, null, identity, default,
                CF_UPDATE_FLAGS.CF_UPDATE_FLAG_MARK_IN_SYNC | (directory ? CF_UPDATE_FLAGS.CF_UPDATE_FLAG_DISABLE_ON_DEMAND_POPULATION : 0)),
                $"CfUpdatePlaceholder({label})");
    }

    /// <summary>
    /// Dossier disponible hors ligne : tout est marqué « Toujours conserver sur cet appareil », ce que l'Explorateur montre
    /// par une coche verte pleine sur l'icône (le dossier lui-même compris). Seuls les éléments pas encore marqués sont
    /// touchés (nouveaux fichiers, « Libérer de l'espace » demandé à la main). Renvoie le nombre d'éléments marqués.
    /// </summary>
    public int PinAll()
    {
        int changed = 0;
        foreach (var dir in AllDirectories().Prepend(""))
        {
            var full = Full(dir);
            if (Pin(full)) changed++;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(full, "*", Listing).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in files) if (Pin(f)) changed++;
        }
        return changed;

        bool Pin(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & Pinned) != 0) return false; // ne fait pas venir le contenu
                if (path != root && PlaceholderInfo(path).Kind != Kind.Placeholder) return false; // pas encore envoyé : marqué au passage suivant
                SetPinState(path, CF_PIN_STATE.CF_PIN_STATE_PINNED, CF_SET_PIN_FLAGS.CF_SET_PIN_FLAG_NONE);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"« Toujours conserver » non appliqué à {FolderAgent.Names.Of(Path.GetRelativePath(root, path).Replace('\\', '/'))} ({ex.Message}) : repris au passage suivant.");
                return false;
            }
        }
    }

    /// <summary>Le dossier lui-même est-il marqué « Toujours conserver sur cet appareil » ?</summary>
    public bool RootPinned
    {
        get
        {
            try { return (File.GetAttributes(root) & Pinned) != 0; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>
    /// Plus disponible hors ligne : on retire « Toujours conserver » du dossier et de tout son contenu. Les copies en clair
    /// sont ensuite effacées comme ailleurs (après le délai), et l'icône passe de la coche verte au nuage.
    /// </summary>
    public void UnpinAll() => SetPinState(root, CF_PIN_STATE.CF_PIN_STATE_UNSPECIFIED, CF_SET_PIN_FLAGS.CF_SET_PIN_FLAG_RECURSE);

    private static void SetPinState(string path, CF_PIN_STATE state, CF_SET_PIN_FLAGS flags)
    {
        using var h = OpenNoRecall(path, FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES, FileShare.ReadWrite | FileShare.Delete);
        SyncRoot.Check(PInvoke.CfSetPinState(h, state, flags), $"CfSetPinState({Path.GetFileName(path)})");
    }

    /// <summary>
    /// Applique le réglage d'indexation du contenu (<see cref="NoContentIndex"/>) au dossier, à ses sous-dossiers et à ses
    /// fichiers, sans rien télécharger. Un élément « à jour » le reste : changer un attribut le marquerait sinon à envoyer.
    /// Renvoie le nombre d'éléments changés.
    /// </summary>
    public int ApplyContentIndexing()
    {
        bool indexed = !NoContentIndex();
        int changed = 0;
        foreach (var dir in AllDirectories().Prepend(""))
        {
            var full = Full(dir);
            if (Update(full)) changed++;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(full, "*", Listing).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in files) if (Update(f)) changed++;
        }
        return changed;

        bool Update(string path)
        {
            try
            {
                var attrs = File.GetAttributes(path);
                if (((attrs & FileAttributes.NotContentIndexed) == 0) == indexed) return false;
                var (kind, id, inSync) = SyncInfo(path);
                if (kind == Kind.Unknown || kind == Kind.Gone) return false;
                SetContentIndexed(path, indexed);
                if (kind == Kind.Placeholder && inSync && id is { } fileId && path != root)
                    MarkInSyncCore(path, fileId, Path.GetFileName(path), (attrs & FileAttributes.Directory) != 0);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"Indexation de {FolderAgent.Names.Of(Path.GetRelativePath(root, path).Replace('\\', '/'))} non réglée ({ex.Message}) : reprise au démarrage suivant.");
                return false;
            }
        }
    }

    private static void SetContentIndexed(string path, bool indexed)
    {
        // GetAttributes/SetAttributes ne font pas venir le contenu d'un espace réservé.
        var attrs = File.GetAttributes(path);
        var wanted = indexed ? attrs & ~FileAttributes.NotContentIndexed : attrs | FileAttributes.NotContentIndexed;
        if (wanted != attrs) File.SetAttributes(path, wanted);
    }

    /// <summary>Nature de l'élément, identifiant et état « à jour » de l'espace réservé.</summary>
    private (Kind Kind, Guid? Id, bool InSync) SyncInfo(string path)
    {
        try
        {
            using var h = OpenNoRecall(path, FILE_READ_ATTRIBUTES, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> buffer = stackalloc byte[sizeof(CF_PLACEHOLDER_STANDARD_INFO) + 64];
            var hr = PInvoke.CfGetPlaceholderInfo(h, CF_PLACEHOLDER_INFO_CLASS.CF_PLACEHOLDER_INFO_STANDARD, buffer, out _);
            if (hr.Value == ErrorNotACloudFile) return (Kind.Plain, null, false);
            if (hr.Failed) return (Kind.Unknown, null, false);
            fixed (byte* p = buffer)
            {
                var info = (CF_PLACEHOLDER_STANDARD_INFO*)p;
                if (info->FileIdentityLength != 16) return (Kind.Plain, null, false);
                return (Kind.Placeholder, new Guid(new ReadOnlySpan<byte>(&info->FileIdentity, 16)),
                    info->InSyncState == CF_IN_SYNC_STATE.CF_IN_SYNC_STATE_IN_SYNC);
            }
        }
        catch (FileNotFoundException) { return (Kind.Gone, null, false); }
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
                log?.Invoke($"État de {FolderAgent.Names.Of(Path.GetRelativePath(root, path).Replace('\\', '/'))} illisible ({hr}) : repris au passage suivant.");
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
            log?.Invoke($"État de {FolderAgent.Names.Of(Path.GetRelativePath(root, path).Replace('\\', '/'))} illisible ({ex.Message}) : repris au passage suivant.");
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

    /// <summary>
    /// Ouvre un élément pour changer son état Cloud Files. Windows refuse d'ouvrir en écriture un fichier « lecture seule » :
    /// Cloud Files accepte alors le droit de changer les autorisations (WRITE_DAC), que la personne a sur ses propres fichiers.
    /// Sans cela, la copie en clair d'un tel fichier resterait sur le poste.
    /// </summary>
    private static SafeFileHandle OpenToChange(string path)
    {
        const uint attributes = FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES;
        const FileShare share = FileShare.ReadWrite | FileShare.Delete;
        try { return OpenNoRecall(path, FILE_WRITE_DATA | attributes, share); }
        catch (UnauthorizedAccessException) when (File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly)) { return OpenNoRecall(path, WRITE_DAC | attributes, share); }
    }

    private const uint WRITE_DAC = 0x00040000;
    private const uint FILE_READ_DATA = 0x0001;
    private const uint FILE_WRITE_DATA = 0x0002;
    private const uint FILE_WRITE_ATTRIBUTES = 0x0100;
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
