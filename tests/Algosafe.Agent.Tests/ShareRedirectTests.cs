namespace Algosafe.Agent.Tests;

/// <summary>Dossier du partage « transparent » : jonction locale, raccourci de dossier, zone intranet (CI Windows).</summary>
public class ShareRedirectTests
{
    private static string TempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Clean(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        File.SetAttributes(dir, FileAttributes.Directory);
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void JunctionPointsToTheLocalCopyAndIsRetargeted()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = TempDir("algosafe-jonction-");
        try
        {
            var first = Directory.CreateDirectory(Path.Combine(root, "copie 1")).FullName;
            var second = Directory.CreateDirectory(Path.Combine(root, "copie 2")).FullName;
            File.WriteAllText(Path.Combine(first, "essai.txt"), "un");
            File.WriteAllText(Path.Combine(second, "essai.txt"), "deux");
            var junction = Path.Combine(root, "liens", Guid.NewGuid().ToString());

            ShareRedirect.EnsureJunction(junction, first);
            Assert.True(new DirectoryInfo(junction).Attributes.HasFlag(FileAttributes.ReparsePoint));
            Assert.Equal("un", File.ReadAllText(Path.Combine(junction, "essai.txt")));
            ShareRedirect.EnsureJunction(junction, first); // déjà en place

            ShareRedirect.EnsureJunction(junction, second);
            Assert.Equal("deux", File.ReadAllText(Path.Combine(junction, "essai.txt")));
            Assert.True(File.Exists(Path.Combine(first, "essai.txt"))); // l'ancienne cible n'est pas touchée

            Directory.Delete(junction);
            Assert.True(File.Exists(Path.Combine(second, "essai.txt")));
        }
        finally { Directory.Delete(root, recursive: true); } // une jonction est supprimée sans suivre sa cible
    }

    [Fact]
    public void LinkKeepsTheVariableAndResolvesForWhoeverOpensIt()
    {
        if (!OperatingSystem.IsWindows()) return;
        // Une variable propre à l'essai joue le rôle de %LOCALAPPDATA% : sa valeur change entre l'écriture et la lecture,
        // comme d'un compte à l'autre.
        const string variable = "ALGOSAFE_ESSAI_LIEN";
        var writer = TempDir("algosafe-compte-a-");
        var reader = TempDir("algosafe-compte-b-");
        var dir = TempDir("algosafe-lnk-");
        try
        {
            var lnk = Path.Combine(dir, "target.lnk");
            Environment.SetEnvironmentVariable(variable, writer);
            ShareRedirect.WriteLink(lnk, $"%{variable}%");
            Assert.Equal($"%{variable}%", ShareRedirect.ReadRawTarget(lnk));
            Assert.DoesNotContain(Path.GetFileName(writer), ShareRedirect.ReadRawTarget(lnk)!);

            Environment.SetEnvironmentVariable(variable, reader);
            // Windows développe la variable pour le compte qui ouvre (ici, la nouvelle valeur) à la résolution du raccourci.
            Assert.Equal(Path.GetFullPath(reader).TrimEnd('\\'), Path.GetFullPath(ShareRedirect.ResolveTarget(lnk)).TrimEnd('\\'), ignoreCase: true);
        }
        finally { Environment.SetEnvironmentVariable(variable, null); Clean(dir); Directory.Delete(writer); Directory.Delete(reader); }
    }

    [Fact]
    public void ATargetLnkLeadingElsewhereIsDetected()
    {
        if (!OperatingSystem.IsWindows()) return;
        var id = Guid.NewGuid();
        Assert.True(ShareRedirect.IsJunctionPath($@"C:\Users\x\AppData\Local\Algosafe\liens\{id}", id));
        Assert.False(ShareRedirect.IsJunctionPath($@"\\autre-serveur\recueil\Algosafe\liens\{id}", id));
        Assert.False(ShareRedirect.IsJunctionPath($@"C:\Users\x\AppData\Local\Algosafe\liens\{Guid.NewGuid()}", id));
        Assert.False(ShareRedirect.IsJunctionPath(@"C:\Windows\Temp", id));

        var dir = TempDir("algosafe-lnk-altere-");
        try
        {
            var lnk = Path.Combine(dir, "target.lnk");
            ShareRedirect.WriteLink(lnk, ShareRedirect.TargetReference(id));
            Assert.True(ShareRedirect.LinkIsSafe(lnk, id));
            ShareRedirect.WriteLink(lnk, Path.GetTempPath()); // quelqu'un qui écrit sur le partage change la cible
            Assert.False(ShareRedirect.LinkIsSafe(lnk, id));
        }
        finally { Clean(dir); }
    }

    [Fact]
    public void ShareFolderBecomesAFolderShortcutAndBackWithoutTouchingSomeoneElsesDesktopIni()
    {
        if (!OperatingSystem.IsWindows()) return;
        var share = TempDir("algosafe-partage-");
        try
        {
            var id = Guid.NewGuid();
            Assert.True(ShareRedirect.ApplyToShare(share, id));
            var ini = File.ReadAllText(Path.Combine(share, "desktop.ini"));
            Assert.Contains("CLSID2=" + ShareRedirect.FolderShortcutClsid, ini);
            Assert.Contains(FolderIcon.IconReference, ini);
            var lnk = Path.Combine(share, "target.lnk");
            Assert.True(File.GetAttributes(lnk).HasFlag(FileAttributes.Hidden));
            Assert.Equal(ShareRedirect.TargetReference(id), ShareRedirect.ReadRawTarget(lnk));
            Assert.True(File.GetAttributes(share).HasFlag(FileAttributes.ReadOnly));
            Assert.True(ShareRedirect.ApplyToShare(share, id)); // déjà en place

            // « icone-partage non » ne casse pas un dossier transparent.
            FolderIcon.RemoveFromShares([share], _ => { });
            Assert.True(File.Exists(Path.Combine(share, "desktop.ini")));

            ShareRedirect.RemoveFromShare(share);
            Assert.False(File.Exists(lnk));
            if (File.Exists(Path.Combine(share, "desktop.ini")))
                Assert.DoesNotContain("CLSID2", File.ReadAllText(Path.Combine(share, "desktop.ini")));

            FolderIcon.Remove(share);
            File.WriteAllText(Path.Combine(share, "desktop.ini"), "[.ShellClassInfo]\r\nIconResource=C:\\icone-perso.ico,0\r\n");
            Assert.False(ShareRedirect.ApplyToShare(share, id));
            ShareRedirect.RemoveFromShare(share);
            Assert.Contains("icone-perso", File.ReadAllText(Path.Combine(share, "desktop.ini")));
        }
        finally { Clean(share); }
    }

    [Fact]
    public void ServerIsReadFromTheSharePath()
    {
        Assert.Equal("192.168.0.10", ShareRedirect.ServerOf(@"\\192.168.0.10\Bureautique\Services\Dossier"));
        Assert.Equal("srv-fichiers", ShareRedirect.ServerOf(@"\\srv-fichiers\partage"));
        Assert.Null(ShareRedirect.ServerOf(@"C:\Users\essai\Algosafe"));
        Assert.Null(ShareRedirect.ServerOf(@"\\?\C:\essai"));
    }
    [Fact]
    public void ServerGivenByIpIsMovedToTheIntranetZone()
    {
        // Adresse de documentation (RFC 5737) : aucun vrai serveur.
        const string share = @"\\192.0.2.77\partage\Dossier";
        const string key = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings\ZoneMap\Ranges\Algosafe-192.0.2.77";
        Assert.Equal(share, ShareRedirect.ToUnc(share));
        Assert.Equal(@"C:\Users\essai", ShareRedirect.ToUnc(@"C:\Users\essai")); // lecteur local : inchangé
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        try
        {
            Assert.Equal(3, ShareRedirect.ZoneOf(share)); // adresse IP : zone Internet par défaut
            var log = new List<string>();
            Assert.Contains("192.0.2.77", ShareRedirect.CheckIntranet(share, log.Add)); // ajouté : rouvrir la session
            Assert.Contains(log, l => l.Contains("192.0.2.77"));
            Assert.Null(ShareRedirect.EnsureIntranet(share)); // déjà fait
            Assert.Equal(1, ZoneInNewProcess(share)); // un programme lancé ensuite (l'Explorateur rouvert) voit l'intranet
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false); }
    }

    /// <summary>Zone vue par un nouveau processus (le gestionnaire de zones garde ses lectures en mémoire dans le processus).</summary>
    private static int ZoneInNewProcess(string path)
    {
        var script = "Add-Type -TypeDefinition 'using System;using System.Runtime.InteropServices;public static class Z{[DllImport(\"urlmon.dll\")]static extern int CoInternetCreateSecurityManager(IntPtr p,out M m,int r);"
            + "[ComImport,Guid(\"79eac9ee-baf9-11ce-8c82-00aa004ba90b\"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]interface M{void A(IntPtr s);void B(out IntPtr s);[PreserveSig]int MapUrlToZone([MarshalAs(UnmanagedType.LPWStr)]string u,out int z,int f);}"
            + "public static int Of(string u){M m;CoInternetCreateSecurityManager(IntPtr.Zero,out m,0);int z;m.MapUrlToZone(u,out z,0);return z;}}'; [Z]::Of('" + path + "')";
        var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script])
            { RedirectStandardOutput = true, UseShellExecute = false };
        using var p = System.Diagnostics.Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        return int.Parse(output);
    }
}
