using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    [Fact]
    public void FilesWipedOnTheServerAreKeptUntilConfirmed()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        for (int i = 0; i < 4; i++) cv.UserWrites($"Fiche {i}.txt", $"contenu {i}");
        cv.UserCreatesDir("Notes");
        cv.UserWrites("Notes/n.txt", "note");
        claire.Reconcile();
        marc.Reconcile();
        mv.Open(marc, "Fiche 0.txt");

        // Quelqu'un vide le dossier directement sur le serveur, sans Algosafe.
        foreach (var e in _claireFolder.List()) File.Delete(e.SecPath);
        foreach (var d in _claireFolder.ListDirectories()) Directory.Delete(d.PhysicalPath, true);

        var actions = marc.Reconcile();
        Assert.Equal(6, marc.HeldDeletions);
        Assert.Contains(actions, a => a.Kind == SyncActionKind.Error && a.Name.Length == 0);
        Assert.Equal("contenu 0", mv.Text("Fiche 0.txt"));
        Assert.True(mv.Files.ContainsKey("Fiche 3.txt"));
        Assert.True(mv.Files.ContainsKey("Notes/n.txt"));
        Assert.Empty(_claireFolder.List()); // rien n'est renvoyé sur le partage à l'insu de l'utilisateur

        // Un deuxième passage garde toujours tout.
        marc.Reconcile();
        Assert.True(mv.Files.ContainsKey("Fiche 3.txt"));

        // Confirmé : les suppressions s'appliquent, puis l'option retombe.
        marc.ConfirmMassDeletion = true;
        marc.Reconcile();
        Assert.False(mv.Files.ContainsKey("Fiche 0.txt"));
        Assert.False(mv.Dirs.ContainsKey("Notes"));
        Assert.Equal(0, marc.HeldDeletions);
        Assert.False(marc.ConfirmMassDeletion);
    }

    [Fact]
    public void DeletionsThroughAlgosafeAreNeverHeld()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        for (int i = 0; i < 12; i++) cv.UserWrites($"Fiche {i}.txt", $"contenu {i}");
        claire.Reconcile();
        marc.Reconcile();

        for (int i = 0; i < 12; i++) cv.Files.Remove($"Fiche {i}.txt");
        claire.Reconcile(); // passe par la corbeille du dossier

        marc.Reconcile();
        Assert.Equal(0, marc.HeldDeletions);
        Assert.Empty(mv.Files);
    }

    [Fact]
    public void OneFileDeletedOnTheServerIsNotHeld()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        for (int i = 0; i < 20; i++) cv.UserWrites($"Fiche {i}.txt", $"contenu {i}");
        claire.Reconcile();
        marc.Reconcile();

        File.Delete(_claireFolder.List().First(e => e.Name == "Fiche 7.txt").SecPath);
        marc.Reconcile();
        Assert.Equal(0, marc.HeldDeletions);
        Assert.False(mv.Files.ContainsKey("Fiche 7.txt"));
        Assert.Equal(19, mv.Files.Count);
    }
}
