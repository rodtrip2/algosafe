using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Algosafe.Agent;

/// <summary>
/// Icône « dossier Algosafe » posée par un fichier desktop.ini (méthode standard de l'Explorateur, sans droit
/// administrateur ni extension chargée dans l'Explorateur). L'état de synchronisation (nuage, coche verte…) reste
/// affiché par Windows en bas à gauche : l'icône ne le reprend pas.
///
/// Le desktop.ini désigne l'icône par <c>%LOCALAPPDATA%\Algosafe\programme\…</c> : sur le partage, chaque poste
/// où Algosafe est installé voit l'icône, les autres voient un dossier ordinaire.
/// </summary>
internal static class FolderIcon
{
    public const string FileName = "algosafe-dossier.ico";
    private const string Marker = "; Algosafe";
    private const string UserKey = @"Software\Algosafe", ShareValue = "IconeSurPartage";

    public static string IconPath => Path.Combine(Installer.InstallDir, FileName);

    /// <summary>Chemin écrit dans desktop.ini : le même pour tous les utilisateurs.</summary>
    internal const string IconReference = @"%LOCALAPPDATA%\Algosafe\programme\" + FileName;

    /// <summary>Icône aussi sur les dossiers du partage (désactivé par défaut : cela écrit un fichier visible sur le serveur).</summary>
    public static bool OnShare
    {
        get
        {
            try { using var k = Registry.CurrentUser.OpenSubKey(UserKey); return k?.GetValue(ShareValue) is int v && v != 0; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(UserKey);
            k.SetValue(ShareValue, value ? 1 : 0, RegistryValueKind.DWord);
        }
    }

    /// <summary>Copie l'icône intégrée au programme à côté de la copie installée (si elle manque ou a changé).</summary>
    public static bool EnsureIconFile()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(FileName);
        if (stream is null) return false;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (File.Exists(IconPath) && File.ReadAllBytes(IconPath).AsSpan().SequenceEqual(bytes)) return true;
        Directory.CreateDirectory(Installer.InstallDir);
        File.WriteAllBytes(IconPath, bytes);
        return true;
    }

    /// <summary>Contenu du desktop.ini d'Algosafe : identique sur tous les postes, quelle que soit la langue (sinon deux postes le réécriraient tour à tour).</summary>
    internal static string DesktopIni() =>
        $"{Marker}\r\n[.ShellClassInfo]\r\nIconResource={IconReference},0\r\nInfoTip=Algosafe\r\n";

    /// <summary>
    /// Pose l'icône sur <paramref name="folder"/>. Un desktop.ini qui n'est pas d'Algosafe (icône choisie par
    /// quelqu'un d'autre) est laissé tel quel. Renvoie vrai si l'icône est en place.
    /// </summary>
    public static bool Apply(string folder)
    {
        var ini = Path.Combine(folder, "desktop.ini");
        var content = DesktopIni();
        if (File.Exists(ini))
        {
            var existing = ReadIni(ini);
            if (existing == content) return EnsureFolderFlag(folder);
            if (!existing.StartsWith(Marker, StringComparison.Ordinal)) return false;
            File.SetAttributes(ini, FileAttributes.Normal);
        }
        // UTF-16 avec BOM : l'Explorateur lit ainsi les noms accentués.
        File.WriteAllText(ini, content, Encoding.Unicode);
        File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System);
        EnsureFolderFlag(folder);
        Notify(folder);
        return true;
    }

    /// <summary>Retire l'icône d'Algosafe (seulement si le desktop.ini est le sien).</summary>
    public static void Remove(string folder)
    {
        var ini = Path.Combine(folder, "desktop.ini");
        if (!File.Exists(ini) || !ReadIni(ini).StartsWith(Marker, StringComparison.Ordinal)) return;
        File.SetAttributes(ini, FileAttributes.Normal);
        File.Delete(ini);
        var attributes = File.GetAttributes(folder);
        if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(folder, attributes & ~FileAttributes.ReadOnly);
        Notify(folder);
    }

    /// <summary>
    /// Pose les icônes d'un dossier relié : toujours sur le poste, sur le partage si l'option est cochée. L'icône du
    /// partage n'est jamais retirée ici (un autre poste peut avoir l'option) : seulement par <c>icone-partage non</c>.
    /// </summary>
    public static void ApplyTo(string localPath, string sharePath, Action<string> log)
    {
        if (!File.Exists(IconPath)) return;
        Try(() => Apply(localPath), localPath, log);
        if (OnShare) Try(() => Apply(sharePath), sharePath, log);
    }

    /// <summary>Retire l'icône des dossiers du partage reliés à ce poste.</summary>
    public static void RemoveFromShares(IEnumerable<string> sharePaths, Action<string> log)
    {
        foreach (var share in sharePaths) Try(() => { Remove(share); return true; }, share, log);
    }

    private static void Try(Func<bool> action, string folder, Action<string> log)
    {
        try { if (Directory.Exists(folder)) action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log($"Icône de dossier ({folder}) : {ex.Message}"); }
    }

    private static string ReadIni(string ini)
    {
        try { return File.ReadAllText(ini); } // détecte le BOM (UTF-16 ou UTF-8)
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>L'Explorateur ne lit desktop.ini que si le dossier porte l'attribut Lecture seule ou Système.</summary>
    private static bool EnsureFolderFlag(string folder)
    {
        var attributes = File.GetAttributes(folder);
        if ((attributes & (FileAttributes.ReadOnly | FileAttributes.System)) == 0) File.SetAttributes(folder, attributes | FileAttributes.ReadOnly);
        return true;
    }

    private static void Notify(string folder)
    {
        try { SHChangeNotify(0x00002000 /* SHCNE_UPDATEITEM */, 0x0005 /* SHCNF_PATHW */, folder, IntPtr.Zero); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(int eventId, int flags, string item1, IntPtr item2);
}
