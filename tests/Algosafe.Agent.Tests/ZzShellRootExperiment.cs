using Algosafe.Core.Sync;
using Windows.Storage;
using Windows.Storage.Provider;
using Xunit.Abstractions;

namespace Algosafe.Agent.Tests;

/// <summary>EXPÉRIENCE TEMPORAIRE (PR #184) : que deviennent les espaces réservés selon les opérations de déclaration ?</summary>
[Collection(CloudFilesCollection.Name)]
public class ZzShellRootExperiment(ITestOutputHelper output)
{
    private const string Icon = @"%SystemRoot%\system32\imageres.dll,-1043";
    private readonly string _base = Path.Combine(Path.GetTempPath(), "algosafe-exp-" + Guid.NewGuid().ToString("N")[..8]);

    private (string Root, Guid Id, string File) Fresh(string name, bool shell)
    {
        var root = Path.Combine(_base, name);
        var id = Guid.NewGuid();
        var sr = new CloudFiles.SyncRoot(root, (_, _, _) => 0, () => { }, output.WriteLine);
        sr.Register(id, "1.0", shell ? "Algosafe - " + name : null);
        new CloudFiles.CloudFilesView(root, () => false).CreatePlaceholder(new RemoteEntry(Guid.NewGuid(), "a.txt", 5, DateTimeOffset.UtcNow, 1, null, "t", "x"));
        var file = Path.Combine(root, "a.txt");
        output.WriteLine($"[{name}] créé, fichier présent : {File.Exists(file)}");
        return (root, id, file);
    }

    private void Step(string name, string what, string file, Action action)
    {
        try { action(); output.WriteLine($"[{name}] {what} : OK ; fichier présent : {File.Exists(file)}"); }
        catch (Exception ex) { output.WriteLine($"[{name}] {what} : EXCEPTION {ex.GetType().Name} {ex.Message} ; fichier présent : {File.Exists(file)}"); }
    }

    private void Info(string name, string root)
    {
        try
        {
            var folder = StorageFolder.GetFolderFromPathAsync(root).AsTask().GetAwaiter().GetResult();
            var i = StorageProviderSyncRootManager.GetSyncRootInformationForFolder(folder);
            output.WriteLine($"[{name}] GetSyncRootInformationForFolder : Id={i.Id} Path={i.Path?.Path}");
        }
        catch (Exception ex) { output.WriteLine($"[{name}] GetSyncRootInformationForFolder : EXCEPTION {ex.GetType().Name} {ex.Message}"); }
        try
        {
            foreach (var r in StorageProviderSyncRootManager.GetCurrentSyncRoots())
            {
                string p; try { p = r.Path?.Path ?? "(null)"; } catch (Exception ex) { p = "EXC " + ex.Message; }
                if (r.Id.StartsWith("Algosafe!")) output.WriteLine($"[{name}]   racine : {r.Id} -> {p}");
            }
        }
        catch (Exception ex) { output.WriteLine($"[{name}] GetCurrentSyncRoots : EXCEPTION {ex.Message}"); }
        output.WriteLine($"[{name}]   chemin attendu : {root} / complet {Path.GetFullPath(root)}");
    }

    private void Direct(string root, Guid id)
    {
        var folder = StorageFolder.GetFolderFromPathAsync(root).AsTask().GetAwaiter().GetResult();
        StorageProviderSyncRootManager.Register(new StorageProviderSyncRootInfo
        {
            Id = CloudFiles.ShellSyncRoot.IdFor(id), ProviderId = CloudFiles.SyncRoot.ProviderId, Path = folder, DisplayNameResource = "Algosafe essai",
            IconResource = Icon, Version = "1.0", HydrationPolicy = StorageProviderHydrationPolicy.Full,
            PopulationPolicy = StorageProviderPopulationPolicy.AlwaysFull, HardlinkPolicy = StorageProviderHardlinkPolicy.None,
            InSyncPolicy = StorageProviderInSyncPolicy.FileLastWriteTime,
            Context = Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(id.ToByteArray()),
        });
    }

    private void Reg(string name)
    {
        foreach (var hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
        {
            using var k = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
            if (k is null) { output.WriteLine($"[{name}] {hive.Name} : pas de clé SyncRootManager"); continue; }
            foreach (var sub in k.GetSubKeyNames().Where(n => n.StartsWith("Algosafe")))
            {
                using var s = k.OpenSubKey(sub);
                using var u = s?.OpenSubKey("UserSyncRoots");
                var vals = u is null ? "" : string.Join(" ; ", u.GetValueNames().Select(v => v + "=" + u.GetValue(v)));
                output.WriteLine($"[{name}] {hive.Name}\\{sub} NamespaceCLSID={s?.GetValue("NamespaceCLSID")} UserSyncRoots: {vals}");
            }
        }
        try { output.WriteLine($"[{name}] GetCurrentSyncRoots : {string.Join(", ", StorageProviderSyncRootManager.GetCurrentSyncRoots().Select(r => r.Id))}"); }
        catch (Exception ex) { output.WriteLine($"[{name}] GetCurrentSyncRoots EXC {ex.Message}"); }
    }

    private void Cf(string name, string root)
    {
        var buf = new byte[4096];
        uint len = 0;
        Windows.Win32.Foundation.HRESULT hr;
        unsafe { fixed (byte* p = buf) hr = Windows.Win32.PInvoke.CfGetSyncRootInfoByPath(root, Windows.Win32.Storage.CloudFilters.CF_SYNC_ROOT_INFO_CLASS.CF_SYNC_ROOT_INFO_BASIC, p, 4096, out len); }
        output.WriteLine($"[{name}] CfGetSyncRootInfoByPath : {hr} ({len} o)");
    }

    [Fact]
    public void Experiment()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299)) return;
        Directory.CreateDirectory(_base);
        try
        {
            Reg("début");
            // X1 : racine Cloud Files seule (ancienne version), puis Register direct SANS désinscrire.
            var (r1, id1, f1) = Fresh("X1", shell: false);
            Cf("X1", r1);
            Step("X1", "Register direct sur racine Cf seule", f1, () => Direct(r1, id1));
            Cf("X1", r1);
            Reg("X1");
            Step("X1", "Register direct encore (redémarrage)", f1, () => Direct(r1, id1));
            Step("X1", "CfRegisterSyncRoot UPDATE (ancien code) sur racine Explorateur", f1, () =>
                new CloudFiles.SyncRoot(r1, (_, _, _) => 0, () => { }, output.WriteLine).Register(id1, "1.0", null));

            // X2 : dossier neuf déclaré directement à l'Explorateur, espace réservé, puis Register direct de nouveau.
            var r2 = Path.Combine(_base, "X2");
            Directory.CreateDirectory(r2);
            var id2 = Guid.NewGuid();
            Step("X2", "Register direct dossier neuf", Path.Combine(r2, "a.txt"), () => Direct(r2, id2));
            new CloudFiles.CloudFilesView(r2, () => false).CreatePlaceholder(new RemoteEntry(Guid.NewGuid(), "a.txt", 5, DateTimeOffset.UtcNow, 1, null, "t", "x"));
            var f2 = Path.Combine(r2, "a.txt");
            Cf("X2", r2);
            Reg("X2");
            Step("X2", "Register direct de nouveau", f2, () => Direct(r2, id2));

            // X3 : déplacé puis Register direct au nouvel endroit (même Id).
            var r3 = r2 + "-renomme";
            var f3 = Path.Combine(r3, "a.txt");
            Step("X3", "Directory.Move", f3, () => Directory.Move(r2, r3));
            Cf("X3", r3);
            Step("X3", "Register direct au nouvel endroit", f3, () => Direct(r3, id2));
            Cf("X3", r3);
            Reg("X3");
            foreach (var d in Directory.GetDirectories(_base)) try { CloudFiles.SyncRoot.Unregister(d); } catch (Exception) { }
        }
        catch (Exception ex) { output.WriteLine("EXPÉRIENCE : " + ex); }
        Assert.Fail("Expérience : voir la sortie (essai temporaire, à retirer).");
    }
}
