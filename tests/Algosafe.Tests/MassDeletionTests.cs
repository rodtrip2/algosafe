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
        claire.ConfirmLocalMassDeletion = true; // suppression massive voulue, confirmée par Claire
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

    [Fact]
    public void ManyFilesVanishingFromThisPcStayOnTheShareUntilDecided()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        for (int i = 0; i < 5; i++) cv.UserWrites($"Fiche {i}.txt", $"contenu {i}");
        cv.UserCreatesDir("Notes");
        cv.UserWrites("Notes/n.txt", "note");
        claire.Reconcile();
        marc.Reconcile();

        // Les espaces réservés jamais ouverts disparaissent de chez Marc (réinstallation, dossier retiré puis remis).
        foreach (var name in mv.Files.Keys.ToList()) mv.Files.Remove(name);
        mv.Dirs.Remove("Notes");

        var actions = marc.Reconcile();
        Assert.Equal(7, marc.HeldLocalDeletions);
        Assert.Contains(actions, a => a.Kind == SyncActionKind.Error && a.Name.Length == 0);
        Assert.Equal(6, _marcFolder.List().Count); // rien n'est parti dans la corbeille du partage
        Assert.Empty(_marcFolder.TrashedIds());
        claire.Reconcile();
        Assert.Equal(6, cv.Files.Count); // Claire garde tout

        // Un deuxième passage retient toujours.
        marc.Reconcile();
        Assert.Equal(6, _marcFolder.List().Count);

        // Marc refuse : tout est remis sur son poste depuis le partage.
        marc.RestoreLocalMassDeletion = true;
        marc.Reconcile();
        Assert.Equal(0, marc.HeldLocalDeletions);
        Assert.False(marc.RestoreLocalMassDeletion);
        Assert.Equal(6, mv.Files.Count);
        Assert.True(mv.Dirs.ContainsKey("Notes"));
        Assert.True(mv.Files.ContainsKey("Notes/n.txt"));
        mv.Open(marc, "Fiche 3.txt");
        Assert.Equal("contenu 3", mv.Text("Fiche 3.txt"));
        Assert.DoesNotContain(marc.Reconcile(), a => a.Kind is SyncActionKind.DeletedRemote or SyncActionKind.Error);
    }

    [Fact]
    public void ConfirmedLocalMassDeletionGoesToTheRecycleBin()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        for (int i = 0; i < 4; i++) cv.UserWrites($"Fiche {i}.txt", $"contenu {i}");
        claire.Reconcile();
        marc.Reconcile();

        for (int i = 0; i < 4; i++) cv.Files.Remove($"Fiche {i}.txt");
        claire.Reconcile();
        Assert.Equal(4, claire.HeldLocalDeletions);
        Assert.Equal(4, _claireFolder.List().Count);

        claire.ConfirmLocalMassDeletion = true;
        claire.Reconcile();
        Assert.Equal(0, claire.HeldLocalDeletions);
        Assert.False(claire.ConfirmLocalMassDeletion);
        Assert.Empty(_claireFolder.List());
        Assert.Equal(4, _claireFolder.TrashedIds().Count);
        marc.Reconcile();
        Assert.Equal(0, marc.HeldDeletions); // passées par la corbeille : rien de suspect chez Marc
        Assert.Empty(mv.Files);
    }

    [Fact]
    public void DeletingASmallSubfolderOnThisPcIsNotHeld()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        for (int i = 0; i < 3; i++) cv.UserWrites($"Fiche {i}.txt", $"contenu {i}");
        cv.UserCreatesDir("Notes");
        cv.UserWrites("Notes/a.txt", "a");
        cv.UserWrites("Notes/b.txt", "b");
        claire.Reconcile();

        cv.RemoveDirectory("Notes"); // 2 fichiers + le dossier : sous le seuil, aucune question
        claire.Reconcile();
        Assert.Equal(0, claire.HeldLocalDeletions);
        Assert.Empty(_claireFolder.ListDirectories());
        Assert.Equal(3, _claireFolder.List().Count);
    }

    [Fact]
    public void AFewFilesDeletedOnThisPcAreNotHeld()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        for (int i = 0; i < 20; i++) cv.UserWrites($"Fiche {i}.txt", $"contenu {i}");
        claire.Reconcile();

        cv.Files.Remove("Fiche 1.txt");
        cv.Files.Remove("Fiche 2.txt");
        cv.Files.Remove("Fiche 3.txt");
        claire.Reconcile();
        Assert.Equal(0, claire.HeldLocalDeletions);
        Assert.Equal(17, _claireFolder.List().Count);
    }

    [Fact]
    public void AFileDeletedOnTheServerComesBackFromAPcThatHasIt()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        for (int i = 0; i < 20; i++) cv.UserWrites($"Fiche {i}.txt", $"contenu {i}");
        cv.UserCreatesDir("Notes");
        cv.UserWrites("Notes/n.txt", "note");
        claire.Reconcile();
        marc.Reconcile();
        mv.Open(marc, "Fiche 7.txt");
        mv.Open(marc, "Notes/n.txt");

        // Supprimés directement sur le serveur, sans Algosafe (sous le seuil du garde-fou).
        File.Delete(_claireFolder.List().First(e => e.Name == "Fiche 7.txt").SecPath);
        Directory.Delete(_claireFolder.ListDirectories().Single().PhysicalPath, true);

        var actions = marc.Reconcile();
        Assert.Equal(0, marc.HeldDeletions);
        Assert.Contains(actions, a => a.Kind == SyncActionKind.Uploaded && a.Name == "Fiche 7.txt");
        var back = _marcFolder.List().Single(e => e.Name == "Fiche 7.txt");
        using (var ms = new MemoryStream())
        {
            _marcFolder.DecryptTo(back.FileId, ms);
            Assert.Equal("contenu 7", System.Text.Encoding.UTF8.GetString(ms.ToArray()));
        }
        Assert.Contains(_marcFolder.List(), e => e.Name == "Notes/n.txt");
        claire.Reconcile();
        Assert.True(cv.Files.ContainsKey("Fiche 7.txt"));
        Assert.True(cv.Files.ContainsKey("Notes/n.txt"));
    }
}
