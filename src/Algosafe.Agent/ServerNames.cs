using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Algosafe.Core.Keys;
using Algosafe.Core.Sync;
using Microsoft.Win32.SafeHandles;

namespace Algosafe.Agent;

/// <summary>Un chemin écrit avec une adresse IP, et le même, vérifié, avec le nom du serveur.</summary>
internal sealed record ServerChange(string From, string To);

/// <summary>Ce qu'Algosafe a trouvé et vérifié (0.56.0). Rien n'est encore changé.</summary>
/// <param name="Servers">Adresse et nom de chaque serveur reconnu.</param>
/// <param name="Folders">Dossiers Algosafe reliés.</param>
/// <param name="Pins">Dossiers épinglés dans l'Accès rapide.</param>
/// <param name="Related">Chemins retenus par le poste (annuaire, liste des services, parc, mises à jour), qui suivent les dossiers.</param>
/// <param name="Unverified">Chemins à adresse IP laissés tels quels : pas de nom, ou pas le même dossier par ce nom.</param>
internal sealed record ServerNamePlan(IReadOnlyDictionary<string, string> Servers, IReadOnlyList<ServerChange> Folders,
    IReadOnlyList<ServerChange> Pins, IReadOnlyList<ServerChange> Related, IReadOnlyList<string> Unverified);

/// <summary>
/// Recherche du nom d'un serveur désigné par son adresse IP, et vérification (0.56.0). Le nom est demandé au serveur
/// lui-même puis au DNS ; il n'est retenu que s'il mène à la même adresse, et chaque dossier n'est proposé que si, ouvert
/// par ce nom, c'est bien le même. Interroge le réseau : à appeler hors du fil de l'interface.
/// </summary>
internal static class ServerNames
{
    /// <summary>Chemins retenus par le poste, autres que les dossiers reliés.</summary>
    private static IEnumerable<string> RelatedPaths(AgentConfig c) =>
        c.Folders.ToList().SelectMany(f => new[] { f.Services, f.Directory })
            .Concat([c.Services, c.Directory, c.LastServices, c.LastDirectory, c.Fleet, c.LastFleet, c.Updates])
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);

    public static ServerNamePlan Survey(AgentConfig config, IEnumerable<string> pins, Action<string> log) =>
        Survey(config, pins, Announced, Resolve, log);

    internal static ServerNamePlan Survey(AgentConfig config, IEnumerable<string> pins, Func<string, IEnumerable<string?>> announced,
        Func<string, IEnumerable<IPAddress>> resolve, Action<string> log)
    {
        var names = new Dictionary<string, IReadOnlyList<string>>();
        var servers = new Dictionary<string, string>();
        var unverified = new List<string>();

        // Le même dossier par le nom du serveur, ou null. Un nom déjà vérifié pour cette adresse est essayé en premier.
        ServerChange? Find(string path, Func<string, string, bool> same)
        {
            var unc = ShareRedirect.ToUnc(path);
            if (ServerName.AddressOf(unc) is not { } address) return null;
            if (!names.TryGetValue(address, out var found))
            {
                names[address] = found = ServerName.Confirmed(address, announced(address), resolve);
                log($"[Nom du serveur] {address} : " + (found.Count == 0 ? "aucun nom qui mène à cette adresse." : string.Join(", ", found)));
            }
            foreach (var name in servers.TryGetValue(address, out var first) ? found.OrderByDescending(n => n == first) : found.AsEnumerable())
            {
                var to = ServerName.WithServer(unc, name);
                try { if (!same(unc, to)) continue; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                servers.TryAdd(address, name);
                return new ServerChange(path, to);
            }
            log($"[Nom du serveur] {path} : laissé tel quel (non vérifié).");
            return null;
        }

        List<ServerChange> Verify(IEnumerable<string> paths, Func<string, Func<string, string, bool>> check, bool report)
        {
            var list = new List<ServerChange>();
            foreach (var p in paths.Where(p => ServerName.AddressOf(ShareRedirect.ToUnc(p)) is not null).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
                if (Find(p, check(p)) is { } change) list.Add(change);
                else if (report) unverified.Add(p);
            return list;
        }

        var ids = config.Folders.ToList().Where(f => f.FolderId is not null).GroupBy(f => f.SharePath).ToDictionary(g => g.Key, g => g.First().FolderId!.Value);
        // Dossier Algosafe : reconnu à son identifiant (son journal est ensuite revérifié en entier à la réouverture).
        var folders = Verify(config.Folders.ToList().Select(f => f.SharePath), p => (_, to) => ids.TryGetValue(p, out var id) && FolderJournal.FolderIdOnDisk(to) == id, report: true);
        // Un dossier épinglé par une lettre de lecteur (Z:) garde sa lettre : seul un chemin écrit avec l'adresse est concerné.
        var pinned = Verify(pins.Where(p => ServerName.AddressOf(p) is not null), _ => SameDirectory, report: true);
        var related = folders.Count == 0 ? [] : Verify(RelatedPaths(config), _ => SameDirectory, report: false);
        return new ServerNamePlan(servers, folders, pinned, related, unverified);
    }

    /// <summary>
    /// Écrit les chemins retenus avec le nom du serveur, avant de rouvrir les dossiers. L'emplacement donné par
    /// l'administrateur (installation pour tous les comptes) n'est pas touché : l'agent le remettrait.
    /// </summary>
    public static void ApplyRelated(AgentConfig c, IReadOnlyList<ServerChange> related, IReadOnlyList<string> adminOptions)
    {
        string? To(string? path) => path is null ? null : related.FirstOrDefault(r => string.Equals(r.From, path, StringComparison.OrdinalIgnoreCase))?.To ?? path;
        string? Chosen(string? path) => path is not null && adminOptions.Any(o => FolderRelocation.SamePath(o, path)) ? path : To(path);
        foreach (var f in c.Folders)
        {
            f.Services = To(f.Services);
            f.Directory = To(f.Directory);
        }
        c.Services = Chosen(c.Services);
        c.Fleet = Chosen(c.Fleet);
        c.Directory = To(c.Directory);
        c.LastServices = To(c.LastServices);
        c.LastDirectory = To(c.LastDirectory);
        c.LastFleet = To(c.LastFleet);
        c.Updates = To(c.Updates);
    }

    /// <summary>Noms annoncés pour une adresse : par le serveur de fichiers lui-même, puis par le DNS inverse.</summary>
    internal static IEnumerable<string?> Announced(string address)
    {
        string? own = null, dns = null;
        if (NetServerGetInfo(@"\\" + address, 100, out var buffer) == 0 && buffer != IntPtr.Zero)
            try { own = Marshal.PtrToStructure<ServerInfo100>(buffer).Name; }
            finally { _ = NetApiBufferFree(buffer); }
        try { dns = Dns.GetHostEntry(IPAddress.Parse(address)).HostName; }
        catch (Exception ex) when (ex is SocketException or ArgumentException) { }
        return [own, dns];
    }

    internal static IEnumerable<IPAddress> Resolve(string name)
    {
        try { return Dns.GetHostAddresses(name); }
        catch (Exception ex) when (ex is SocketException or ArgumentException) { return []; }
    }

    /// <summary>Les deux chemins mènent-ils au même dossier du serveur (même volume, même numéro de fichier) ?</summary>
    internal static bool SameDirectory(string a, string b) => IdentityOf(a) is { } x && x == IdentityOf(b);

    private static (uint Volume, ulong Index)? IdentityOf(string path)
    {
        using var handle = CreateFileW(path, 0, 7 /* partage total */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0x02000000 /* BACKUP_SEMANTICS */, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return null;
        ulong index = ((ulong)info.IndexHigh << 32) | info.IndexLow;
        return index == 0 ? null : (info.VolumeSerial, index); // 0 : le serveur ne donne pas de numéro, rien n'est prouvé
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ServerInfo100
    {
        public uint Platform;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetServerGetInfo(string server, int level, out IntPtr buffer);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);
}
