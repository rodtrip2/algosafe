using System.Security.Principal;
using Microsoft.Win32;
using Windows.Security.Cryptography;
using Windows.Storage;
using Windows.Storage.Provider;

namespace Algosafe.Agent.CloudFiles;

/// <summary>
/// Déclaration de la racine auprès de l'Explorateur (comme OneDrive), en plus de Cloud Files. Sans elle, Windows gère bien
/// les espaces réservés mais l'Explorateur n'affiche aucun état : c'est elle qui fait apparaître, sur les icônes des
/// fichiers et des dossiers (et dans la colonne « Statut »), le nuage (en ligne seulement), la coche verte (présent sur
/// ce poste, toujours conservé si pleine) et les flèches bleues (pas encore synchronisé). Elle ajoute aussi au clic droit
/// « Toujours conserver sur cet appareil » et « Libérer de l'espace ». Pas besoin de droits d'administrateur.
/// </summary>
internal static class ShellSyncRoot
{
    private const string Prefix = "Algosafe!";
    /// <summary>Icône de dossier de Windows, si celle de l'agent est inconnue.</summary>
    private const string FallbackIcon = @"%SystemRoot%\system32\imageres.dll,-3";
    private const string SyncRootManagerKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager";

    /// <summary>Identifiant « fournisseur!SID!compte » attendu par Windows : un par dossier et par utilisateur.</summary>
    public static string IdFor(Guid folderId) => $"{Prefix}{WindowsIdentity.GetCurrent().User}!{folderId:N}";

    /// <summary>
    /// Déclare <paramref name="path"/> (déclaration Cloud Files comprise). Renvoie false si Windows refuse : l'appelant se
    /// contente alors de Cloud Files seul (tout fonctionne, sans les états dans l'Explorateur).
    /// </summary>
    public static bool Register(string path, Guid folderId, string displayName, string version, string icon, Action<string> log)
    {
        // Une icône vide fait planter Windows dans Register (violation d'accès, impossible à rattraper).
        if (string.IsNullOrWhiteSpace(icon) || icon.StartsWith(",", StringComparison.Ordinal)) icon = FallbackIcon;
        if (string.IsNullOrWhiteSpace(displayName)) displayName = "Algosafe";
        try
        {
            var id = IdFor(folderId);
            var existing = Find(r => r.Id == id);
            if (existing is not null && SamePath(existing, path)) return true; // déjà déclarée ici
            if (existing is not null) StorageProviderSyncRootManager.Unregister(id); // dossier local déplacé ou renommé
            else
            {
                // Racine déclarée par une version précédente (Cloud Files seul) : on la reprend. Les espaces réservés restent.
                try { SyncRoot.Check(Windows.Win32.PInvoke.CfUnregisterSyncRoot(path), "CfUnregisterSyncRoot"); } catch (IOException) { }
            }
            var folder = Task.Run(async () => await StorageFolder.GetFolderFromPathAsync(path)).GetAwaiter().GetResult();
            var info = new StorageProviderSyncRootInfo
            {
                Id = id,
                ProviderId = SyncRoot.ProviderId,
                Path = folder,
                DisplayNameResource = displayName,
                IconResource = icon,
                Version = version,
                HydrationPolicy = StorageProviderHydrationPolicy.Full,
                HydrationPolicyModifier = StorageProviderHydrationPolicyModifier.None,
                PopulationPolicy = StorageProviderPopulationPolicy.AlwaysFull,
                InSyncPolicy = TrackAll,
                HardlinkPolicy = StorageProviderHardlinkPolicy.None,
                ShowSiblingsAsGroup = false,
                Context = CryptographicBuffer.CreateFromByteArray(folderId.ToByteArray()),
            };
            StorageProviderSyncRootManager.Register(info);
            HideFromNavigationPane(id, log);
            log("Racine déclarée à l'Explorateur : états de synchronisation affichés sur les icônes.");
            return true;
        }
        catch (Exception ex)
        {
            log($"Déclaration à l'Explorateur refusée ({ex.GetType().Name} : {ex.Message}) : Cloud Files seul, sans les états sur les icônes.");
            return false;
        }
    }

    /// <summary>Retire la déclaration de l'Explorateur faite pour <paramref name="path"/>, s'il y en a une. Renvoie true si retirée.</summary>
    public static bool Unregister(string path)
    {
        try
        {
            var found = Find(r => r.Id.StartsWith(Prefix, StringComparison.Ordinal) && SamePath(r, path));
            if (found is null) return false;
            StorageProviderSyncRootManager.Unregister(found.Id);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    /// <summary>Le dossier est-il déclaré à l'Explorateur (essais, diagnostic) ?</summary>
    public static bool IsRegistered(string path)
    {
        try { return Find(r => r.Id.StartsWith(Prefix, StringComparison.Ordinal) && SamePath(r, path)) is not null; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    /// <summary>Toutes les règles « à jour » de Cloud Files (CF_INSYNC_POLICY_TRACK_ALL), comme la déclaration d'origine.</summary>
    private const StorageProviderInSyncPolicy TrackAll =
        StorageProviderInSyncPolicy.FileCreationTime | StorageProviderInSyncPolicy.FileReadOnlyAttribute
        | StorageProviderInSyncPolicy.FileHiddenAttribute | StorageProviderInSyncPolicy.FileSystemAttribute
        | StorageProviderInSyncPolicy.DirectoryCreationTime | StorageProviderInSyncPolicy.DirectoryReadOnlyAttribute
        | StorageProviderInSyncPolicy.DirectoryHiddenAttribute | StorageProviderInSyncPolicy.DirectorySystemAttribute
        | StorageProviderInSyncPolicy.FileLastWriteTime | StorageProviderInSyncPolicy.DirectoryLastWriteTime;

    private static StorageProviderSyncRootInfo? Find(Func<StorageProviderSyncRootInfo, bool> match)
    {
        foreach (var r in StorageProviderSyncRootManager.GetCurrentSyncRoots())
        {
            try { if (match(r)) return r; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { } // dossier d'une racine disparu
        }
        return null;
    }

    private static bool SamePath(StorageProviderSyncRootInfo r, string path) =>
        r.Path is { } p && string.Equals(Path.TrimEndingDirectorySeparator(p.Path), Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Windows ajouterait chaque dossier au volet de navigation : l'entrée unique « Algosafe » (<see cref="NavigationPane"/>)
    /// suffit. On masque donc l'entrée créée pour cette racine (dans HKCU, sans droits d'administrateur).
    /// </summary>
    private static void HideFromNavigationPane(string id, Action<string> log)
    {
        try
        {
            using var reg = Registry.LocalMachine.OpenSubKey($@"{SyncRootManagerKey}\{id}");
            if (reg?.GetValue("NamespaceCLSID") is not string clsid || clsid.Length == 0) return;
            using (var cls = Registry.CurrentUser.OpenSubKey($@"Software\Classes\CLSID\{clsid}", writable: true))
                cls?.SetValue("System.IsPinnedToNameSpaceTree", 0, RegistryValueKind.DWord);
            Registry.CurrentUser.DeleteSubKeyTree($@"Software\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace\{clsid}", throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            log("Entrée du dossier dans le volet de navigation non masquée : " + ex.Message);
        }
    }
}
