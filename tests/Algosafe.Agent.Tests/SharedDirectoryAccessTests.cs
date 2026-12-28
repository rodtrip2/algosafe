using System.Security.AccessControl;
using System.Security.Principal;
using Algosafe.Core.Files;
using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;

namespace Algosafe.Agent.Tests;

/// <summary>Ouverture à tous de l'annuaire et des dossiers techniques du parc (CI Windows).</summary>
public class SharedDirectoryAccessTests
{
    private const string AuthenticatedUsers = "S-1-5-11";

    /// <summary>Dossier du partage réservé à la personne courante, avec des réglages de parc et un dossier de données.</summary>
    private static string PrivateParent()
    {
        var parent = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "algosafe-ouvert-" + Guid.NewGuid().ToString("N")[..8]));
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        parent.SetAccessControl(security);
        parent.CreateSubdirectory(FleetDirectory.DefaultName);
        parent.CreateSubdirectory("Donnees");
        return parent.FullName;
    }

    private static string Updates(string parent) => Path.Combine(parent, "algosafe", "mises-a-jour");

    private static List<FileSystemAccessRule> RulesForAll(FileSystemSecurity security) =>
        security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Where(r => r.IdentityReference.Value == AuthenticatedUsers).ToList();

    [Fact]
    public void TechnicalFoldersAreOpenedAndNothingElse()
    {
        if (!OperatingSystem.IsWindows()) return;
        var parent = PrivateParent();
        string directory = Path.Combine(parent, TechnicalFolders.Directory), fleet = Path.Combine(parent, FleetDirectory.DefaultName);
        Assert.Equal(SharedAccess.Missing, SharedDirectoryAccess.StateOf(directory));
        Assert.Equal(SharedAccess.Closed, SharedDirectoryAccess.StateOf(fleet));

        var results = SharedDirectoryAccess.Open(parent, Updates(parent));
        Assert.Equal(4, results.Count); // annuaire, fiches de présence, réglages du parc, mises à jour (pas de liste des services ici)
        Assert.All(results, r => Assert.Equal((SharedAccess.Open, (string?)null), (r.State, r.Error)));
        Assert.True(Directory.Exists(Path.Combine(directory, CertificateStore.FolderName)));
        Assert.Empty(RulesForAll(new DirectoryInfo(parent).GetAccessControl()));
        Assert.Empty(RulesForAll(new DirectoryInfo(Path.Combine(parent, "Donnees")).GetAccessControl()));

        // Fichier d'un collègue : lisible par tous, modifiable par personne d'autre ; réglages du parc : aucun dépôt.
        var record = Path.Combine(directory, "S-1-5-21-7-7-7-1.json");
        File.WriteAllText(record, "{}");
        var onFile = RulesForAll(new FileInfo(record).GetAccessControl()).Aggregate((FileSystemRights)0, (all, r) => all | r.FileSystemRights);
        Assert.Equal(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize, onFile);
        foreach (var readOnly in new[] { fleet, Updates(parent) })
            Assert.DoesNotContain(RulesForAll(new DirectoryInfo(readOnly).GetAccessControl()), r => r.FileSystemRights.HasFlag(FileSystemRights.CreateFiles));
        Assert.Empty(RulesForAll(new DirectoryInfo(Path.Combine(parent, "algosafe")).GetAccessControl()));

        // Relancer n'ajoute rien.
        var before = new DirectoryInfo(directory).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        SharedDirectoryAccess.Open(parent, Updates(parent));
        Assert.Equal(before, new DirectoryInfo(directory).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access));
        Directory.Delete(parent, recursive: true);
    }

    [Fact]
    public void AnExistingDenyIsReportedAndKept()
    {
        if (!OperatingSystem.IsWindows()) return;
        var parent = PrivateParent();
        var fleet = new DirectoryInfo(Path.Combine(parent, FleetDirectory.DefaultName));
        var security = fleet.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-32-545"), FileSystemRights.CreateFiles, AccessControlType.Deny));
        fleet.SetAccessControl(security);

        var result = SharedDirectoryAccess.Open(parent, Updates(parent)).Single(r => r.Path == fleet.FullName);
        Assert.Equal(SharedAccess.Closed, result.State);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void ALinkInPlaceOfTheDirectoryIsNotFollowed()
    {
        if (!OperatingSystem.IsWindows()) return;
        var parent = PrivateParent();
        var target = Path.Combine(parent, "Donnees");
        try { Directory.CreateSymbolicLink(Path.Combine(parent, TechnicalFolders.Directory), target); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; } // compte sans le droit de créer un lien

        var result = SharedDirectoryAccess.Open(parent, Updates(parent)).Single(r => Path.GetFileName(r.Path) == TechnicalFolders.Directory);
        Assert.Equal(SharedAccess.Closed, result.State);
        Assert.Empty(RulesForAll(new DirectoryInfo(target).GetAccessControl()));
        Assert.Empty(Directory.GetDirectories(target));
    }

    [Fact]
    public void APcWithoutAnyFolderUsesTheDirectoryBesideTheFleet()
    {
        if (!OperatingSystem.IsWindows()) return;
        var parent = Path.Combine(Path.GetTempPath(), "algosafe-parc");
        var config = new AgentConfig { Fleet = Path.Combine(parent, FleetDirectory.DefaultName) };
        Assert.Equal(Path.Combine(parent, TechnicalFolders.Directory), FleetService.Identities(config)?.Directory);
        Assert.Null(FleetService.Identities(new AgentConfig()));
    }

    [Fact]
    public void UpdatesAreFoundBesideTheFleetWhenThereAreNoneBesideTheFolder()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "algosafe-maj-" + Guid.NewGuid().ToString("N")[..8]);
        string service = Path.Combine(root, "Service"), common = Path.Combine(root, "Commun");
        var config = new AgentConfig { Fleet = Path.Combine(common, FleetDirectory.DefaultName) };
        Assert.Equal("", UpdateService.DirFor(new AgentConfig()));
        Assert.Equal(Updates(common), UpdateService.DirFor(config)); // aucun dossier relié
        config.Folders.Add(new FolderLink(Path.Combine(service, "Dossier"), "Dossier"));
        Assert.Equal(Updates(service), UpdateService.DirFor(config));
        Directory.CreateDirectory(Updates(common));
        Assert.Equal(Updates(common), UpdateService.DirFor(config));
        Directory.CreateDirectory(Updates(service));
        Assert.Equal(Updates(service), UpdateService.DirFor(config)); // celui du dossier passe d'abord
        Directory.Delete(root, recursive: true);
    }

    /// <summary>0.54.0 : annuaire et parc déplacés par l'installateur, puis suivis par un poste.</summary>
    [Fact]
    public void AMovedFleetKeepsItsWritersAndIsFollowedByAPc()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string installer = "S-1-5-21-7-7-7-810", manager = "S-1-5-21-7-7-7-811", member = "S-1-5-21-7-7-7-812";
        var root = Path.Combine(Path.GetTempPath(), "algosafe-deplace-" + Guid.NewGuid().ToString("N")[..8]);
        string from = Path.Combine(root, "Service"), to = Path.Combine(root, "Commun");
        Directory.CreateDirectory(to);
        using var key = SigningKey.Generate();
        var pins = new PinStore(Path.Combine(root, "epingles"));
        var fleet = FleetDirectory.Create(Path.Combine(from, FleetDirectory.DefaultName), FleetRules.Create(key, installer, "Installateur"), pins);
        var annuaire = Directory.CreateDirectory(Path.Combine(from, TechnicalFolders.Directory)).FullName;
        File.WriteAllText(Path.Combine(annuaire, member + ".json"), "{}");
        Directory.CreateDirectory(Updates(from));
        var parc = new DirectoryInfo(fleet.Path);
        var security = parc.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(manager), FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        parc.SetAccessControl(security);

        var failed = new List<string>();
        FleetMove.Run(fleet, to, key, installer, (a, b) =>
        {
            failed.AddRange(SharedDirectoryAccess.KeepWriters(a, b));
            failed.AddRange(SharedDirectoryAccess.Open(b, Updates(b)).Where(r => r.State != SharedAccess.Open).Select(r => r.Path));
        }, SharedDirectoryAccess.GrantHolder);
        Assert.Empty(failed);
        bool CanModify(FileSystemSecurity s, string sid) => s.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Any(r => r.IdentityReference.Value == sid && r.FileSystemRights.HasFlag(FileSystemRights.Modify));
        Assert.True(CanModify(new DirectoryInfo(Path.Combine(to, FleetDirectory.DefaultName)).GetAccessControl(), manager));
        Assert.True(CanModify(new FileInfo(Path.Combine(to, TechnicalFolders.Directory, member + ".json")).GetAccessControl(), member));

        // Poste avec un dossier relié resté près de l'ancien emplacement : tout suit, sauf le dossier lui-même.
        var link = new FolderLink(Path.Combine(from, "Dossier"), "Dossier") { Directory = annuaire };
        var config = new AgentConfig { Folders = [link], Fleet = fleet.Path, LastDirectory = annuaire };
        var log = new List<string>();
        Assert.True(FleetService.FollowMove(config, log.Add, pins), string.Join("\n", log));
        Assert.Equal(Path.Combine(to, TechnicalFolders.Directory), link.Directory);
        Assert.Equal(link.Directory, config.LastDirectory);
        Assert.Equal(Path.Combine(to, FleetDirectory.DefaultName), config.Fleet);
        Assert.Equal(Updates(to), UpdateService.DirFor(config));
        Assert.Equal(from, config.FleetMovedFrom);
        Assert.Equal(Path.Combine(from, "Dossier"), link.SharePath);
        Assert.False(FleetService.FollowMove(config, log.Add, pins)); // plus rien à suivre

        // Installation pour tous les comptes : l'emplacement suivi n'est pas remis à l'ancien.
        Assert.Empty(MachineInstall.CheckPins(config, pins, ["--parc", fleet.Path, "--parc-empreinte", fleet.Fingerprint], log.Add));
        Assert.Equal(Path.Combine(to, FleetDirectory.DefaultName), config.Fleet);

        // Un poste resté à l'ancien endroit est compté, puis disparaît du compte une fois passé.
        var late = new PresenceRecord(1, Presence.IdFor(member, "PC1"), "0.54.0", fleet.Fingerprint, [], DateTimeOffset.UtcNow);
        var moved = FleetDirectory.LoadPinned(config.Fleet!, pins)!;
        Presence.Publish(from, late);
        Assert.Equal(1, FleetService.NotMovedYet(config, moved));
        Presence.Publish(to, late);
        Assert.Equal(0, FleetService.NotMovedYet(config, moved));
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void CommandsForTheServerAdministrator()
    {
        var lines = SharedDirectoryAccess.Commands([@"\\srv\p\.algosafe-parc"]);
        Assert.Equal(@"icacls ""\\srv\p\.algosafe-parc"" /grant ""*S-1-5-11:(OI)(CI)(RX)""", lines);
    }
}
