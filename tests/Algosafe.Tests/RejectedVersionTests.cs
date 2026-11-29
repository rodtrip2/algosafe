using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    [Fact]
    public void AlteredFileOnTheShareIsNotTakenForADeletion()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("Protocole.txt", "version valide");
        claire.Reconcile();
        marc.Reconcile();
        mv.Open(marc, "Protocole.txt");
        Assert.Equal("version valide", mv.Text("Protocole.txt"));

        // Quelqu'un remplace le fichier chiffré sur le serveur par un contenu non valide.
        var sec = _claireFolder.List().Single().SecPath;
        var bytes = File.ReadAllBytes(sec); bytes[80] ^= 0x55; File.WriteAllBytes(sec, bytes);

        var actions = marc.Reconcile();
        Assert.True(mv.Files.ContainsKey("Protocole.txt"), "la copie locale n'est pas supprimée");
        Assert.Equal("version valide", mv.Text("Protocole.txt"));
        Assert.Contains(actions, a => a.Detail == SyncEngine.RejectedText);
    }

    [Fact]
    public void AlteredSubfolderDoesNotDeleteItsContent()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserCreatesDir("Notes");
        cv.UserWrites("Notes/a.txt", "a");
        claire.Reconcile();
        marc.Reconcile();
        Assert.True(mv.Files.ContainsKey("Notes/a.txt"));

        var meta = Path.Combine(_claireFolder.ListDirectories().Single().PhysicalPath, SecureFolder.DirectoryMetaFile);
        var bytes = File.ReadAllBytes(meta); bytes[^1] ^= 0x55; File.WriteAllBytes(meta, bytes);

        marc.Reconcile();
        Assert.True(mv.Dirs.ContainsKey("Notes"));
        Assert.True(mv.Files.ContainsKey("Notes/a.txt"));
    }
}
