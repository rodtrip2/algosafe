using System.Text;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    [Fact]
    public void DamagedStateFallsBackToTheBackup()
    {
        var path = Path.Combine(TestData.TempDir(), "etat.json");
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("Note.txt", "v1");
        claire.Reconcile();
        claire.State.Save(path);
        claire.State.Save(path); // le précédent enregistrement devient la copie de secours
        Assert.True(File.Exists(path + ".bak"));

        File.WriteAllBytes(path, new byte[64]); // coupure de courant : fichier rempli de zéros
        var loaded = SyncState.Load(path);
        Assert.NotNull(loaded.Recovered);
        Assert.Single(loaded.Items);

        File.WriteAllText(path + ".bak", "{ tronqué");
        var rebuilt = SyncState.Load(path);
        Assert.NotNull(rebuilt.Recovered);
        Assert.Empty(rebuilt.Items);
    }

    [Fact]
    public void LostStateLosesNothingOnThisPc()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        for (int i = 0; i < 4; i++) cv.UserWrites($"Fiche {i}.txt", $"contenu {i}");
        claire.Reconcile();
        var (marc, mv) = Agent(_marcFolder, "Marc");
        marc.Reconcile();
        mv.Open(marc, "Fiche 1.txt");
        mv.Open(marc, "Fiche 2.txt");
        mv.UserWrites("Fiche 2.txt", "modifié par Marc, jamais envoyé");

        // L'état de Marc est perdu (fichier abîmé, sans copie de secours).
        var path = Path.Combine(TestData.TempDir(), "etat.json");
        File.WriteAllText(path, "");
        var rebuilt = new SyncEngine(_marcFolder, mv, SyncState.Load(path), "Marc", _clock);
        mv.Engine = rebuilt;
        var actions = rebuilt.Reconcile();
        Assert.DoesNotContain(actions, a => a.Kind is SyncActionKind.Error or SyncActionKind.DeletedRemote or SyncActionKind.DeletedLocal);
        rebuilt.Reconcile();

        Assert.Equal(4, _marcFolder.List().Count); // ni doublon ni suppression
        Assert.Equal(4, mv.Files.Count);
        var f2 = _marcFolder.List().Single(e => e.Name == "Fiche 2.txt");
        using var ms = new MemoryStream();
        _marcFolder.DecryptTo(f2.FileId, ms);
        Assert.Equal("modifié par Marc, jamais envoyé", Encoding.UTF8.GetString(ms.ToArray()));
        Assert.Equal("contenu 1", mv.Text("Fiche 1.txt"));
    }
}
