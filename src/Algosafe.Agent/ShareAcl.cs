using System.Security.AccessControl;
using System.Security.Principal;
using Algosafe.Core.Keys;

namespace Algosafe.Agent;

/// <summary>
/// Droits NTFS en complément des signatures (décision du 25/11) : sur le dossier du partage, chaque lecteur reçoit un refus
/// explicite d'écrire et de supprimer. Un lecteur ne peut alors ni remplacer ni effacer un fichier chiffré, même si les droits
/// du serveur le lui permettent par un groupe. Seuls ces refus sont gérés : les autres droits (ceux du service informatique) ne sont pas touchés.
/// Il faut le droit de modifier les autorisations du dossier (le créateur l'a d'ordinaire) ; sinon, rien n'est fait.
/// </summary>
internal static class ShareAcl
{
    public const FileSystemRights DeniedToReaders =
        FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes |
        FileSystemRights.WriteAttributes | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles;

    private const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    /// <summary>
    /// Pose les refus pour les lecteurs actuels, retire ceux des anciens lecteurs. Renvoie (ajoutés, retirés).
    /// Les membres sans domaine (« K-… ») n'ont pas de compte Windows sur le serveur : seules leurs signatures comptent.
    /// </summary>
    public static (int Added, int Removed) Apply(string folder, FolderKeyRecord current, IEnumerable<string> everyMember)
    {
        var dir = new DirectoryInfo(folder);
        var security = dir.GetAccessControl(AccessControlSections.Access);
        var readers = current.Members.Where(m => m.Role == Role.Reader && !OffDomainIdentity.IsKeyId(m.Sid)).Select(m => m.Sid).ToHashSet();
        var ours = security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(r => r.AccessControlType == AccessControlType.Deny && r.FileSystemRights == DeniedToReaders && r.InheritanceFlags == Inherit)
            .ToList();
        int added = 0, removed = 0;
        foreach (var sid in readers.Where(s => !ours.Any(r => r.IdentityReference.Value == s)))
        {
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), DeniedToReaders, Inherit, PropagationFlags.None, AccessControlType.Deny));
            added++;
        }
        var members = everyMember.ToHashSet();
        foreach (var rule in ours.Where(r => !readers.Contains(r.IdentityReference.Value) && members.Contains(r.IdentityReference.Value)))
        {
            security.RemoveAccessRuleSpecific(rule);
            removed++;
        }
        if (added + removed > 0) dir.SetAccessControl(security);
        return (added, removed);
    }

    /// <summary>SID ayant un refus d'écriture posé par Algosafe sur ce dossier.</summary>
    public static IReadOnlyList<string> DeniedSids(string folder) =>
        new DirectoryInfo(folder).GetAccessControl(AccessControlSections.Access)
            .GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Where(r => r.AccessControlType == AccessControlType.Deny && r.FileSystemRights == DeniedToReaders)
            .Select(r => r.IdentityReference.Value).ToList();
}
