using System.Text.RegularExpressions;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Files;

/// <summary>
/// Stockages en ligne synchronisés par l'application du fournisseur (0.26.0) : kDrive, Google Drive, OneDrive, iCloud
/// Drive, Proton Drive, Nextcloud, Dropbox… Leur dossier local sert de « partage » : le fournisseur ne voit que des
/// fichiers chiffrés aux noms illisibles. Deux différences avec un partage réseau sont gérées ici : les copies en conflit
/// que le fournisseur crée quand deux postes modifient le même fichier avant d'être synchronisés (« X (1).sec »,
/// « X-PC.sec », « X (conflicted copy …).sec »…), et les fichiers techniques qui doivent rester disponibles hors ligne.
/// </summary>
public static partial class CloudStorage
{
    /// <summary>Dossier synchronisé par un fournisseur : son nom affiché et sa racine locale.</summary>
    public sealed record SyncRoot(string Provider, string Path);

    [GeneratedRegex(@"^(?<stem>[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|\d{6})(?<extra>.+)$")]
    private static partial Regex CanonicalStem();

    /// <summary>
    /// Le nom est-il la copie, faite par un fournisseur, d'un fichier d'Algosafe dont le nom est toujours un identifiant
    /// (<c>&lt;GUID&gt;.sec</c>) ou un numéro (<c>000005.json</c>) ? <paramref name="stem"/> reçoit cet identifiant ou ce numéro.
    /// </summary>
    public static bool IsProviderCopy(string fileName, out string stem)
    {
        stem = "";
        var name = System.IO.Path.GetFileNameWithoutExtension(fileName);
        var m = CanonicalStem().Match(name);
        if (!m.Success) return false;
        stem = m.Groups["stem"].Value;
        return true;
    }

    /// <summary>Dossiers synchronisés connus de ce poste (gestionnaire des racines de synchronisation de Windows, puis noms usuels).</summary>
    public static IReadOnlyList<SyncRoot> Roots()
    {
        var roots = new List<SyncRoot>();
        if (OperatingSystem.IsWindows()) roots.AddRange(RegisteredRoots());
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        void Known(string provider, string path)
        {
            if (Directory.Exists(path) && !roots.Any(r => SamePath(r.Path, path))) roots.Add(new SyncRoot(provider, path));
        }
        if (Environment.GetEnvironmentVariable("OneDrive") is { Length: > 0 } od) Known("OneDrive", od);
        Known("kDrive", System.IO.Path.Combine(home, "kDrive"));
        Known("iCloud Drive", System.IO.Path.Combine(home, "iCloudDrive"));
        Known("Proton Drive", System.IO.Path.Combine(home, "Proton Drive"));
        Known("Nextcloud", System.IO.Path.Combine(home, "Nextcloud"));
        Known("Dropbox", System.IO.Path.Combine(home, "Dropbox"));
        // Google Drive pour ordinateur monte un lecteur (G: par défaut) avec « Mon Drive » / « My Drive ».
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            foreach (var my in new[] { "Mon Drive", "My Drive" })
                Known("Google Drive", System.IO.Path.Combine(drive.RootDirectory.FullName, my));
        return roots;
    }

    /// <summary>Fournisseur qui synchronise ce chemin, ou null (partage réseau, disque local…).</summary>
    public static SyncRoot? ProviderOf(string path)
    {
        var full = System.IO.Path.GetFullPath(path).TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
        return Roots().Where(r => full.StartsWith(System.IO.Path.GetFullPath(r.Path).TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Path.Length).FirstOrDefault();
    }

    /// <summary>
    /// « Toujours conserver sur cet appareil » pour un dossier et tout ce qu'il contient (attribut épinglé des fournisseurs
    /// qui utilisent l'API Cloud Files de Windows : OneDrive, kDrive, iCloud, Proton Drive, Nextcloud…). Sans effet ailleurs.
    /// Renvoie le nombre d'éléments épinglés.
    /// </summary>
    public static int KeepOnDevice(string directory)
    {
        const FileAttributes Pinned = (FileAttributes)0x00080000, Unpinned = (FileAttributes)0x00100000;
        if (!Directory.Exists(directory)) return 0;
        int count = 0;
        foreach (var path in Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories).Prepend(directory))
        {
            try
            {
                var a = File.GetAttributes(path);
                if ((a & Pinned) != 0 && (a & Unpinned) == 0) continue;
                File.SetAttributes(path, (a | Pinned) & ~Unpinned);
                count++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return count;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static IEnumerable<SyncRoot> RegisteredRoots()
    {
        var list = new List<SyncRoot>();
        try
        {
            using var manager = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
            if (manager is null) return list;
            var me = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            foreach (var name in manager.GetSubKeyNames())
            {
                using var root = manager.OpenSubKey(name);
                using var users = root?.OpenSubKey("UserSyncRoots");
                if (users is null || me is null || users.GetValue(me) is not string path || !Directory.Exists(path)) continue;
                var provider = root!.GetValue("DisplayNameResource") as string;
                if (provider is null || provider.StartsWith('@')) provider = name.Split('!')[0];
                list.Add(new SyncRoot(Friendly(provider), path));
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return list;
    }

    private static string Friendly(string provider) => provider switch
    {
        _ when provider.Contains("OneDrive", StringComparison.OrdinalIgnoreCase) => "OneDrive",
        _ when provider.Contains("kDrive", StringComparison.OrdinalIgnoreCase) => "kDrive",
        _ when provider.Contains("iCloud", StringComparison.OrdinalIgnoreCase) => "iCloud Drive",
        _ when provider.Contains("Proton", StringComparison.OrdinalIgnoreCase) => "Proton Drive",
        _ when provider.Contains("Nextcloud", StringComparison.OrdinalIgnoreCase) => "Nextcloud",
        _ when provider.Contains("Dropbox", StringComparison.OrdinalIgnoreCase) => "Dropbox",
        _ when provider.Contains("Google", StringComparison.OrdinalIgnoreCase) => "Google Drive",
        _ => provider,
    };

    private static bool SamePath(string a, string b) =>
        string.Equals(System.IO.Path.GetFullPath(a).TrimEnd('\\', '/'), System.IO.Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Texte d'aide affiché à côté du choix d'un stockage en ligne.</summary>
    public static string Advice(SyncRoot root) =>
        T($"Stockage en ligne {root.Provider} : Algosafe y garde ses fichiers techniques disponibles hors ligne et range les copies en conflit du fournisseur dans les versions précédentes.",
          $"{root.Provider} online storage: Algosafe keeps its technical files available offline there and files the provider's conflicted copies under previous versions.");
}
