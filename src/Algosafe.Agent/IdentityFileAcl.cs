using System.Security.AccessControl;
using System.Security.Principal;

namespace Algosafe.Agent;

/// <summary>
/// Droits NTFS de la fiche d'identité du compte dans l'annuaire du partage : son propriétaire (le compte qui l'a déposée)
/// et, à la création, le retrait du droit de la modifier pour les autres comptes. Les utilisateurs doivent pouvoir créer
/// leur fiche dans l'annuaire ; sans cette protection, chacun pourrait aussi réécrire celle d'un collègue.
/// </summary>
internal static class IdentityFileAcl
{
    private static readonly SecurityIdentifier AuthenticatedUsers = new(WellKnownSidType.AuthenticatedUserSid, null);
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>SID du propriétaire du fichier (null s'il ne peut pas être lu).</summary>
    public static string? OwnerOf(string path)
    {
        try { return new FileInfo(path).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))?.Value; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PrivilegeNotHeldException or IdentityNotMappedException or SystemException) { return null; }
    }

    /// <summary>
    /// Fiche lisible par tous les comptes authentifiés, modifiable seulement par son titulaire, le système et les
    /// administrateurs du serveur (droits hérités du dossier coupés). Sans le droit de changer les autorisations, rien n'est fait.
    /// </summary>
    public static void Harden(string path)
    {
        var me = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("SID du compte courant introuvable.");
        var file = new FileInfo(path);
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(LocalSystem, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(Administrators, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(AuthenticatedUsers, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        file.SetAccessControl(security);
    }
}
