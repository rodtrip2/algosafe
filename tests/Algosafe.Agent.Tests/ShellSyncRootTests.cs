using Algosafe.Core.Sync;
using Xunit.Abstractions;

namespace Algosafe.Agent.Tests;

/// <summary>
/// Déclaration des dossiers à l'Explorateur (états sur les icônes). Constat sur la CI : toute désinscription efface les
/// espaces réservés non téléchargés, une nouvelle déclaration les garde. Le passage à la déclaration Explorateur et
/// les redémarrages ne doivent donc jamais désinscrire.
/// </summary>
[Collection(CloudFilesCollection.Name)]
public class ShellSyncRootTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "algosafe-shell-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (!Directory.Exists(_base)) return;
        foreach (var d in Directory.GetDirectories(_base)) try { CloudFiles.SyncRoot.Unregister(d); } catch (IOException) { }
    }

    [Fact]
    public void RootOfAnOlderVersionIsTakenOverWithoutLosingItsPlaceholders()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299)) { output.WriteLine("Windows 10 1709+ requis : essai ignoré."); return; }

        // Racine déclarée comme le faisaient les versions précédentes (Cloud Files seul), avec un fichier non téléchargé.
        var root = Path.Combine(_base, "Ancien");
        var id = Guid.NewGuid();
        new CloudFiles.SyncRoot(root, (_, _, _) => 0, () => { }, output.WriteLine).Register(id, "1.0");
        new CloudFiles.CloudFilesView(root, () => false).CreatePlaceholder(new RemoteEntry(Guid.NewGuid(), "a.txt", 5, DateTimeOffset.UtcNow, 1, null, "t", "x"));
        var file = Path.Combine(root, "a.txt");
        Assert.True(File.Exists(file));
        Assert.False(CloudFiles.ShellSyncRoot.IsRegistered(root));

        // Nouvelle version : déclaration à l'Explorateur, puis redémarrages.
        var sr = new CloudFiles.SyncRoot(root, (_, _, _) => 0, () => { }, output.WriteLine);
        sr.Register(id, "2.0", "Algosafe - Ancien");
        Assert.True(File.Exists(file), "l'espace réservé a disparu au passage à la déclaration Explorateur");
        output.WriteLine("Déclarée à l'Explorateur : " + CloudFiles.ShellSyncRoot.IsRegistered(root));
        sr.Register(id, "2.0", "Algosafe - Ancien");
        sr.Register(id, "2.0", "Algosafe - Ancien");
        Assert.True(File.Exists(file), "l'espace réservé a disparu au redémarrage");

        // Dossier local renommé, agent arrêté : la déclaration suit, rien ne disparaît.
        var moved = root + " renommé";
        Directory.Move(root, moved);
        try { CloudFiles.SyncRoot.Unregister(root); } catch (IOException) { } // ce que fait le renommage : ne doit pas toucher le dossier déplacé
        new CloudFiles.SyncRoot(moved, (_, _, _) => 0, () => { }, output.WriteLine).Register(id, "2.0", "Algosafe - renommé");
        Assert.True(File.Exists(Path.Combine(moved, "a.txt")), "l'espace réservé a disparu après le renommage");
        if (CloudFiles.ShellSyncRoot.IsRegistered(moved)) Assert.False(CloudFiles.ShellSyncRoot.IsRegistered(root));

        // Retrait du dossier : la déclaration est retirée.
        CloudFiles.SyncRoot.Unregister(moved);
        Assert.False(CloudFiles.ShellSyncRoot.IsRegistered(moved));
    }
}
