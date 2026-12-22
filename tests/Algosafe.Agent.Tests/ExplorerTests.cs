namespace Algosafe.Agent.Tests;

/// <summary>Clic droit « Ajouter à Algosafe » et icône de dossier (CI Windows).</summary>
public class ExplorerTests
{
    [Fact]
    public void RenameEntryShowsOnlyInTheAlgosafeFolder()
    {
        if (!OperatingSystem.IsWindows()) return;
        var classes = @"Software\AlgosafeEssais\" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            const string exe = @"C:\programme\algosafe-agent.exe";
            ExplorerMenu.Register(exe, classes);
            Assert.Equal((null, null), ExplorerMenu.RegisteredRename(classes)); // sans dossier local connu : pas d'entrée
            ExplorerMenu.Register(exe, classes, @"C:\Users\essai\Algosafe\");
            var (command, appliesTo) = ExplorerMenu.RegisteredRename(classes);
            Assert.Equal("\"C:\\programme\\algosafe-agent.exe\" explorateur-renommer \"%1\"", command);
            Assert.Equal("System.ItemFolderPathDisplay:=\"C:\\Users\\essai\\Algosafe\"", appliesTo);
            ExplorerMenu.Unregister(classes);
            Assert.Equal((null, null), ExplorerMenu.RegisteredRename(classes));
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(classes, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void RightClickEntryIsRegisteredForTheUserAndRemoved()
    {
        if (!OperatingSystem.IsWindows()) return;
        var classes = @"Software\AlgosafeEssais\" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            ExplorerMenu.Register(@"C:\Users\essai\AppData\Local\Algosafe\programme\algosafe-agent.exe", classes);
            Assert.Equal("\"C:\\Users\\essai\\AppData\\Local\\Algosafe\\programme\\algosafe-agent.exe\" explorateur \"%1\"", ExplorerMenu.RegisteredCommand(classes));
            using (var bg = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{classes}\Directory\Background\shell\Algosafe.Ajouter\command"))
                Assert.EndsWith("explorateur \"%V\"", (string)bg!.GetValue("")!);
            Assert.Equal("\"C:\\Users\\essai\\AppData\\Local\\Algosafe\\programme\\algosafe-agent.exe\" explorateur-dechiffrer \"%1\"", ExplorerMenu.RegisteredRemoveCommand(classes));
            // « Retirer le chiffrement » ne s'affiche pas sur les lecteurs entiers.
            using (var drive = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{classes}\Drive\shell\Algosafe.RetirerChiffrement"))
                Assert.Null(drive);
            // Jamais sur les partages listés sous \\serveur : l'entrée y devenait l'action du double-clic.
            using (var share = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{classes}\NetShare\shell\Algosafe.Ajouter"))
                Assert.Null(share);
            ExplorerMenu.Unregister(classes);
            Assert.Null(ExplorerMenu.RegisteredCommand(classes));
            Assert.Null(ExplorerMenu.RegisteredRemoveCommand(classes));
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(classes, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void EntryLeftOnNetworkSharesByOlderVersionsIsRemoved()
    {
        if (!OperatingSystem.IsWindows()) return;
        var classes = @"Software\AlgosafeEssais\" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using (var old = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{classes}\NetShare\shell\Algosafe.Ajouter\command"))
                old.SetValue("", "\"C:\\programme\\algosafe-agent.exe\" explorateur \"%1\"");
            using (Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{classes}\NetShare\shell\Algosafe.RetirerChiffrement")) { }
            Assert.True(ExplorerMenu.RemoveLegacy(classes));
            using (var shell = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{classes}\NetShare\shell"))
                Assert.Empty(shell!.GetSubKeyNames());
            Assert.False(ExplorerMenu.RemoveLegacy(classes));
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(classes, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void NavigationPaneEntryFollowsTheLocalFolderAndIsRemoved()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = @"Software\AlgosafeEssais\" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            Assert.Null(NavigationPane.RegisteredTarget(root));
            NavigationPane.Register(@"C:\Users\essai\Documents\Algosafe", @"C:\programme\algosafe-agent.exe,0", root);
            Assert.Equal(@"C:\Users\essai\Documents\Algosafe", NavigationPane.RegisteredTarget(root));
            var id = NavigationPane.Clsid.ToString("B").ToUpperInvariant();
            using (var cls = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{root}\Classes\CLSID\{id}"))
                Assert.Equal(1, cls!.GetValue("System.IsPinnedToNameSpaceTree"));
            using (var hide = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{root}\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel"))
                Assert.Equal(1, hide!.GetValue(id));

            NavigationPane.Register(@"D:\Algosafe", @"C:\programme\algosafe-agent.exe,0", root); // dossier local déplacé
            Assert.Equal(@"D:\Algosafe", NavigationPane.RegisteredTarget(root));

            NavigationPane.Unregister(root);
            Assert.Null(NavigationPane.RegisteredTarget(root));
            using (var cls = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{root}\Classes\CLSID\{id}")) Assert.Null(cls);
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false); }
    }

    [Fact]
    public void FolderIconIsSetWithoutTouchingSomeoneElsesDesktopIni()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Path.Combine(Path.GetTempPath(), "algosafe-icone-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            Assert.True(FolderIcon.Apply(dir));
            var ini = Path.Combine(dir, "desktop.ini");
            Assert.Contains(FolderIcon.IconReference, File.ReadAllText(ini));
            Assert.True(File.GetAttributes(ini).HasFlag(FileAttributes.Hidden | FileAttributes.System));
            Assert.True(File.GetAttributes(dir).HasFlag(FileAttributes.ReadOnly));
            Assert.True(FolderIcon.Apply(dir)); // déjà en place : rien ne change

            FolderIcon.Remove(dir);
            Assert.False(File.Exists(ini));
            Assert.False(File.GetAttributes(dir).HasFlag(FileAttributes.ReadOnly));

            File.WriteAllText(ini, "[.ShellClassInfo]\r\nIconResource=C:\\icone-perso.ico,0\r\n");
            Assert.False(FolderIcon.Apply(dir));
            FolderIcon.Remove(dir);
            Assert.Contains("icone-perso", File.ReadAllText(ini));
        }
        finally
        {
            foreach (var f in Directory.GetFiles(dir)) File.SetAttributes(f, FileAttributes.Normal);
            File.SetAttributes(dir, FileAttributes.Directory);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void EveryFolderIconVariantIsEmbedded()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(["a", "b", "c", "d"], FolderIcon.Variants.Select(v => v.Id));
        foreach (var (id, _) in FolderIcon.Variants)
        {
            using var stream = FolderIcon.OpenVariant(id);
            Assert.NotNull(stream);
            using var icon = new Icon(stream!, 16, 16);
            Assert.Equal(16, icon.Width);
        }
        Assert.Equal("a", FolderIcon.DefaultVariant);
    }

    [Fact]
    public async Task RightClickChannelCanBeStoppedTwice()
    {
        // « Quitter » arrête l'agent, puis la sortie de RunTray l'arrête encore : le second arrêt ne doit rien lever
        // (« The CancellationTokenSource has been disposed » à la fermeture).
        if (!OperatingSystem.IsWindows()) return;
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var logged = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var listener = ExplorerMenu.Listen(p => received.TrySetResult(p), logged.Enqueue);
        Assert.True(ExplorerMenu.SendToRunningAgent(@"C:\essai\dossier", TimeSpan.FromSeconds(10)), "aucun agent à l'écoute : " + string.Join(" ; ", logged));
        Assert.Equal(@"C:\essai\dossier", await received.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        listener.Dispose();
        listener.Dispose();
        Thread.Sleep(200);
        listener.Dispose();
    }
}
