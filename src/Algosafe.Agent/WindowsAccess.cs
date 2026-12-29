using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Algosafe.Core.Sync;
using Microsoft.Win32.SafeHandles;

namespace Algosafe.Agent;

/// <summary>
/// Droits réels du compte sur un élément du partage, demandés à Windows en ouvrant l'élément avec les droits nécessaires,
/// sans rien y écrire. Le serveur répond en tenant compte de tout (groupes, refus, héritage, droits du partage lui-même),
/// ce qu'une lecture de la liste d'autorisations ne permettrait pas.
/// </summary>
internal sealed class WindowsAccess : IAccessProbe
{
    private const uint ReadData = 0x1, WriteData = 0x2, AppendData = 0x4, WriteAttributes = 0x100, Delete = 0x10000, ReadControl = 0x20000, WriteDac = 0x40000;
    private const InheritanceFlags Everything = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    public bool IsAllowed(AccessItem item)
    {
        if (item.Kind == AccessItemKind.Directory) return CanOpen(item.PhysicalPath, ReadData);
        // Pour un dossier, les mêmes bits signifient : lister, créer un fichier, créer un sous-dossier.
        if (item.Kind == AccessItemKind.Root) return CanOpen(item.PhysicalPath, ReadData | WriteData | AppendData);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(item.PhysicalPath); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; } // disparu entre-temps
        catch (UnauthorizedAccessException) { return false; }
        // L'attribut « lecture seule » n'est pas un défaut de droits (Algosafe le retire avant d'effacer l'original), mais
        // Windows refuse d'ouvrir un tel fichier en écriture : on demande le droit de changer ses attributs à la place.
        bool marked = (attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0;
        return CanOpen(item.PhysicalPath, ReadData | Delete | (marked ? WriteAttributes : 0) | (attributes.HasFlag(FileAttributes.ReadOnly) ? 0 : WriteData));
    }

    public bool CanChangeRights(AccessItem item) => CanOpen(item.PhysicalPath, ReadControl | WriteDac);

    /// <summary>
    /// Donne au compte courant, et à lui seul, le droit « Modification » sur l'élément (et le contenu d'un dossier). Les
    /// droits des autres et les refus en place ne sont pas touchés. Si cela ne suffit pas (refus explicite, compte inconnu
    /// du serveur), les autorisations d'origine sont remises.
    /// </summary>
    public bool Grant(AccessItem item, Action<string> log)
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User is not { } me) return false;
            bool folder = item.Kind != AccessItemKind.File;
            FileSystemSecurity security = folder
                ? new DirectoryInfo(item.PhysicalPath).GetAccessControl(AccessControlSections.Access)
                : new FileInfo(item.PhysicalPath).GetAccessControl(AccessControlSections.Access);
            var before = security.GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            security.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.Modify, folder ? Everything : InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
            Save(item.PhysicalPath, security);
            if (IsAllowed(item)) return true;
            FileSystemSecurity original = folder ? new DirectorySecurity() : new FileSecurity();
            original.SetSecurityDescriptorSddlForm(before, AccessControlSections.Access);
            Save(item.PhysicalPath, original);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ArgumentException or PrivilegeNotHeldException)
        {
            log($"Droits non modifiés sur {FolderAgent.Names.Of(item.PhysicalPath)} : {ex.GetType().Name} (0x{ex.HResult:X8})");
            return false;
        }
    }

    private static void Save(string path, FileSystemSecurity security)
    {
        if (security is DirectorySecurity d) new DirectoryInfo(path).SetAccessControl(d);
        else new FileInfo(path).SetAccessControl((FileSecurity)security);
    }

    /// <summary>
    /// Vrai si Windows accorde ces droits. Un élément ouvert ailleurs compte comme accordé : les droits sont vérifiés avant
    /// le partage du fichier, et son chiffrement sera repris plus tard. Une panne du réseau lève une exception.
    /// </summary>
    private static bool CanOpen(string path, uint access)
    {
        using var handle = CreateFileW(Extended(path), access, 7 /* lecture, écriture et suppression partagées */, IntPtr.Zero, 3 /* OPEN_EXISTING */,
            0x02000000 | 0x00100000 /* FILE_FLAG_BACKUP_SEMANTICS (dossiers) | FILE_FLAG_OPEN_NO_RECALL */, IntPtr.Zero);
        if (!handle.IsInvalid) return true;
        int error = Marshal.GetLastPInvokeError();
        return error switch
        {
            5 => false, // ERROR_ACCESS_DENIED
            2 or 3 or 32 or 33 => true, // disparu entre-temps, ou ouvert ailleurs
            _ => throw new IOException($"{path} : {new Win32Exception(error).Message}", unchecked((int)0x80070000) | error),
        };
    }

    /// <summary>Chemins de plus de 260 caractères, fréquents sur un partage : forme « \\?\ ».</summary>
    private static string Extended(string path) =>
        path.EndsWith(':') ? path + '\\' // racine d'un lecteur : « D: » désignerait le volume
        : path.Length < 248 || path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
}
