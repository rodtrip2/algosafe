using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    private string Text(SecureFolder f, string name)
    {
        var ms = new MemoryStream();
        f.DecryptTo(f.List().Single(e => e.Name == name).FileId, ms);
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    [Fact]
    public void ConflictCanBeResolvedAfterwardsEitherWay()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserCreatesDir("Notes");
        cv.UserWrites("Notes/plan.txt", "v1");
        cv.UserWrites("autre.txt", "v1");
        claire.Reconcile(); marc.Reconcile();
        // Modifications des deux côtés : la version de Marc devient une copie de conflit.
        mv.Open(marc, "Notes/plan.txt"); mv.Open(marc, "autre.txt");
        cv.UserWrites("Notes/plan.txt", "Claire"); cv.UserWrites("autre.txt", "Claire");
        claire.Reconcile();
        _clock.Advance(TimeSpan.FromMinutes(1));
        mv.UserWrites("Notes/plan.txt", "Marc"); mv.UserWrites("autre.txt", "Marc");
        marc.Reconcile();

        var pairs = Conflicts.Find(_marcFolder.List());
        Assert.Equal(2, pairs.Count);
        Assert.All(pairs, p => Assert.Equal("Marc", p.User));

        var plan = pairs.Single(p => p.Original.Name == "Notes/plan.txt");
        var id = plan.Original.FileId;
        Conflicts.KeepCopy(_marcFolder, plan);
        Assert.Equal("Marc", Text(_marcFolder, "Notes/plan.txt"));
        Assert.Equal(id, _marcFolder.List().Single(e => e.Name == "Notes/plan.txt").FileId);

        Conflicts.KeepShared(_marcFolder, pairs.Single(p => p.Original.Name == "autre.txt"));
        Assert.Equal("Claire", Text(_marcFolder, "autre.txt"));
        Assert.Empty(Conflicts.Find(_marcFolder.List()));

        // Les postes suivent : plus de copie de conflit, contenu choisi.
        claire.Reconcile();
        Assert.DoesNotContain(cv.Files.Keys, k => k.Contains("conflit"));
        cv.Open(claire, "Notes/plan.txt");
        Assert.Equal("Marc", cv.Text("Notes/plan.txt"));
    }
}
