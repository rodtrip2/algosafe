using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Algosafe.Agent;

/// <summary>
/// Dossier du partage « transparent » : ouvert dans l'Explorateur (ou dans une fenêtre Ouvrir), le dossier chiffré du
/// partage affiche la copie en clair du poste. Méthode standard de Windows, sans droit administrateur ni extension
/// chargée dans l'Explorateur : le « raccourci de dossier » (desktop.ini avec CLSID2 + fichier target.lnk).
///
/// Le target.lnk est le même pour tous les postes : il désigne <c>%LOCALAPPDATA%\Algosafe\liens\&lt;id du dossier&gt;</c>,
/// et chaque agent fait de ce chemin une jonction vers sa propre copie locale (quel que soit son dossier local). Sur un
/// poste sans Algosafe, ou pour une personne sans accès, le dossier s'affiche « emplacement indisponible ». L'agent, lui,
/// lit le partage par le système de fichiers : il n'est pas concerné par la redirection.
///
/// Rien ne change dans le format chiffré : desktop.ini et target.lnk sont ignorés par l'agent.
/// </summary>
internal static partial class ShareRedirect
{
    public const string LinkFileName = Algosafe.Core.Sync.SecureFolder.FolderShortcutFile;
    /// <summary>Gestionnaire « raccourci de dossier » de l'Explorateur.</summary>
    internal const string FolderShortcutClsid = "{0AFACED1-E828-11D1-9187-B532F1E9575D}";
    private const string UserKey = @"Software\Algosafe", UserValue = "PartageTransparent";

    /// <summary>Réglage imposé par le parc (null : chacun choisit).</summary>
    public static bool? Imposed => Algosafe.Core.Fleet.FleetCache.Read().ShareRedirect;

    /// <summary>Choix de l'utilisateur dans « Réglages… » (coupé par défaut : cela écrit deux fichiers cachés sur le partage).</summary>
    public static bool UserChoice
    {
        get
        {
            try { using var k = Registry.CurrentUser.OpenSubKey(UserKey); return k?.GetValue(UserValue) is int v && v != 0; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(UserKey);
            k.SetValue(UserValue, value ? 1 : 0, RegistryValueKind.DWord);
        }
    }

    public static bool Enabled => Imposed ?? UserChoice;

    // ---------- Jonction locale, propre à chaque compte ----------

    public static string LinksDir => Path.Combine(AgentConfig.AppData, "liens");
    public static string JunctionFor(Guid folderId) => Path.Combine(LinksDir, folderId.ToString());
    /// <summary>Cible écrite dans target.lnk : la même pour tous les comptes.</summary>
    internal static string TargetReference(Guid folderId) => @"%LOCALAPPDATA%\Algosafe\liens\" + folderId;

    /// <summary>
    /// Fait de <c>liens\&lt;id&gt;</c> une jonction vers la copie locale du dossier. Toujours tenue à jour (même option
    /// coupée) : un autre poste peut avoir rendu le dossier transparent.
    /// </summary>
    public static void EnsureJunction(Guid folderId, string localPath) => EnsureJunction(JunctionFor(folderId), localPath);

    internal static void EnsureJunction(string junction, string target)
    {
        target = Path.GetFullPath(target).TrimEnd('\\');
        var info = new DirectoryInfo(junction);
        if (info.Exists)
        {
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                if (string.Equals(info.LinkTarget?.TrimEnd('\\'), target, StringComparison.OrdinalIgnoreCase)) return;
                Directory.Delete(junction); // la jonction seule, jamais la cible
            }
            else if (Directory.EnumerateFileSystemEntries(junction).Any())
                throw new IOException($"{junction} existe déjà et n'est pas une jonction d'Algosafe.");
            else Directory.Delete(junction);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(junction)!);
        CreateJunction(junction, target);
    }

    public static void RemoveJunction(Guid folderId)
    {
        var junction = JunctionFor(folderId);
        var info = new DirectoryInfo(junction);
        if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(junction);
    }

    /// <summary>Désinstallation : toutes les jonctions (les copies locales ne sont pas touchées).</summary>
    public static void RemoveAllJunctions()
    {
        if (!Directory.Exists(LinksDir)) return;
        foreach (var d in Directory.GetDirectories(LinksDir))
            if (new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(d);
        if (!Directory.EnumerateFileSystemEntries(LinksDir).Any()) Directory.Delete(LinksDir);
    }

    // ---------- Fichiers posés sur le partage ----------

    /// <summary>desktop.ini du dossier du partage : identique sur tous les postes (sinon deux postes le réécriraient tour à tour).</summary>
    internal static string DesktopIni() =>
        $"{FolderIcon.Marker}\r\n[.ShellClassInfo]\r\nCLSID2={FolderShortcutClsid}\r\nFlags=2\r\nIconResource={FolderIcon.IconReference},0\r\nInfoTip=Algosafe\r\n";

    /// <summary>Le desktop.ini est-il celui du dossier transparent ?</summary>
    internal static bool IsRedirectIni(string content) =>
        content.StartsWith(FolderIcon.Marker, StringComparison.Ordinal) && content.Contains("CLSID2=" + FolderShortcutClsid, StringComparison.OrdinalIgnoreCase);

    /// <summary>Rend le dossier du partage transparent. Renvoie faux si un desktop.ini qui n'est pas d'Algosafe s'y trouve.</summary>
    public static bool ApplyToShare(string sharePath, Guid folderId)
    {
        var ini = Path.Combine(sharePath, "desktop.ini");
        if (File.Exists(ini) && !FolderIcon.ReadIni(ini).StartsWith(FolderIcon.Marker, StringComparison.Ordinal)) return false;
        var lnk = Path.Combine(sharePath, LinkFileName);
        var reference = TargetReference(folderId);
        // Comparé sur la cible non développée : le raccourci écrit par un autre poste convient tel quel.
        if (!File.Exists(lnk) || !string.Equals(ReadRawTarget(lnk), reference, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(lnk)) File.SetAttributes(lnk, FileAttributes.Normal);
            WriteLink(lnk, reference);
            File.SetAttributes(lnk, FileAttributes.Hidden);
        }
        return FolderIcon.Apply(sharePath, DesktopIni());
    }

    /// <summary>Le dossier du partage est-il transparent (desktop.ini et target.lnk d'Algosafe en place) ?</summary>
    public static bool IsApplied(string sharePath)
    {
        try
        {
            var ini = Path.Combine(sharePath, "desktop.ini");
            return File.Exists(ini) && IsRedirectIni(FolderIcon.ReadIni(ini)) && File.Exists(Path.Combine(sharePath, LinkFileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Retire la redirection du partage : il redevient un dossier ordinaire (avec l'icône si elle est voulue).</summary>
    public static void RemoveFromShare(string sharePath)
    {
        var ini = Path.Combine(sharePath, "desktop.ini");
        if (File.Exists(ini) && !IsRedirectIni(FolderIcon.ReadIni(ini))) return;
        var lnk = Path.Combine(sharePath, LinkFileName);
        if (File.Exists(lnk)) { File.SetAttributes(lnk, FileAttributes.Normal); File.Delete(lnk); }
        if (FolderIcon.OnShare) { FolderIcon.Remove(sharePath); FolderIcon.Apply(sharePath); }
        else FolderIcon.Remove(sharePath);
    }

    /// <summary>
    /// Raccourci dont la cible garde la variable d'environnement (bloc EXP_SZ_LINK) : Windows la développe pour le compte
    /// qui ouvre le dossier, et non pour celui qui a créé le raccourci.
    /// </summary>
    internal static void WriteLink(string lnk, string reference)
    {
        var expanded = Environment.ExpandEnvironmentVariables(reference);
        var link = (Startup.IShellLinkW)new Startup.ShellLink();
        try
        {
            link.SetPath(expanded);
            var data = (IShellLinkDataList)link;
            data.GetFlags(out var flags);
            if ((flags & HasExpSz) != 0) data.RemoveDataBlock(ExpSzSignature);
            var block = new byte[0x314];
            BitConverter.GetBytes(0x314).CopyTo(block, 0);
            BitConverter.GetBytes(ExpSzSignature).CopyTo(block, 4);
            Encoding.ASCII.GetBytes(reference, 0, Math.Min(reference.Length, 259), block, 8);
            Encoding.Unicode.GetBytes(reference, 0, Math.Min(reference.Length, 259), block, 8 + 260);
            var native = Marshal.AllocHGlobal(block.Length);
            try { Marshal.Copy(block, 0, native, block.Length); data.AddDataBlock(native); }
            finally { Marshal.FreeHGlobal(native); }
            data.GetFlags(out flags);
            data.SetFlags(flags | HasExpSz);
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(lnk, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    /// <summary>Cible du raccourci telle qu'écrite (variable non développée), ou null.</summary>
    internal static string? ReadRawTarget(string lnk)
    {
        var link = (Startup.IShellLinkW)new Startup.ShellLink();
        try
        {
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(lnk, 0);
            var data = (IShellLinkDataList)link;
            data.GetFlags(out var flags);
            if ((flags & HasExpSz) == 0) return null;
            data.CopyDataBlock(ExpSzSignature, out var block);
            if (block == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(block + 8 + 260); }
            finally { Marshal.FreeHGlobal(block); } // alloué par LocalAlloc, libéré par LocalFree (même tas)
        }
        catch (COMException) { return null; }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    /// <summary>Cible telle que Windows la résout pour le compte courant (essais, diagnostic).</summary>
    internal static string ResolveTarget(string lnk, bool resolve = true)
    {
        var link = (Startup.IShellLinkW)new Startup.ShellLink();
        try
        {
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(lnk, 0);
            if (resolve) try { link.Resolve(IntPtr.Zero, 0x0001 | 0x0008 | 0x0010 /* NO_UI | NOUPDATE | NOSEARCH */); } catch (COMException) { }
            var path = new StringBuilder(520);
            link.GetPath(path, path.Capacity, IntPtr.Zero, 0);
            return path.ToString();
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    private const uint HasExpSz = 0x00000200, ExpSzSignature = 0xA0000001;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("45E2B4AE-B1C3-11D0-B92F-00A0C90312E1")]
    private interface IShellLinkDataList
    {
        void AddDataBlock(IntPtr pDataBlock);
        void CopyDataBlock(uint dwSig, out IntPtr ppDataBlock);
        void RemoveDataBlock(uint dwSig);
        void GetFlags(out uint pdwFlags);
        void SetFlags(uint dwFlags);
    }

    // ---------- Zone intranet ----------

    private const string ZoneMap = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings\ZoneMap";
    private const string OwnRange = "Algosafe-";

    /// <summary>
    /// Un partage désigné par son adresse IP (ou un nom à points) est classé « Internet » par Windows, qui demande alors
    /// confirmation à chaque ouverture du raccourci de dossier (« L'ouverture de ces fichiers peut endommager
    /// l'ordinateur »). On ajoute ce seul serveur aux sites intranet du compte (réglage par utilisateur). Sans effet si
    /// l'organisation impose les zones par stratégie de groupe : <see cref="CheckIntranet"/> le détecte.
    /// Un chemin par lettre de lecteur réseau (Z:\…) est ramené à son chemin \\serveur\partage.
    /// </summary>
    public static string? EnsureIntranet(string sharePath)
    {
        if (ServerOf(ToUnc(sharePath)) is not { } host) return null;
        string? added = null;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip))
        {
            if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return null;
            using var k = Registry.CurrentUser.CreateSubKey($@"{ZoneMap}\Ranges\{OwnRange}{host}");
            if (!(k.GetValue(":Range") as string == host && k.GetValue("file") is int z && z == 1))
            {
                k.SetValue(":Range", host);
                k.SetValue("file", 1, RegistryValueKind.DWord);
                added = host;
            }
        }
        else
        {
            if (!host.Contains('.')) return null; // nom court : déjà intranet
            using (var existing = Registry.CurrentUser.OpenSubKey($@"{ZoneMap}\Domains\{host}"))
                if (existing?.GetValue("file") is int) return null;
            using var d = Registry.CurrentUser.CreateSubKey($@"{ZoneMap}\Domains\{host}");
            d.SetValue("file", 1, RegistryValueKind.DWord);
            d.SetValue("AjouteParAlgosafe", 1, RegistryValueKind.DWord);
            added = host;
        }
        if (added is not null) RefreshInternetSettings();
        return added;
    }

    /// <summary>
    /// Ajoute le serveur aux sites intranet si besoin, puis vérifie la zone que Windows lui donne vraiment. Renvoie un
    /// message pour l'utilisateur : serveur tout juste ajouté (rouvrir la session), ou resté en zone Internet ou sites
    /// sensibles (zones imposées par l'organisation, par exemple) ; null si rien à dire.
    /// </summary>
    public static string? CheckIntranet(string sharePath, Action<string> log)
    {
        var unc = ToUnc(sharePath);
        if (ServerOf(unc) is not { } host) return null;
        try
        {
            if (EnsureIntranet(sharePath) is { } added)
            {
                log($"Serveur {added} ajouté aux sites intranet de ce compte (ouverture sans avertissement de Windows).");
                // Le gestionnaire de zones garde en mémoire, dans chaque programme (l'Explorateur compris), les zones lues
                // au premier appel : la zone réelle se vérifie au démarrage suivant, et l'utilisateur est invité à rouvrir
                // sa session. Une stratégie qui ignore les sites du compte se voit tout de suite.
                return ZonesImposed() ? Warning(host, 3) : Algosafe.Core.Text.Lang.T(
                    $"Le serveur {host} a été ajouté aux sites intranet de votre compte, pour que Windows ne demande plus confirmation à l'ouverture du dossier. "
                    + "Fermez votre session Windows puis rouvrez-la pour que l'Explorateur en tienne compte.",
                    $"The server {host} was added to your account's intranet sites, so that Windows stops asking for confirmation when the folder is opened. "
                    + "Sign out of Windows and back in for Explorer to take it into account.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { log($"Sites intranet : {ex.Message}"); }
        var zone = ZoneOf(unc);
        if (zone is not (3 or 4)) return null;
        log($"Le serveur {host} reste classé en zone {(zone == 3 ? "Internet" : "sites sensibles")} par Windows (zones imposées par l'organisation ?).");
        return Warning(host, zone);
    }

    private static string Warning(string host, int zone) =>
        Algosafe.Core.Text.Lang.T(
            $"Windows classe le serveur {host} en zone {(zone == 3 ? "Internet" : "sites sensibles")} : il demandera confirmation à chaque ouverture du dossier. "
            + "Utilisez le nom du serveur (Réglages, Dossiers et Explorateur, « Chercher et vérifier… »), ou demandez à votre service informatique d'ajouter ce serveur aux sites intranet.",
            $"Windows puts the server {host} in the {(zone == 3 ? "Internet" : "Restricted sites")} zone: it will ask for confirmation each time the folder is opened. "
            + "Use the server's name (Settings, Folders and Explorer, \"Look up and check…\"), or ask your IT department to add this server to the intranet sites.");

    /// <summary>
    /// Les sites intranet du compte sont-ils ignorés ? Stratégie « zones de la machine seulement » (Security_HKLM_only),
    /// ou liste des sites imposée par stratégie de groupe (ZoneMapKey).
    /// </summary>
    internal static bool ZonesImposed()
    {
        const string policies = @"SOFTWARE\Policies\Microsoft\Windows\CurrentVersion\Internet Settings";
        try
        {
            using (var m = Registry.LocalMachine.OpenSubKey(policies))
                if (m?.GetValue("Security_HKLM_only") is int only && only != 0) return true;
            foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
                using (var k = root.OpenSubKey(policies + @"\ZoneMapKey"))
                    if (k is not null && k.ValueCount > 0) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return false;
    }

    /// <summary>Zone de sécurité que Windows donne à un chemin (0 poste, 1 intranet, 2 approuvés, 3 Internet, 4 sensibles ; -1 inconnu).</summary>
    internal static int ZoneOf(string path)
    {
        if (!OperatingSystem.IsWindows()) return -1;
        try
        {
            if (CoInternetCreateSecurityManager(IntPtr.Zero, out var manager, 0) != 0 || manager is null) return -1;
            try { return manager.MapUrlToZone(path, out var zone, 0) == 0 ? zone : -1; }
            finally { Marshal.FinalReleaseComObject(manager); }
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException) { return -1; }
    }

    /// <summary>Chemin \\serveur\partage\… d'un chemin sur lecteur réseau (Z:\…) ; tout autre chemin est rendu tel quel.</summary>
    internal static string ToUnc(string path)
    {
        if (path.Length < 2 || path[1] != ':' || !char.IsAsciiLetter(path[0]) || !OperatingSystem.IsWindows()) return path;
        var size = 1024;
        var remote = new StringBuilder(size);
        if (WNetGetConnectionW(path[..2], remote, ref size) != 0) return path;
        var rest = path.Length > 2 ? path[2..].TrimStart('\\') : "";
        return rest.Length == 0 ? remote.ToString() : remote.ToString().TrimEnd('\\') + "\\" + rest;
    }

    /// <summary>Prévient les programmes ouverts (dont l'Explorateur) que les zones ont changé : pas besoin de rouvrir la session.</summary>
    private static void RefreshInternetSettings()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { InternetSetOptionW(IntPtr.Zero, 39 /* SETTINGS_CHANGED */, IntPtr.Zero, 0); InternetSetOptionW(IntPtr.Zero, 37 /* REFRESH */, IntPtr.Zero, 0); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    [DllImport("urlmon.dll")]
    private static extern int CoInternetCreateSecurityManager(IntPtr provider, out IInternetSecurityManager manager, int reserved);

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOptionW(IntPtr handle, int option, IntPtr buffer, int length);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetGetConnectionW(string localName, StringBuilder remoteName, ref int length);

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("79EAC9EE-BAF9-11CE-8C82-00AA004BA90B")]
    private interface IInternetSecurityManager
    {
        void SetSecuritySite(IntPtr site);
        void GetSecuritySite(out IntPtr site);
        [PreserveSig] int MapUrlToZone([MarshalAs(UnmanagedType.LPWStr)] string url, out int zone, int flags);
    }

    /// <summary>Désinstallation : retire les sites intranet ajoutés par Algosafe.</summary>
    public static void RemoveIntranetEntries()
    {
        using (var ranges = Registry.CurrentUser.OpenSubKey($@"{ZoneMap}\Ranges", writable: true))
            if (ranges is not null)
                foreach (var name in ranges.GetSubKeyNames().Where(n => n.StartsWith(OwnRange, StringComparison.Ordinal)))
                    ranges.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
        using var domains = Registry.CurrentUser.OpenSubKey($@"{ZoneMap}\Domains", writable: true);
        if (domains is null) return;
        foreach (var name in domains.GetSubKeyNames())
        {
            bool ours;
            using (var k = domains.OpenSubKey(name)) ours = k?.GetValue("AjouteParAlgosafe") is int;
            if (ours) domains.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
        }
    }

    /// <summary>Nom ou adresse du serveur d'un chemin \\serveur\partage\… (null : pas un chemin réseau).</summary>
    internal static string? ServerOf(string path)
    {
        if (!path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal)) return null;
        var end = path.IndexOf('\\', 2);
        var host = end < 0 ? path[2..] : path[2..end];
        return host.Length == 0 ? null : host;
    }

    // ---------- Pose et retrait pour un dossier relié ----------

    /// <summary>Au démarrage d'un dossier : jonction toujours, partage transparent si l'option est active.</summary>
    public static void ApplyTo(FolderLink link, string localPath, Action<string> log)
    {
        if (link.FolderId is not { } id) return;
        try { EnsureJunction(id, localPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { log($"Lien du dossier transparent ({link.LocalName}) : {ex.Message}"); return; }
        if (!Enabled) return;
        try
        {
            if (!Directory.Exists(link.SharePath)) return;
            if (!ApplyToShare(link.SharePath, id)) log($"Dossier transparent ({link.LocalName}) : le dossier du partage a déjà son propre desktop.ini, laissé tel quel.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { log($"Dossier transparent ({link.SharePath}) : {ex.Message}"); }
    }

    // ---------- Surveillance (audit du 30/11, M1) ----------

    /// <summary>
    /// desktop.ini et target.lnk sont sur le partage : toute personne qui peut y écrire pourrait les changer pour que le
    /// dossier, ouvert dans l'Explorateur, mène ailleurs (vers un autre partage qui recueillerait les fichiers enregistrés
    /// « dans » le dossier). Vérifiés à chaque passage, que l'option soit active ou non sur ce poste :
    /// <list type="bullet">
    /// <item>un target.lnk qui ne mène pas à la jonction locale <c>…\Algosafe\liens\&lt;id&gt;</c> est réécrit (option
    /// active) ou retiré (option coupée) ;</item>
    /// <item>un desktop.ini d'Algosafe altéré est remis ;</item>
    /// <item>un desktop.ini qui n'est pas d'Algosafe et déclare un gestionnaire (CLSID) n'est pas touché, mais signalé.</item>
    /// </list>
    /// Renvoie ce qui a été trouvé (null : rien d'anormal).
    /// </summary>
    public static string? Watch(FolderLink link)
    {
        if (link.FolderId is not { } id || !Directory.Exists(link.SharePath)) return null;
        var ini = Path.Combine(link.SharePath, "desktop.ini");
        var lnk = Path.Combine(link.SharePath, LinkFileName);
        var iniText = File.Exists(ini) ? FolderIcon.ReadIni(ini) : null;
        bool ours = iniText?.StartsWith(FolderIcon.Marker, StringComparison.Ordinal) == true;
        if (iniText is not null && !ours && HandlerLine().IsMatch(iniText))
            return Algosafe.Core.Text.Lang.T("le desktop.ini du dossier du partage a été remplacé hors d'Algosafe et déclare un gestionnaire de l'Explorateur : "
                + "il peut rediriger le dossier ailleurs. Algosafe ne l'a pas modifié ; faites-le vérifier par un administrateur.",
                "the desktop.ini of the share folder was replaced outside Algosafe and declares an Explorer handler: it may redirect the folder elsewhere. "
                + "Algosafe did not change it; have an administrator check it.");
        if (File.Exists(lnk) && !LinkIsSafe(lnk, id))
        {
            File.SetAttributes(lnk, FileAttributes.Normal);
            if (Enabled && (ours || iniText is null))
            {
                WriteLink(lnk, TargetReference(id));
                File.SetAttributes(lnk, FileAttributes.Hidden);
                return Algosafe.Core.Text.Lang.T("le raccourci target.lnk du dossier du partage menait ailleurs que vers ce dossier : il a été réécrit.",
                    "the target.lnk shortcut of the share folder led somewhere other than this folder: it was rewritten.");
            }
            File.Delete(lnk);
            return Algosafe.Core.Text.Lang.T("le raccourci target.lnk du dossier du partage menait ailleurs que vers ce dossier : il a été retiré.",
                "the target.lnk shortcut of the share folder led somewhere other than this folder: it was removed.");
        }
        if (ours && IsRedirectIni(iniText!) && iniText != DesktopIni())
        {
            if (Enabled) FolderIcon.Apply(link.SharePath, DesktopIni());
            else RemoveFromShare(link.SharePath);
            return Algosafe.Core.Text.Lang.T("le desktop.ini du dossier du partage avait été modifié : il a été remis.",
                "the desktop.ini of the share folder had been changed: it was put back.");
        }
        return null;
    }

    /// <summary>Le raccourci mène-t-il bien à la jonction locale de ce dossier (et à rien d'autre) ?</summary>
    internal static bool LinkIsSafe(string lnk, Guid folderId)
    {
        if (!string.Equals(ReadRawTarget(lnk), TargetReference(folderId), StringComparison.OrdinalIgnoreCase)) return false;
        string target;
        try { target = ResolveTarget(lnk, resolve: false); }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException) { return false; }
        return IsJunctionPath(target, folderId);
    }

    /// <summary>Chemin local (pas réseau) qui se termine par <c>\Algosafe\liens\&lt;id&gt;</c>.</summary>
    internal static bool IsJunctionPath(string target, Guid folderId) =>
        !target.StartsWith(@"\\", StringComparison.Ordinal) && target.Length > 2 && target[1] == ':'
        && target.TrimEnd('\\').EndsWith(@"\Algosafe\liens\" + folderId, StringComparison.OrdinalIgnoreCase)
        && !target.Contains(@"\..\", StringComparison.Ordinal);

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*(CLSID2?|UICLSID|ShellExtension)\s*=", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex HandlerLine();

    // ---------- Création d'une jonction (sans droit administrateur) ----------

    private static void CreateJunction(string junction, string target)
    {
        Directory.CreateDirectory(junction);
        try
        {
            using var handle = CreateFileW(junction, 0x40000000 /* GENERIC_WRITE */, 0, IntPtr.Zero, 3 /* OPEN_EXISTING */,
                0x02000000 | 0x00200000 /* BACKUP_SEMANTICS | OPEN_REPARSE_POINT */, IntPtr.Zero);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            var substitute = Encoding.Unicode.GetBytes(@"\??\" + target + "\\");
            var print = Encoding.Unicode.GetBytes(target);
            var pathBuffer = new byte[substitute.Length + 2 + print.Length + 2];
            substitute.CopyTo(pathBuffer, 0);
            print.CopyTo(pathBuffer, substitute.Length + 2);
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(0xA0000003u);                                // IO_REPARSE_TAG_MOUNT_POINT
            w.Write((ushort)(8 + pathBuffer.Length));            // ReparseDataLength
            w.Write((ushort)0);
            w.Write((ushort)0); w.Write((ushort)substitute.Length);
            w.Write((ushort)(substitute.Length + 2)); w.Write((ushort)print.Length);
            w.Write(pathBuffer);
            var buffer = ms.ToArray();
            if (!DeviceIoControl(handle, 0x000900A4 /* FSCTL_SET_REPARSE_POINT */, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch { try { Directory.Delete(junction); } catch (IOException) { } throw; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] inBuffer, int inSize, IntPtr outBuffer, int outSize, out int returned, IntPtr overlapped);
}
