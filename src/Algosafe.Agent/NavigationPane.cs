using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Algosafe.Agent;

/// <summary>
/// Entrée « Algosafe » du volet de navigation de l'Explorateur (à côté d'Accueil, OneDrive, Ce PC…), qui ouvre le dossier
/// local d'Algosafe. Méthode documentée par Microsoft pour les fournisseurs de stockage : un dossier du shell
/// (classe {0E5AAE11-…}, « dossier délégué ») déclaré pour ce seul utilisateur dans HKCU, sans droit administrateur.
/// L'entrée suit le dossier local réellement configuré (par ex. Documents\Algosafe) et disparaît à la désinstallation.
/// </summary>
internal static class NavigationPane
{
    /// <summary>Identifiant fixe de l'entrée Algosafe.</summary>
    public static readonly Guid Clsid = new("6b0f3f2e-6c1d-4f7a-9a51-a1905afe0002");
    private const string DelegateFolderClsid = "{0E5AAE11-A475-4c5b-AB00-C66DE400274E}";
    private static string Id => Clsid.ToString("B").ToUpperInvariant();

    private static string ClassKey(string root) => $@"{root}\Classes\CLSID\{Id}";
    private static string NameSpaceKey(string root) => $@"{root}\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace\{Id}";
    private static string HideKey(string root) => $@"{root}\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";

    /// <summary>
    /// Crée ou met à jour l'entrée vers <paramref name="target"/>. <paramref name="root"/> : « Software » (HKCU), autre
    /// valeur pour les essais.
    /// </summary>
    public static void Register(string target, string icon, string root = "Software")
    {
        using (var cls = Registry.CurrentUser.CreateSubKey(ClassKey(root)))
        {
            cls.SetValue("", "Algosafe");
            cls.SetValue("InfoTip", "Algosafe");
            cls.SetValue("System.IsPinnedToNameSpaceTree", 1, RegistryValueKind.DWord);
            cls.SetValue("SortOrderIndex", 0x42, RegistryValueKind.DWord); // juste après OneDrive
            using (var k = cls.CreateSubKey("DefaultIcon")) k.SetValue("", icon, RegistryValueKind.ExpandString);
            using (var k = cls.CreateSubKey("InProcServer32")) k.SetValue("", @"%SystemRoot%\system32\shell32.dll", RegistryValueKind.ExpandString);
            using (var k = cls.CreateSubKey("Instance"))
            {
                k.SetValue("CLSID", DelegateFolderClsid);
                using var bag = k.CreateSubKey("InitPropertyBag");
                bag.SetValue("Attributes", 0x11, RegistryValueKind.DWord); // FILE_ATTRIBUTE_DIRECTORY | READONLY
                bag.SetValue("TargetFolderPath", target, RegistryValueKind.ExpandString);
            }
            using (var k = cls.CreateSubKey("ShellFolder"))
            {
                k.SetValue("FolderValueFlags", 0x28, RegistryValueKind.DWord);
                k.SetValue("Attributes", unchecked((int)0xF080004D), RegistryValueKind.DWord);
            }
        }
        using (var ns = Registry.CurrentUser.CreateSubKey(NameSpaceKey(root))) ns.SetValue("", "Algosafe");
        // Sans cette valeur, l'entrée apparaîtrait aussi comme icône sur le Bureau.
        using (var hide = Registry.CurrentUser.CreateSubKey(HideKey(root))) hide.SetValue(Id, 1, RegistryValueKind.DWord);
        if (root == "Software") NotifyShell();
    }

    public static void Unregister(string root = "Software")
    {
        Registry.CurrentUser.DeleteSubKeyTree(NameSpaceKey(root), throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(ClassKey(root), throwOnMissingSubKey: false);
        using (var hide = Registry.CurrentUser.OpenSubKey(HideKey(root), writable: true)) hide?.DeleteValue(Id, throwOnMissingValue: false);
        if (root == "Software") NotifyShell();
    }

    /// <summary>Dossier ouvert par l'entrée (null : pas d'entrée).</summary>
    public static string? RegisteredTarget(string root = "Software")
    {
        using var ns = Registry.CurrentUser.OpenSubKey(NameSpaceKey(root));
        if (ns is null) return null;
        using var bag = Registry.CurrentUser.OpenSubKey($@"{ClassKey(root)}\Instance\InitPropertyBag");
        return bag?.GetValue("TargetFolderPath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    /// <summary>Icône de l'entrée : celle de la copie installée (le dossier peut ne pas exister encore pendant les essais).</summary>
    public static string Icon => $"{Installer.InstalledAgent},0";

    /// <summary>
    /// Au démarrage de la copie installée : l'entrée suit le dossier local configuré (il peut avoir été déplacé, par ex.
    /// dans Documents). Rien n'est réécrit si elle est déjà à jour.
    /// </summary>
    public static void Refresh(string localRoot, Action<string> log)
    {
        if (!Installer.IsInstalledCopy) return;
        try
        {
            Directory.CreateDirectory(localRoot);
            if (string.Equals(RegisteredTarget(), localRoot, StringComparison.OrdinalIgnoreCase)) return;
            Register(localRoot, Icon);
            log($"Volet de navigation de l'Explorateur : entrée « Algosafe » vers {localRoot}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { log("Entrée du volet de navigation non enregistrée : " + ex.Message); }
    }

    private static void NotifyShell()
    {
        try { SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
