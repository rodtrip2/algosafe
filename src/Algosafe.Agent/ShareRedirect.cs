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
internal static class ShareRedirect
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

    /// <summary>Raccourci sans liste d'éléments ni LinkInfo : seulement la variable (diagnostic des essais).</summary>
    internal static byte[] BuildBareLink(string target)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(0x4C);
        w.Write(new Guid("00021401-0000-0000-C000-000000000046").ToByteArray());
        w.Write(0x00000200 | 0x00000080);
        w.Write(0x10);
        w.Write(0L); w.Write(0L); w.Write(0L);
        w.Write(0); w.Write(0); w.Write(1);
        w.Write((short)0); w.Write((short)0); w.Write(0); w.Write(0);
        w.Write(0x314);
        w.Write(unchecked((int)ExpSzSignature));
        var ansi = new byte[260]; Encoding.ASCII.GetBytes(target, 0, Math.Min(target.Length, 259), ansi, 0); w.Write(ansi);
        var unicode = new byte[520]; Encoding.Unicode.GetBytes(target, 0, Math.Min(target.Length, 259), unicode, 0); w.Write(unicode);
        w.Write(0);
        return ms.ToArray();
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
    /// confirmation à chaque ouverture du raccourci de dossier. On ajoute ce seul serveur aux sites intranet du compte
    /// (réglage par utilisateur). Sans effet si l'organisation impose les zones par stratégie de groupe.
    /// </summary>
    public static string? EnsureIntranet(string sharePath)
    {
        if (ServerOf(sharePath) is not { } host) return null;
        if (IPAddress.TryParse(host, out var ip))
        {
            if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return null;
            using var k = Registry.CurrentUser.CreateSubKey($@"{ZoneMap}\Ranges\{OwnRange}{host}");
            if (k.GetValue(":Range") as string == host && k.GetValue("file") is int z && z == 1) return null;
            k.SetValue(":Range", host);
            k.SetValue("file", 1, RegistryValueKind.DWord);
            return host;
        }
        if (!host.Contains('.')) return null; // nom court : déjà intranet
        using (var existing = Registry.CurrentUser.OpenSubKey($@"{ZoneMap}\Domains\{host}"))
            if (existing?.GetValue("file") is int) return null;
        using var d = Registry.CurrentUser.CreateSubKey($@"{ZoneMap}\Domains\{host}");
        d.SetValue("file", 1, RegistryValueKind.DWord);
        d.SetValue("AjouteParAlgosafe", 1, RegistryValueKind.DWord);
        return host;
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
            if (EnsureIntranet(link.SharePath) is { } host) log($"Serveur {host} ajouté aux sites intranet de ce compte (ouverture sans avertissement de Windows).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { log($"Dossier transparent ({link.SharePath}) : {ex.Message}"); }
    }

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
