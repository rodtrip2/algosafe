using System.Text;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    private string ShareText(string name)
    {
        using var ms = new MemoryStream();
        _claireFolder.DecryptTo(_claireFolder.List().Single(e => e.Name == name).FileId, ms);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    [Fact]
    public void ManyFilesChangedAtOnceAreNotSentUntilDecided()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        for (int i = 0; i < 12; i++) cv.UserWrites($"Fiche {i}.txt", $"contenu {i}");
        claire.Reconcile();

        // Un rançongiciel chiffre les fichiers du poste.
        for (int i = 0; i < 12; i++) cv.UserWrites($"Fiche {i}.txt", $"@@chiffré par le virus {i}@@");
        var actions = claire.Reconcile();
        Assert.Equal(12, claire.HeldModifications);
        Assert.Contains(actions, a => a.Kind == SyncActionKind.Error && a.Name.Length == 0);
        Assert.DoesNotContain(actions, a => a.Kind is SyncActionKind.Uploaded or SyncActionKind.Conflict);
        Assert.Equal("contenu 3", ShareText("Fiche 3.txt"));
        claire.Reconcile();
        Assert.Equal("contenu 3", ShareText("Fiche 3.txt"));

        // Refusé : la version du partage revient, les fichiers du poste sont mis de côté.
        var aside = TestData.TempDir();
        claire.AsideDirectory = aside;
        claire.RevertModifications = true;
        claire.Reconcile();
        Assert.Equal(0, claire.HeldModifications);
        Assert.Equal(12, Directory.GetFiles(aside, "*.txt", SearchOption.AllDirectories).Length);
        cv.Open(claire, "Fiche 3.txt");
        Assert.Equal("contenu 3", cv.Text("Fiche 3.txt"));
        Assert.DoesNotContain(claire.Reconcile(), a => a.Kind is SyncActionKind.Uploaded or SyncActionKind.Error);
    }

    [Fact]
    public void ConfirmedMassChangesAreSent()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        for (int i = 0; i < 12; i++) cv.UserWrites($"Fiche {i}.txt", $"contenu {i}");
        claire.Reconcile();
        for (int i = 0; i < 12; i++) cv.UserWrites($"Fiche {i}.txt", $"nouvelle version {i}");
        claire.Reconcile();
        Assert.Equal(12, claire.HeldModifications);

        claire.ConfirmModifications = true;
        claire.Reconcile();
        Assert.Equal(0, claire.HeldModifications);
        Assert.False(claire.ConfirmModifications);
        Assert.Equal("nouvelle version 5", ShareText("Fiche 5.txt"));
    }

    [Fact]
    public void AFewChangedFilesAreSentNormally()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        for (int i = 0; i < 60; i++) cv.UserWrites($"Fiche {i}.txt", $"contenu {i}");
        claire.Reconcile();
        for (int i = 0; i < 11; i++) cv.UserWrites($"Fiche {i}.txt", $"modifié {i}"); // 11 sur 60 : moins de 20 %
        claire.Reconcile();
        Assert.Equal(0, claire.HeldModifications);
        Assert.Equal("modifié 4", ShareText("Fiche 4.txt"));
    }

    [Fact]
    public void FolderGoesBackToADate()
    {
        var f = _claireFolder;
        static MemoryStream Text(string s) => new(Encoding.UTF8.GetBytes(s));
        var a = f.Write("A.txt", Text("A du matin"), DateTimeOffset.UtcNow);
        var b = f.Write("B.txt", Text("B du matin"), DateTimeOffset.UtcNow);
        Thread.Sleep(50);
        var at = DateTimeOffset.UtcNow;
        Thread.Sleep(50);
        f.Write("A.txt", Text("A chiffré"), DateTimeOffset.UtcNow, a.FileId, a.VersionTag);
        var a3 = f.Write("A.txt", Text("A chiffré encore"), DateTimeOffset.UtcNow, a.FileId, f.List().Single(e => e.FileId == a.FileId).VersionTag);
        f.Delete(b.FileId);
        f.Write("C.txt", Text("créé après"), DateTimeOffset.UtcNow);

        var plan = FolderRollback.Plan(f, at);
        Assert.Single(plan.Versions);
        Assert.Single(plan.FromTrash);
        Assert.Equal(1, plan.CreatedAfter);
        Assert.Empty(FolderRollback.Apply(f, plan));

        Assert.Equal("A du matin", ShareText("A.txt"));
        Assert.Equal("B du matin", ShareText("B.txt"));
        Assert.Equal("créé après", ShareText("C.txt"));
        Assert.Equal(3, f.ListVersions(a.FileId).Count); // rien n'est perdu : les versions chiffrées restent dans l'historique
        _ = a3;
    }
}
