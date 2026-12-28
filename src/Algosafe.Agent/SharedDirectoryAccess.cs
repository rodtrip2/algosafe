using System.Security.AccessControl;
using System.Security.Principal;
using Algosafe.Core.Files;
using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Services;

namespace Algosafe.Agent;

/// <summary>Un dossier technique du parc est-il accessible à tous les comptes ?</summary>
internal enum SharedAccess { Missing, Open, Closed, Unreadable }

/// <summary>Résultat de l'ouverture d'un dossier technique : ce qui a échoué, s'il y a lieu.</summary>
internal sealed record SharedAccessResult(string Path, SharedAccess State, string? Error);

/// <summary>
/// Droits NTFS des dossiers techniques placés à côté des réglages du parc (0.52.0). Un poste ne peut suivre le parc,
/// déposer sa fiche de présence et inscrire son identité dans l'annuaire que si son compte y a accès : quand ces dossiers
/// sont créés dans un dossier réservé à un service, les postes des autres restent invisibles pour l'installateur.
/// L'installateur peut les ouvrir à tous les comptes authentifiés, dans la limite de ses propres droits (il faut être
/// propriétaire du dossier ou pouvoir changer ses autorisations). Les droits déjà en place sont gardés, et les dossiers de
/// données ne sont jamais touchés. L'annuaire et les fiches sont en dépôt : chacun lit, et ajoute ou remplace SES fichiers.
/// </summary>
internal static class SharedDirectoryAccess
{
    private const string AuthenticatedUsers = "S-1-5-11", CreatorOwner = "S-1-3-0", Everyone = "S-1-1-0", Users = "S-1-5-32-545";
    private const InheritanceFlags Everything = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    /// <summary>Dossiers où chaque compte dépose ses propres fichiers.</summary>
    private static bool IsDeposit(string path) =>
        Path.GetFileName(path) is TechnicalFolders.Directory or Presence.DirectoryName;

    /// <summary>
    /// Dossiers concernés dans <paramref name="parent"/> (la liste des services seulement si elle s'y trouve), et le dossier
    /// des mises à jour <paramref name="updates"/> où l'installateur dépose les versions (0.52.1), en lecture seule pour tous.
    /// </summary>
    public static IReadOnlyList<string> Folders(string parent, string updates)
    {
        var services = Path.Combine(parent, ServiceDirectory.DefaultName);
        return [Path.Combine(parent, TechnicalFolders.Directory), Path.Combine(parent, Presence.DirectoryName),
                Path.Combine(parent, FleetDirectory.DefaultName), .. updates == "" ? [] : new[] { updates }, .. Directory.Exists(services) ? new[] { services } : []];
    }

    public static SharedAccess StateOf(string path)
    {
        try
        {
            var dir = new DirectoryInfo(path);
            if (!dir.Exists) return SharedAccess.Missing;
            return IsOpen(dir.GetAccessControl(AccessControlSections.Access), IsDeposit(path)) ? SharedAccess.Open : SharedAccess.Closed;
        }
        catch (Exception e) when (IsAccessError(e)) { return SharedAccess.Unreadable; }
    }

    /// <summary>
    /// Droits suffisants pour tous d'après les groupes généraux (utilisateurs authentifiés, tout le monde, utilisateurs,
    /// utilisateurs du domaine). Des droits donnés par d'autres groupes ne sont pas reconnus : le doute compte comme fermé.
    /// </summary>
    private static bool IsOpen(DirectorySecurity security, bool deposit)
    {
        var broad = new HashSet<string> { AuthenticatedUsers, Everyone, Users };
        using (var me = WindowsIdentity.GetCurrent())
            if (me.User?.AccountDomainSid is { } domain) broad.Add(domain.Value + "-513");
        FileSystemRights folder = 0, files = 0, denied = 0, owners = 0;
        foreach (var rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>())
        {
            var sid = rule.IdentityReference.Value;
            bool allow = rule.AccessControlType == AccessControlType.Allow, onFiles = rule.InheritanceFlags.HasFlag(InheritanceFlags.ObjectInherit);
            if (sid == CreatorOwner && allow && onFiles) owners |= rule.FileSystemRights;
            if (!broad.Contains(sid)) continue;
            if (!allow) { denied |= rule.FileSystemRights; continue; }
            if (!rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)) folder |= rule.FileSystemRights;
            if (onFiles) files |= rule.FileSystemRights;
        }
        const FileSystemRights read = FileSystemRights.ReadAndExecute;
        if ((denied & (read | FileSystemRights.CreateFiles)) != 0) return false;
        if ((folder & read) != read || (files & read) != read) return false;
        return !deposit || (folder.HasFlag(FileSystemRights.CreateFiles) && (files | owners).HasFlag(FileSystemRights.Modify));
    }

    /// <summary>
    /// Ouvre à tous les dossiers techniques de <paramref name="parent"/>. L'annuaire, le dossier des fiches et celui des mises
    /// à jour sont créés s'ils manquent. Un dossier déjà ouvert n'est pas modifié ; l'échec de l'un n'empêche pas les autres.
    /// </summary>
    public static IReadOnlyList<SharedAccessResult> Open(string parent, string updates) =>
        Folders(parent, updates).Select(p => OpenOne(p, create: IsDeposit(p) || p == updates)).ToList();

    private static SharedAccessResult OpenOne(string path, bool create)
    {
        try
        {
            var dir = new DirectoryInfo(path);
            if (!dir.Exists)
            {
                if (!create) return new(path, SharedAccess.Missing, null);
                dir.Create();
                dir.Refresh();
            }
            // Un lien glissé à la place du dossier ferait ouvrir à tous un tout autre dossier.
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return new(path, SharedAccess.Closed, Core.Text.Lang.T("ce dossier est un lien vers un autre emplacement : droits non modifiés", "this folder is a link to another location: permissions not changed"));
            // Créé d'avance : un responsable qui certifie y dépose des fichiers, sans pouvoir créer de dossier dans l'annuaire.
            if (Path.GetFileName(path) == TechnicalFolders.Directory) dir.CreateSubdirectory(CertificateStore.FolderName);
            if (StateOf(path) == SharedAccess.Open) return new(path, SharedAccess.Open, null);

            var security = dir.GetAccessControl(AccessControlSections.Access);
            var all = new SecurityIdentifier(AuthenticatedUsers);
            security.AddAccessRule(new FileSystemAccessRule(all, FileSystemRights.ReadAndExecute, Everything, PropagationFlags.None, AccessControlType.Allow));
            if (IsDeposit(path))
            {
                // Sur les dossiers seulement (pas les fichiers) : ajouter un fichier, sans pouvoir modifier ceux des autres.
                security.AddAccessRule(new FileSystemAccessRule(all, FileSystemRights.CreateFiles, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
                security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(CreatorOwner), FileSystemRights.Modify, Everything, PropagationFlags.InheritOnly, AccessControlType.Allow));
            }
            dir.SetAccessControl(security);
            var state = StateOf(path);
            return new(path, state, state == SharedAccess.Open ? null : Core.Text.Lang.T("un refus déjà en place l'emporte", "an existing deny takes precedence"));
        }
        catch (Exception e) when (IsAccessError(e)) { return new(path, SharedAccess.Closed, e.Message); }
    }

    /// <summary>
    /// Déplacement de l'annuaire et du parc (0.54.0) : les comptes qui pouvaient écrire dans la liste des services, les réglages
    /// du parc et les mises à jour (responsables, autres installateurs) le peuvent aussi dans la copie, dont l'installateur
    /// est propriétaire. L'annuaire n'est pas concerné : chacun n'y écrit que sa fiche. Renvoie les dossiers non réglés.
    /// </summary>
    public static IReadOnlyList<string> KeepWriters(string oldParent, string newParent)
    {
        var failed = new List<string>();
        foreach (var name in FleetMove.Folders(oldParent).Where(n => n != TechnicalFolders.Directory))
        {
            try
            {
                var from = new DirectoryInfo(Path.Combine(oldParent, name)).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
                var to = new DirectoryInfo(Path.Combine(newParent, name));
                var security = to.GetAccessControl(AccessControlSections.Access);
                foreach (var rule in from.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>())
                    if (!(rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly) && rule.InheritanceFlags == InheritanceFlags.None))
                        security.AddAccessRule(new FileSystemAccessRule(rule.IdentityReference, Specific(rule.FileSystemRights), rule.InheritanceFlags, rule.PropagationFlags, rule.AccessControlType));
                if (from.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner && owner.IsAccountSid())
                    security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.Modify, Everything, PropagationFlags.None, AccessControlType.Allow));
                to.SetAccessControl(security);
            }
            catch (Exception e) when (IsAccessError(e) || e is PrivilegeNotHeldException) { failed.Add(name); }
        }
        return failed;
    }

    /// <summary>Droits « génériques » hérités de certains dossiers, que .NET refuse de réécrire tels quels.</summary>
    private static FileSystemRights Specific(FileSystemRights rights)
    {
        uint bits = (uint)rights;
        if ((bits & 0x10000000) != 0) return FileSystemRights.FullControl;
        var specific = (FileSystemRights)(bits & (uint)FileSystemRights.FullControl);
        if ((bits & 0x40000000) != 0) specific |= FileSystemRights.Write;
        if ((bits & 0xA0000000) != 0) specific |= FileSystemRights.ReadAndExecute;
        return specific;
    }

    /// <summary>
    /// Fiche ou réglages personnels copiés dans l'annuaire déplacé : leur titulaire (le compte nommé par le fichier, sinon le
    /// propriétaire de l'original) peut les remplacer, alors que la copie appartient à l'installateur.
    /// </summary>
    public static void GrantHolder(string original, string copy)
    {
        if (!string.Equals(Path.GetFileName(Path.GetDirectoryName(copy)), TechnicalFolders.Directory, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var name = Path.GetFileNameWithoutExtension(copy);
            var holder = name.StartsWith("S-1-", StringComparison.Ordinal) ? name : IdentityFileAcl.OwnerOf(original);
            if (holder is null || new SecurityIdentifier(holder) is not { } sid || !sid.IsAccountSid()) return;
            var file = new FileInfo(copy);
            var security = file.GetAccessControl(AccessControlSections.Access);
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.Modify, AccessControlType.Allow));
            file.SetAccessControl(security);
        }
        catch (Exception e) when (IsAccessError(e) || e is PrivilegeNotHeldException) { Program.Log($"[Parc] Droits du titulaire non posés sur {copy} : {e.Message}"); }
    }

    /// <summary>Commandes équivalentes, à transmettre au propriétaire du dossier ou à l'administrateur du serveur.</summary>
    public static string Commands(IEnumerable<string> paths) => string.Join(Environment.NewLine, paths.Select(p =>
        $"icacls \"{p}\" /grant \"*{AuthenticatedUsers}:(OI)(CI)(RX)\""
        + (IsDeposit(p) ? $" \"*{AuthenticatedUsers}:(CI)(WD)\" \"*{CreatorOwner}:(OI)(CI)(IO)(M)\"" : "")));

    private static bool IsAccessError(Exception e) =>
        e is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ArgumentException;
}
