using System.Security.AccessControl;
using System.Security.Principal;
using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Agent.Tests;

/// <summary>Droits NTFS réels vérifiés et corrigés avant de chiffrer (CI Windows).</summary>
public class WindowsAccessTests
{
    private static SecurityIdentifier Me => WindowsIdentity.GetCurrent().User!;
    private static readonly WindowsAccess Access = new();

    private static string NewFolder() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "algosafe-droits-" + Guid.NewGuid().ToString("N")[..8])).FullName;

    private static AccessItem NewFile(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, name);
        return new AccessItem(path, name, AccessItemKind.File);
    }

    /// <summary>Remplace les autorisations (héritage coupé) par ces seules règles.</summary>
    private static void SetRules(AccessItem item, params (SecurityIdentifier Who, FileSystemRights Rights, AccessControlType Type)[] rules)
    {
        FileSystemSecurity s = item.Kind == AccessItemKind.File ? new FileSecurity() : new DirectorySecurity();
        s.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var (who, rights, type) in rules) s.AddAccessRule(new FileSystemAccessRule(who, rights, type));
        if (s is DirectorySecurity d) new DirectoryInfo(item.PhysicalPath).SetAccessControl(d);
        else new FileInfo(item.PhysicalPath).SetAccessControl((FileSecurity)s);
    }

    private static string Sddl(AccessItem item) => new FileInfo(item.PhysicalPath).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);

    [Fact]
    public void OrdinaryReadOnlyAndOpenFilesAreNotRightsProblems()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = NewFolder();
        var plain = NewFile(dir, "normal.txt");
        var marked = NewFile(dir, "lecture-seule.txt");
        File.SetAttributes(marked.PhysicalPath, FileAttributes.ReadOnly);
        var open = NewFile(dir, "ouvert.txt");
        var written = File.GetLastWriteTimeUtc(plain.PhysicalPath);

        using (new FileStream(open.PhysicalPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            foreach (var item in new[] { plain, marked, open, new AccessItem(dir, "", AccessItemKind.Root) }) Assert.True(Access.IsAllowed(item), item.Name);

        Assert.True(Access.IsAllowed(new AccessItem(Path.Combine(dir, "disparu.txt"), "disparu.txt", AccessItemKind.File)));
        Assert.Equal("normal.txt", File.ReadAllText(plain.PhysicalPath)); // le contrôle n'écrit rien
        Assert.Equal(written, File.GetLastWriteTimeUtc(plain.PhysicalPath));
        Assert.True(File.GetAttributes(marked.PhysicalPath).HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    public void AFileIsInUseOnlyIfItCouldNotBeReplaced()
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = NewFile(NewFolder(), "budget.xlsx");
        AccessState While(FileAccess access, FileShare share)
        {
            using var other = new FileStream(file.PhysicalPath, FileMode.Open, access, share);
            return Access.Check(file);
        }
        Assert.Equal(AccessState.Allowed, Access.Check(file));
        Assert.Equal(AccessState.InUse, While(FileAccess.ReadWrite, FileShare.None));
        Assert.Equal(AccessState.InUse, While(FileAccess.ReadWrite, FileShare.Read)); // un tableur ouvert
        Assert.Equal(AccessState.InUse, While(FileAccess.Read, FileShare.Read)); // une visionneuse : l'effacement serait refusé
        Assert.Equal(AccessState.Allowed, While(FileAccess.Read, FileShare.Read | FileShare.Delete));
        Assert.Equal(AccessState.Allowed, Access.Check(file));
    }

    /// <summary>Un vrai programme tient le fichier, d'abord par son chemin local, puis par un chemin réseau.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheProgramHoldingAFileOnThisPcIsNamed(bool network)
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = NewFile(NewFolder(), "tenu.txt");
        var path = network ? @"\\localhost\" + file.PhysicalPath[0] + "$" + file.PhysicalPath[2..] : file.PhysicalPath;
        Assert.True(File.Exists(path));
        using var holder = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe",
            ["-NoProfile", "-Command", $"$f = [IO.File]::Open('{path}', 'Open', 'ReadWrite', 'None'); 'ok'; [Console]::In.ReadLine(); $f.Close()"])
            { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false })!;
        try
        {
            Assert.Equal("ok", holder.StandardOutput.ReadLine());
            Assert.Equal(AccessState.InUse, Access.Check(file with { PhysicalPath = path }));
            Assert.Contains("PowerShell", OpenDocuments.Holder(path) ?? "(inconnu)", StringComparison.OrdinalIgnoreCase);
        }
        finally { holder.StandardInput.Close(); if (!holder.WaitForExit(10_000)) holder.Kill(); }
    }

    [Theory]
    [InlineData("budget.xlsx - Excel", "budget.xlsx", true, true)]
    [InlineData("budget - Excel", "budget.xlsx", true, true)] // extensions masquées
    [InlineData("budget  -  Lecture seule - Excel", "budget.xlsx", true, true)]
    [InlineData("*notes.txt – Bloc-notes", "notes.txt", false, true)]
    [InlineData(@"C:\Partage\notes.txt - Notepad++", "notes.txt", false, true)]
    [InlineData("mon budget.xlsx - Excel", "budget.xlsx", true, false)]
    [InlineData("budget 2027.xlsx - Excel", "budget.xlsx", true, false)]
    [InlineData("budget - Messagerie", "budget.xlsx", false, false)]
    [InlineData("Excel", "budget.xlsx", true, false)]
    public void AWindowTitleDesignatesTheDocumentOrNot(string title, string file, bool office, bool expected) =>
        Assert.Equal(expected, OpenDocuments.Shows(title, file, office));

    [Fact]
    public void MissingRightsAreFoundAndGivenToThisAccountOnly()
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = NewFile(NewFolder(), "protégé.docx");
        var colleague = new SecurityIdentifier("S-1-5-32-546");
        SetRules(file, (Me, FileSystemRights.Read, AccessControlType.Allow), (colleague, FileSystemRights.Read, AccessControlType.Allow));
        Assert.False(Access.IsAllowed(file));
        Assert.True(Access.CanChangeRights(file)); // propriétaire

        Assert.True(Access.Grant(file, _ => { }));
        Assert.True(Access.IsAllowed(file));
        var others = new FileInfo(file.PhysicalPath).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Where(r => !r.IdentityReference.Equals(Me)).ToList();
        Assert.Equal(colleague, Assert.Single(others).IdentityReference);
        Assert.Equal(FileSystemRights.Read | FileSystemRights.Synchronize, others[0].FileSystemRights);
    }

    [Fact]
    public void AnExplicitDenyIsKeptAndTheOriginalRightsComeBack()
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = NewFile(NewFolder(), "refusé.docx");
        SetRules(file, (Me, FileSystemRights.Read, AccessControlType.Allow), (Me, FileSystemRights.WriteData, AccessControlType.Deny));
        var before = Sddl(file);
        Assert.False(Access.IsAllowed(file));
        Assert.False(Access.Grant(file, _ => { }));
        Assert.Equal(before, Sddl(file));
    }

    [Fact]
    public void RightsThatThisAccountCannotChangeAreNotOffered()
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = NewFile(NewFolder(), "autrui.docx");
        // « Droits du propriétaire » en lecture : retire au propriétaire le droit implicite de changer les autorisations.
        SetRules(file, (new SecurityIdentifier("S-1-3-4"), FileSystemRights.Read, AccessControlType.Allow), (Me, FileSystemRights.Read, AccessControlType.Allow));
        Assert.False(Access.IsAllowed(file));
        Assert.False(Access.CanChangeRights(file));
        Assert.False(Access.Grant(file, _ => { }));
    }

    [Fact]
    public void AnUnreadableSubfolderIsReportedThenOpenedOrLeftAside()
    {
        if (!OperatingSystem.IsWindows()) return;
        var share = NewFolder();
        NewFile(share, "a.txt");
        Directory.CreateDirectory(Path.Combine(share, "Fermé"));
        NewFile(Path.Combine(share, "Fermé"), "b.txt");
        var closed = new AccessItem(Path.Combine(share, "Fermé"), "Fermé", AccessItemKind.Directory);
        SetRules(closed, (Me, FileSystemRights.ReadPermissions, AccessControlType.Allow));

        var survey = FolderImport.Inspect(share);
        Assert.Equal(1, survey.Files);
        var issue = Assert.Single(WriteCheck.Run(WriteCheck.Items(share, survey.FilePaths, survey.Unreadable), Access).Denied);
        Assert.Equal((closed, true), (issue.Item, issue.CanFix));

        // Laissé de côté : le reste est chiffré, sans erreur.
        var owner = new InsecureSimulationProtector("S-1-5-21-7-7-7-900");
        var store = new IdentityStore(Path.Combine(NewFolder(), "annuaire"));
        store.Create(owner);
        using var ownerKey = store.OpenOwn(owner);
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var (genesis, ring) = FolderKeys.Create(owner, ownerKey, [new Algosafe.Core.Recovery.RecoveryPublicKey("Essai", rsa.ExportSubjectPublicKeyInfo())], "Essai");
        ring.Dispose();
        var journal = FolderJournal.Create(share, genesis);
        using var folder = new SecureFolder(share, journal, FolderKeys.Unlock(journal.Current, owner), store.OpenOwn(owner), owner.CurrentUserSid);
        var result = FolderImport.Run(folder, skip: new HashSet<string> { "Fermé" });
        Assert.Equal((1, 0, 1), (result.Encrypted, result.Failed.Count, result.Skipped));
        Assert.Equal("Fermé", Assert.Single(FolderImport.Run(folder).Failed).Path); // sans ce choix, il est signalé

        // Droits rendus : son contenu est trouvé puis chiffré.
        Assert.True(Access.Grant(closed, _ => { }));
        Assert.Equal(1, FolderImport.Run(folder).Encrypted);
        Assert.Equal(["Fermé/b.txt", "a.txt"], folder.List().Select(e => e.Name).Order(StringComparer.OrdinalIgnoreCase).Reverse().ToArray());
    }
}
