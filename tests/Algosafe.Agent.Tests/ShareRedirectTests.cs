using System.Runtime.InteropServices.ComTypes;
using System.Text;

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
    public void LinkIsTheSameEverywhereAndResolvesForTheCurrentAccount()
    {
        if (!OperatingSystem.IsWindows()) return;
        var id = Guid.NewGuid();
        Assert.Equal(ShareRedirect.BuildLink(ShareRedirect.TargetReference(id)), ShareRedirect.BuildLink(ShareRedirect.TargetReference(id)));
        Assert.DoesNotContain(Environment.UserName, Encoding.Unicode.GetString(ShareRedirect.BuildLink(ShareRedirect.TargetReference(id))), StringComparison.OrdinalIgnoreCase);

        // Windows développe la variable d'environnement pour le compte qui ouvre le raccourci.
        var target = TempDir("algosafe-cible-");
        var dir = TempDir("algosafe-lnk-");
        try
        {
            var lnk = Path.Combine(dir, "target.lnk");
            File.WriteAllBytes(lnk, ShareRedirect.BuildLink(@"%TEMP%\" + Path.GetFileName(target)));
            var link = (Startup.IShellLinkW)new Startup.ShellLink();
            ((IPersistFile)link).Load(lnk, 0);
            var path = new StringBuilder(520);
            link.GetPath(path, path.Capacity, IntPtr.Zero, 0);
            Assert.Equal(Path.GetFullPath(target).TrimEnd('\\'), Path.GetFullPath(path.ToString()).TrimEnd('\\'), ignoreCase: true);
        }
        finally { Clean(dir); Directory.Delete(target, recursive: true); }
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
            Assert.Equal(ShareRedirect.BuildLink(ShareRedirect.TargetReference(id)), File.ReadAllBytes(lnk));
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
}
