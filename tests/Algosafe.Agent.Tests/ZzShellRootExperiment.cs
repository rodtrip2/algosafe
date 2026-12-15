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

    [Fact]
    public void Experiment()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299)) return;
        Directory.CreateDirectory(_base);
        try
        {
            // E1 : racine Cloud Files seule (ancienne version) puis passage à la déclaration Explorateur.
            var (r1, id1, f1) = Fresh("E1", shell: false);
            Info("E1", r1);
            Step("E1", "ShellSyncRoot.Register sur racine Cf seule", f1, () => output.WriteLine("  résultat " + CloudFiles.ShellSyncRoot.Register(r1, id1, "Algosafe - E1", "1.0", Icon, output.WriteLine)));
            Info("E1", r1);

            // E2 : déclarée Explorateur, nouvelle déclaration identique (redémarrage de l'agent).
            var (r2, id2, f2) = Fresh("E2", shell: true);
            Info("E2", r2);
            Step("E2", "ShellSyncRoot.Register de nouveau", f2, () => output.WriteLine("  résultat " + CloudFiles.ShellSyncRoot.Register(r2, id2, "Algosafe - E2", "1.0", Icon, output.WriteLine)));
            Step("E2", "StorageProviderSyncRootManager.Register direct de nouveau", f2, () =>
            {
                var folder = StorageFolder.GetFolderFromPathAsync(r2).AsTask().GetAwaiter().GetResult();
                StorageProviderSyncRootManager.Register(new StorageProviderSyncRootInfo
                {
                    Id = CloudFiles.ShellSyncRoot.IdFor(id2), ProviderId = CloudFiles.SyncRoot.ProviderId, Path = folder, DisplayNameResource = "x",
                    IconResource = Icon, Version = "1.0", HydrationPolicy = StorageProviderHydrationPolicy.Full,
                    PopulationPolicy = StorageProviderPopulationPolicy.AlwaysFull, HardlinkPolicy = StorageProviderHardlinkPolicy.None,
                    Context = Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(id2.ToByteArray()),
                });
            });

            // E3 : déclarée Explorateur, CfUnregisterSyncRoot.
            var (r3, _, f3) = Fresh("E3", shell: true);
            Step("E3", "CfUnregisterSyncRoot", f3, () => CloudFiles.SyncRoot.Check(Windows.Win32.PInvoke.CfUnregisterSyncRoot(r3), "Cf"));

            // E4 : déclarée Explorateur, StorageProviderSyncRootManager.Unregister.
            var (r4, id4, f4) = Fresh("E4", shell: true);
            Step("E4", "StorageProviderSyncRootManager.Unregister", f4, () => StorageProviderSyncRootManager.Unregister(CloudFiles.ShellSyncRoot.IdFor(id4)));

            // E5 : déclarée Explorateur, dossier déplacé puis redéclaré au nouvel endroit.
            var (r5, id5, f5) = Fresh("E5", shell: true);
            var r5b = r5 + "-renomme";
            var f5b = Path.Combine(r5b, "a.txt");
            Step("E5", "Directory.Move", f5b, () => Directory.Move(r5, r5b));
            Info("E5", r5b);
            Step("E5", "ShellSyncRoot.Register au nouvel endroit", f5b, () => output.WriteLine("  résultat " + CloudFiles.ShellSyncRoot.Register(r5b, id5, "Algosafe - E5", "1.0", Icon, output.WriteLine)));

            // E6 : racine Cf seule, CfUnregisterSyncRoot (ancien comportement du renommage).
            var (r6, _, f6) = Fresh("E6", shell: false);
            Step("E6", "CfUnregisterSyncRoot sur racine Cf seule", f6, () => CloudFiles.SyncRoot.Check(Windows.Win32.PInvoke.CfUnregisterSyncRoot(r6), "Cf"));

            foreach (var d in Directory.GetDirectories(_base)) try { CloudFiles.SyncRoot.Unregister(d); } catch (Exception) { }
        }
        catch (Exception ex) { output.WriteLine("EXPÉRIENCE : " + ex); }
        Assert.Fail("Expérience : voir la sortie (essai temporaire, à retirer).");
    }
}
