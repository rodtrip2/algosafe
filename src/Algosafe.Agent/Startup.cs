using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.Win32;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Démarrage de l'agent : lancement automatique à l'ouverture de session (désactivable) et raccourcis « Algosafe »
/// dans le menu Démarrer et, au choix, sur le Bureau.
///
/// Lancement automatique, du plus prioritaire au moins prioritaire :
/// stratégie Windows (HKLM\SOFTWARE\Policies\Algosafe, DemarrageAuto = 0 ou 1), réglages du parc signés par un installateur,
/// choix de l'utilisateur (HKCU\Software\Algosafe, DemarrageAuto = 0 ou 1, « Réglages… »). Activé par défaut.
/// </summary>
internal static class Startup
{
    private const string PolicyKey = @"SOFTWARE\Policies\Algosafe", UserKey = @"Software\Algosafe";
    private const string AutoStartValue = "DemarrageAuto", ShortcutDoneValue = "RaccourciMenuDemarrer";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunValue = "Algosafe";

    /// <summary>Argument passé par les raccourcis : si l'agent tourne déjà, on le dit au lieu de ne rien faire.</summary>
    public const string ShortcutArgument = "ouvrir";

    public static string StartMenuShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Algosafe.lnk");
    public static string DesktopShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Algosafe.lnk");

    // ---------- Lancement automatique ----------

    private static bool? Policy => ReadBool(Registry.LocalMachine, PolicyKey);
    private static bool? Fleet => Core.Fleet.FleetCache.Read().AutoStart;
    private static bool? User => ReadBool(Registry.CurrentUser, UserKey);

    /// <summary>Choix de l'utilisateur seul (null : jamais réglé), pour les réglages personnels qui suivent la personne.</summary>
    public static bool? UserAutoStart => User;

    /// <summary>L'agent doit-il démarrer à l'ouverture de session ?</summary>
    public static bool AutoStartEnabled => Policy ?? Fleet ?? User ?? true;

    /// <summary>Qui impose le réglage (l'utilisateur ne peut pas le changer), ou null s'il est libre.</summary>
    public static string? AutoStartImposedBy =>
        Policy is not null ? T("votre organisation (stratégie Windows)", "your organization (Windows policy)")
        : Fleet is not null ? T("l'installateur ou votre responsable", "the installer or your manager") : null;

    /// <summary>Choix de l'utilisateur (sans effet si la stratégie ou le parc l'impose), appliqué tout de suite.</summary>
    public static void SetAutoStart(bool enabled)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(UserKey))
            key.SetValue(AutoStartValue, enabled ? 1 : 0, RegistryValueKind.DWord);
        ApplyAutoStart();
    }

    /// <summary>
    /// Met la clé HKCU\...\Run en accord avec le réglage. Une fois l'agent installé, la copie installée reste la seule
    /// lancée, même si quelqu'un démarre un autre exemplaire (Téléchargements, clé USB).
    /// </summary>
    public static void ApplyAutoStart(string? exe = null)
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (run is null) return;
        if (AutoStartEnabled)
        {
            exe ??= File.Exists(Installer.InstalledAgent) ? Installer.InstalledAgent : Environment.ProcessPath;
            run.SetValue(RunValue, $"\"{exe}\"");
        }
        else run.DeleteValue(RunValue, throwOnMissingValue: false);
    }

    public static void RemoveAutoStart()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        run?.DeleteValue(RunValue, throwOnMissingValue: false);
    }

    // ---------- Raccourcis ----------

    public static bool HasDesktopShortcut => File.Exists(DesktopShortcut);

    /// <summary>Raccourci du menu Démarrer (et du Bureau si demandé) vers la copie installée.</summary>
    public static void CreateShortcuts(bool desktop)
    {
        CreateShortcut(StartMenuShortcut);
        if (desktop) CreateShortcut(DesktopShortcut);
        using var key = Registry.CurrentUser.CreateSubKey(UserKey);
        key.SetValue(ShortcutDoneValue, 1, RegistryValueKind.DWord);
    }

    /// <summary>
    /// Agent mis à jour depuis une version sans raccourci : crée celui du menu Démarrer une seule fois
    /// (s'il a été supprimé ensuite, il n'est pas recréé).
    /// </summary>
    public static void EnsureStartMenuShortcut(Action<string> log)
    {
        if (!Installer.IsInstalledCopy) return;
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(UserKey))
                if (key?.GetValue(ShortcutDoneValue) is int done && done == 1) return;
            CreateShortcuts(desktop: false);
            log("Raccourci Algosafe ajouté au menu Démarrer.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException) { log("Raccourci du menu Démarrer non créé : " + ex.Message); }
    }

    public static void SetDesktopShortcut(bool wanted)
    {
        if (wanted) CreateShortcut(DesktopShortcut);
        else if (File.Exists(DesktopShortcut)) File.Delete(DesktopShortcut);
    }

    public static void RemoveShortcuts(Action<string> say)
    {
        foreach (var lnk in new[] { StartMenuShortcut, DesktopShortcut })
            try { if (File.Exists(lnk)) { File.Delete(lnk); say(T($"Raccourci retiré : {lnk}", $"Shortcut removed: {lnk}")); } }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { say(T($"Raccourci non retiré : {lnk} ({ex.Message})", $"Shortcut not removed: {lnk} ({ex.Message})")); }
        try { using var key = Registry.CurrentUser.OpenSubKey(UserKey, writable: true); key?.DeleteValue(ShortcutDoneValue, throwOnMissingValue: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void CreateShortcut(string path)
    {
        var target = File.Exists(Installer.InstalledAgent) ? Installer.InstalledAgent : Environment.ProcessPath!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(target);
            link.SetArguments(ShortcutArgument);
            link.SetWorkingDirectory(Path.GetDirectoryName(target)!);
            link.SetIconLocation(target, 0);
            link.SetDescription(T("Démarrer Algosafe (dossiers chiffrés)", "Start Algosafe (encrypted folders)"));
            ((IPersistFile)link).Save(path, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    private static bool? ReadBool(RegistryKey root, string path)
    {
        try
        {
            using var key = root.OpenSubKey(path);
            return key?.GetValue(AutoStartValue) is int v ? v != 0 : null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    internal class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    internal interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
