using System.Security.AccessControl;
using System.Security.Principal;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Garde-fou du dossier local d'Algosafe quand plusieurs comptes Windows utilisent le même PC : chaque compte a ses
/// propres dossiers locaux (racines Cloud Files), qui ne doivent jamais se mélanger. Un dossier qui appartient à un autre
/// compte, placé dans le profil d'un autre compte ou dans un dossier synchronisé (OneDrive, autre racine Cloud Files,
/// lien) est refusé.
/// </summary>
internal static class LocalRootGuard
{
    private static readonly HashSet<string> NeutralOwners =
    [
        new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value,
        new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value,
        "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", // TrustedInstaller
    ];

    /// <summary>Problème de ce dossier local pour le compte courant, ou null s'il convient.</summary>
    public static string? Problem(string root) => Problem(root, WindowsIdentity.GetCurrent().User?.Value,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), OwnerOf, p => File.GetAttributes(p));

    /// <summary>Version testable : <paramref name="ownerOf"/> et <paramref name="attributesOf"/> lisent le disque.</summary>
    internal static string? Problem(string root, string? mySid, string myProfile, Func<string, string?> ownerOf, Func<string, FileAttributes> attributesOf)
    {
        var full = Path.GetFullPath(root).TrimEnd('\\');
        var profile = Path.GetFullPath(myProfile).TrimEnd('\\');
        if (Path.GetDirectoryName(profile) is { } profiles && Under(full, profiles) && !Under(full, profile))
            return T("Ce dossier est dans le profil d'un autre compte Windows de ce PC : chaque compte doit avoir son propre dossier local Algosafe.",
                     "This folder is in the profile of another Windows account of this PC: each account must have its own Algosafe local folder.");
        for (var dir = full; dir is not null && !string.Equals(dir, Path.GetPathRoot(dir)?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); dir = Path.GetDirectoryName(dir))
        {
            FileAttributes attributes;
            try { if (!Directory.Exists(dir)) continue; attributes = attributesOf(dir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                return T("Ce dossier est dans un dossier synchronisé (OneDrive, autre dossier Algosafe…) ou derrière un lien : choisissez un dossier ordinaire.",
                         "This folder is inside a synced folder (OneDrive, another Algosafe folder…) or behind a link: choose an ordinary folder.");
        }
        if (Directory.Exists(full) && mySid is not null && ownerOf(full) is { } owner && owner != mySid && !NeutralOwners.Contains(owner))
            return T($"Ce dossier appartient à un autre compte Windows ({People.Name(owner)}) : il sert peut-être déjà de dossier local Algosafe à ce compte. Choisissez-en un autre.",
                     $"This folder belongs to another Windows account ({People.Name(owner)}): it may already be that account's Algosafe local folder. Choose another one.");
        return null;
    }

    private static bool Under(string path, string parent) =>
        string.Equals(path, parent, StringComparison.OrdinalIgnoreCase) || path.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase);

    private static string? OwnerOf(string dir)
    {
        try { return new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))?.Value; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PrivilegeNotHeldException or IdentityNotMappedException or SystemException) { return null; }
    }
}
