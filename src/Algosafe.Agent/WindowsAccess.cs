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

    private const uint ShareRead = 1, ShareAll = 7;

    /// <summary>Les droits nécessaires sont-ils accordés ? Un fichier ouvert ailleurs n'est pas un défaut de droits.</summary>
    public bool IsAllowed(AccessItem item) => Check(item) != AccessState.Denied;

    public AccessState Check(AccessItem item)
    {
        if (item.Kind == AccessItemKind.Directory) return Open(item.PhysicalPath, ReadData, ShareAll);
        // Pour un dossier, les mêmes bits signifient : lister, créer un fichier, créer un sous-dossier.
        if (item.Kind == AccessItemKind.Root) return Open(item.PhysicalPath, ReadData | WriteData | AppendData, ShareAll);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(item.PhysicalPath); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return AccessState.Allowed; } // disparu entre-temps
        catch (UnauthorizedAccessException) { return AccessState.Denied; }
        // L'attribut « lecture seule » n'est pas un défaut de droits (Algosafe le retire avant d'effacer l'original), mais
        // Windows refuse d'ouvrir un tel fichier en écriture : on demande le droit de changer ses attributs à la place.
        bool marked = (attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0;
        var state = Open(item.PhysicalPath, ReadData | Delete | (marked ? WriteAttributes : 0) | (attributes.HasFlag(FileAttributes.ReadOnly) ? 0 : WriteData), ShareRead);
        // Ouvert ailleurs : gênant seulement si le lire sans que personne n'y écrive, puis l'effacer, est refusé (ce que fait
        // SecureFolder.EncryptPlainFile). Un programme qui laisse les autres lire et supprimer n'empêche rien.
        return state == AccessState.InUse ? Open(item.PhysicalPath, ReadData | Delete, ShareRead) : state;
    }

    public bool CanChangeRights(AccessItem item) => Open(item.PhysicalPath, ReadControl | WriteDac, ShareAll) != AccessState.Denied;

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
    /// Réponse de Windows à une ouverture avec ces droits. Les droits sont vérifiés avant le partage du fichier : « ouvert
    /// ailleurs » veut donc dire que les droits suffisent. Une panne du réseau lève une exception.
    /// </summary>
    private static AccessState Open(string path, uint access, uint share)
    {
        using var handle = CreateFileW(Extended(path), access, share, IntPtr.Zero, 3 /* OPEN_EXISTING */,
            0x02000000 | 0x00100000 /* FILE_FLAG_BACKUP_SEMANTICS (dossiers) | FILE_FLAG_OPEN_NO_RECALL */, IntPtr.Zero);
        if (!handle.IsInvalid) return AccessState.Allowed;
        int error = Marshal.GetLastPInvokeError();
        return error switch
        {
            5 => AccessState.Denied, // ERROR_ACCESS_DENIED
            2 or 3 => AccessState.Allowed, // disparu entre-temps
            32 or 33 => AccessState.InUse,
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
