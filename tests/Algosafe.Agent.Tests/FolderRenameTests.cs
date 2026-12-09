using System.Text;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Sync;
using Xunit.Abstractions;

namespace Algosafe.Agent.Tests;

/// <summary>
/// Renommage d'un dossier Algosafe (0.37.0), avec de vraies racines Cloud Files (CI Windows) : nom signé, dossier du
/// partage et copie locale renommés, puis un autre poste qui retrouve le dossier et renomme sa copie.
/// </summary>
[Collection(CloudFilesCollection.Name)]
public class FolderRenameTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "algosafe-ren-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<FolderAgent> _agents = [];

    public void Dispose()
    {
        Places.TestRoots.Clear();
        foreach (var a in _agents) { try { a.Dispose(); } catch { } }
        foreach (var root in new[] { "pc1", "pc2" })
            foreach (var name in new[] { "Essai", "Réunions" })
                try { CloudFiles.SyncRoot.Unregister(Path.Combine(_base, root, name)); } catch (IOException) { }
    }

    private FolderAgent Start(FolderLink link, AgentConfig config, IMemberKeyProtector protector, List<FolderAgent.Relocation> asked)
    {
        var agent = new FolderAgent(link, config, protector, output.WriteLine);
        agent.RelocationNeeded += (_, r) => asked.Add(r);
        _agents.Add(agent);
        return agent;
    }

    private void Stop(FolderAgent agent)
    {
        _agents.Remove(agent);
        agent.Dispose();
    }

    [Fact]
    public void AdministratorRenamesAndOtherPcFollows()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299)) { output.WriteLine("Windows 10 1709+ requis : essai ignoré."); return; }

        var share = Path.Combine(_base, "partage");
        var folderPath = Path.Combine(share, "Essai");
        Directory.CreateDirectory(folderPath);
        var protector = new InsecureSimulationProtector("S-1-5-21-1-1-1-1001");
        var identities = new IdentityStore(Path.Combine(share, ".algosafe-annuaire"));
        identities.Create(protector);
        var (recovery, _, _) = RecoveryKeys.Generate("Essai", new Argon2Parameters(1024, 1, 1));
        using (var key = identities.OpenOwn(protector))
        {
            var (record, ring) = FolderKeys.Create(protector, key, [recovery]);
            FolderJournal.Create(folderPath, record);
            using var folder = new SecureFolder(folderPath, FolderJournal.Load(folderPath), ring, identities.OpenOwn(protector), protector.CurrentUserSid);
            folder.Write("Compte rendu.txt", new MemoryStream(Encoding.UTF8.GetBytes("contenu fictif")), DateTimeOffset.UtcNow);
        }
        CloudFiles.SyncRoot.AllowOwnProcessReads = true;

        // Poste 1 : la propriétaire renomme.
        var pc1 = new AgentConfig { LocalRoot = Path.Combine(_base, "pc1"), PurgeMinutes = 0 };
        var link1 = new FolderLink(folderPath, "Essai") { LastName = "Essai" };
        pc1.Folders.Add(link1);
        var asked = new List<FolderAgent.Relocation>();
        var agent = Start(link1, pc1, protector, asked);
        agent.SyncNow();
        // Copie de ce lien pour le poste 2, avant renommage (il ne sait encore rien).
        var link2 = link1 with { };
        link2.LastName = "Essai";

        agent.Rename("Réunions");
        Assert.Equal("Réunions", agent.FolderName);
        var r = Assert.Single(asked);
        Assert.True(r.MoveShare);
        Assert.Equal(Path.Combine(share, "Réunions"), r.SharePath);
        Assert.Equal("Réunions", r.LocalName);

        Stop(agent);
        var (moved, problems) = FolderRelocation.Apply(pc1, link1, r, output.WriteLine);
        Assert.Empty(problems);
        Assert.Equal(Path.Combine(share, "Réunions"), moved.SharePath);
        Assert.Equal("Réunions", moved.LocalName);
        Assert.Equal("Réunions", moved.LastName);
        Assert.False(Directory.Exists(folderPath));
        Assert.True(FolderJournal.Exists(moved.SharePath));

        asked.Clear();
        agent = Start(moved, pc1, protector, asked);
        agent.SyncNow();
        Assert.Empty(asked); // tout est déjà au bon nom
        // Rien n'a été pris pour supprimé : le fichier est toujours sur le partage, pas dans sa corbeille.
        Assert.Single(Directory.GetFiles(moved.SharePath, "*.sec"));
        var trash = Path.Combine(moved.SharePath, ".algosafe", "corbeille");
        Assert.True(!Directory.Exists(trash) || Directory.GetFiles(trash).Length == 0, "fichier mis à la corbeille par le renommage");
        Assert.Equal("contenu fictif", File.ReadAllText(Path.Combine(_base, "pc1", "Réunions", "Compte rendu.txt")));
        Stop(agent);

        // Poste 2 : son lien désigne encore « Essai », qui n'existe plus sur le partage.
        // Les deux « postes » de l'essai sont le même compte : l'état de synchronisation (par identifiant du dossier, dans
        // %LOCALAPPDATA%) du poste 1 est effacé, comme sur un vrai second poste dont la copie locale est vide.
        File.Delete(Path.Combine(AgentConfig.AppData, "etat", link2.FolderId + ".json"));
        var pc2 = new AgentConfig { LocalRoot = Path.Combine(_base, "pc2"), PurgeMinutes = 0 };
        pc2.Folders.Add(link2);
        agent = Start(link2, pc2, protector, asked);
        agent.SyncNow();
        r = Assert.Single(asked);
        Assert.False(r.MoveShare);
        Assert.Equal(Path.Combine(share, "Réunions"), r.SharePath);
        Stop(agent);
        (moved, problems) = FolderRelocation.Apply(pc2, link2, r, output.WriteLine);
        Assert.Empty(problems);
        pc2.Folders[0] = moved;

        // Rouvert au nouvel emplacement : le nom signé fait renommer la copie locale.
        asked.Clear();
        agent = Start(moved, pc2, protector, asked);
        agent.SyncNow();
        r = Assert.Single(asked);
        Assert.Equal("Réunions", r.LocalName);
        Stop(agent);
        (moved, problems) = FolderRelocation.Apply(pc2, moved, r, output.WriteLine);
        Assert.Empty(problems);
        Assert.Equal("Réunions", moved.LocalName);
        agent = Start(moved, pc2, protector, asked);
        agent.SyncNow();
        Assert.Equal("contenu fictif", File.ReadAllText(Path.Combine(_base, "pc2", "Réunions", "Compte rendu.txt")));
    }

    [Fact]
    public void LocalNameChosenApartIsKept()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299)) { output.WriteLine("Windows 10 1709+ requis : essai ignoré."); return; }

        var share = Path.Combine(_base, "partage");
        var folderPath = Path.Combine(share, "Essai");
        Directory.CreateDirectory(folderPath);
        var protector = new InsecureSimulationProtector("S-1-5-21-1-1-1-1001");
        var identities = new IdentityStore(Path.Combine(share, ".algosafe-annuaire"));
        identities.Create(protector);
        var (recovery, _, _) = RecoveryKeys.Generate("Essai", new Argon2Parameters(1024, 1, 1));
        using (var key = identities.OpenOwn(protector))
        {
            var (record, ring) = FolderKeys.Create(protector, key, [recovery]);
            ring.Dispose();
            FolderJournal.Create(folderPath, record);
        }
        CloudFiles.SyncRoot.AllowOwnProcessReads = true;

        // Nom choisi sur ce poste : « Réunions » (différent du nom du dossier, « Essai »).
        var pc1 = new AgentConfig { LocalRoot = Path.Combine(_base, "pc1"), PurgeMinutes = 0 };
        var link = new FolderLink(folderPath, "Réunions") { LastName = "Essai" };
        pc1.Folders.Add(link);
        var asked = new List<FolderAgent.Relocation>();
        var agent = Start(link, pc1, protector, asked);
        agent.SyncNow();
        agent.Rename("Comptes rendus");
        var r = Assert.Single(asked);
        Assert.True(r.MoveShare);
        Assert.Equal("Réunions", r.LocalName); // gardé
        Stop(agent);
        var (moved, problems) = FolderRelocation.Apply(pc1, link, r, output.WriteLine);
        Assert.Empty(problems);
        Assert.Equal("Réunions", moved.LocalName);
        Assert.Equal("Comptes rendus", moved.LastName);
        Assert.Equal(Path.Combine(share, "Comptes rendus"), moved.SharePath);
    }

    [Fact]
    public void FolderRenamedByHandOnTheShareGetsItsNameBack()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299)) { output.WriteLine("Windows 10 1709+ requis : essai ignoré."); return; }

        var share = Path.Combine(_base, "partage");
        var folderPath = Path.Combine(share, "Essai");
        Directory.CreateDirectory(folderPath);
        var protector = new InsecureSimulationProtector("S-1-5-21-1-1-1-1001");
        var identities = new IdentityStore(Path.Combine(share, ".algosafe-annuaire"));
        identities.Create(protector);
        var (recovery, _, _) = RecoveryKeys.Generate("Essai", new Argon2Parameters(1024, 1, 1));
        using (var key = identities.OpenOwn(protector))
        {
            var (record, ring) = FolderKeys.Create(protector, key, [recovery]);
            ring.Dispose();
            FolderJournal.Create(folderPath, record);
        }
        CloudFiles.SyncRoot.AllowOwnProcessReads = true;
        var pc1 = new AgentConfig { LocalRoot = Path.Combine(_base, "pc1"), PurgeMinutes = 0 };
        var link = new FolderLink(folderPath, "Essai") { LastName = "Essai" };
        pc1.Folders.Add(link);
        var asked = new List<FolderAgent.Relocation>();
        var agent = Start(link, pc1, protector, asked);
        agent.SyncNow();
        Stop(agent);

        // Quelqu'un renomme le dossier à la main sur le serveur.
        Directory.Move(folderPath, Path.Combine(share, "À la main"));
        agent = Start(link, pc1, protector, asked);
        agent.SyncNow();
        var r = Assert.Single(asked);
        Assert.Equal(Path.Combine(share, "À la main"), r.SharePath); // suivi
        Assert.Equal("Essai", r.LocalName);                          // sans changer de nom sur le poste
        Stop(agent);
        var (moved, problems) = FolderRelocation.Apply(pc1, link, r, output.WriteLine);
        Assert.Empty(problems);
        pc1.Folders[0] = moved;

        // L'agent de l'administratrice lui redonne son nom.
        asked.Clear();
        agent = Start(moved, pc1, protector, asked);
        agent.SyncNow();
        r = Assert.Single(asked);
        Assert.True(r.MoveShare);
        Assert.Equal(folderPath, r.SharePath);
        Stop(agent);
        (moved, problems) = FolderRelocation.Apply(pc1, moved, r, output.WriteLine);
        Assert.Empty(problems);
        Assert.Equal(folderPath, moved.SharePath);
        Assert.True(FolderJournal.Exists(folderPath));
        Assert.Equal("Essai", moved.LocalName);
    }

    /// <summary>Dossier de Claire sous <c>partage\Algosafe\Essai</c>, ouvert une fois par le poste 1 (0.38.0).</summary>
    private (string Share, FolderLink Link, AgentConfig Config, InsecureSimulationProtector Protector) MovableFolder()
    {
        var share = Path.Combine(_base, "partage");
        var folderPath = Path.Combine(share, "Algosafe", "Essai");
        Directory.CreateDirectory(folderPath);
        var protector = new InsecureSimulationProtector("S-1-5-21-1-1-1-1001");
        var identities = new IdentityStore(Path.Combine(share, ".algosafe-annuaire"));
        identities.Create(protector);
        var (recovery, _, _) = RecoveryKeys.Generate("Essai", new Argon2Parameters(1024, 1, 1));
        using (var key = identities.OpenOwn(protector))
        {
            var (record, ring) = FolderKeys.Create(protector, key, [recovery]);
            FolderJournal.Create(folderPath, record);
            using var folder = new SecureFolder(folderPath, FolderJournal.Load(folderPath), ring, identities.OpenOwn(protector), protector.CurrentUserSid);
            folder.Write("Compte rendu.txt", new MemoryStream(Encoding.UTF8.GetBytes("contenu fictif")), DateTimeOffset.UtcNow);
        }
        CloudFiles.SyncRoot.AllowOwnProcessReads = true;
        var pc1 = new AgentConfig { LocalRoot = Path.Combine(_base, "pc1"), PurgeMinutes = 0, Directory = Path.Combine(share, ".algosafe-annuaire") };
        var link = new FolderLink(folderPath, "Essai") { LastName = "Essai" };
        pc1.Folders.Add(link);
        var agent = Start(link, pc1, protector, []);
        agent.SyncNow();
        Stop(agent);
        return (share, link, pc1, protector);
    }

    [Fact]
    public void FolderMovedElsewhereOnTheShareIsFollowed()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299)) { output.WriteLine("Windows 10 1709+ requis : essai ignoré."); return; }

        var (share, link, pc1, protector) = MovableFolder();
        // Quelqu'un range le dossier ailleurs sur le serveur (autre dossier parent).
        var moved = Path.Combine(share, "Archives", "Essai");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        Directory.Move(link.SharePath, moved);

        var asked = new List<FolderAgent.Relocation>();
        var agent = Start(link, pc1, protector, asked);
        agent.SyncNow();
        var r = Assert.Single(asked);
        Assert.False(r.MoveShare);
        Assert.Equal(moved, r.SharePath);
        Assert.Equal("Essai", r.LocalName);
        Stop(agent);
        var (followed, problems) = FolderRelocation.Apply(pc1, link, r, output.WriteLine);
        Assert.Empty(problems);
        Assert.Equal(moved, followed.SharePath);
        Assert.Equal("Essai", followed.LocalName);
        pc1.Folders[0] = followed;

        // Rouvert au nouvel emplacement : rien n'a été pris pour supprimé.
        asked.Clear();
        agent = Start(followed, pc1, protector, asked);
        agent.SyncNow();
        Assert.Empty(asked);
        Assert.False(agent.HasProblem, agent.LastStatus);
        Assert.Single(Directory.GetFiles(moved, "*.sec"));
        Assert.Equal("contenu fictif", File.ReadAllText(Path.Combine(_base, "pc1", "Essai", "Compte rendu.txt")));
    }

    [Fact]
    public void TwoCopiesAreNotFollowedAndRelatedPathsMoveWithTheShare()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299)) { output.WriteLine("Windows 10 1709+ requis : essai ignoré."); return; }

        var (share, link, pc1, protector) = MovableFolder();
        Directory.CreateDirectory(Path.Combine(share, "A"));
        Directory.CreateDirectory(Path.Combine(share, "B"));
        CopyDirectory(link.SharePath, Path.Combine(share, "B", "Essai"));
        Directory.Move(link.SharePath, Path.Combine(share, "A", "Essai"));

        var asked = new List<FolderAgent.Relocation>();
        var agent = Start(link, pc1, protector, asked);
        agent.SyncNow();
        Assert.Empty(asked); // deux copies : à choisir
        Assert.Equal(2, agent.MovedCopies.Count);
        Assert.True(agent.ShareMissing);
        Assert.True(agent.HasProblem);
        Stop(agent);

        // Changement à la main (même chemin que la fenêtre) vers un autre partage : l'annuaire déménagé suit.
        var other = Path.Combine(_base, "autre-partage");
        Directory.CreateDirectory(Path.Combine(other, "Algosafe"));
        Directory.Move(Path.Combine(share, "A", "Essai"), Path.Combine(other, "Algosafe", "Essai"));
        Directory.Move(Path.Combine(share, ".algosafe-annuaire"), Path.Combine(other, ".algosafe-annuaire"));
        var target = Path.Combine(other, "Algosafe", "Essai");
        var (followed, problems) = FolderRelocation.Apply(pc1, link, new FolderAgent.Relocation(target, false, "Essai", "Essai"), output.WriteLine);
        Assert.Empty(problems);
        Assert.Equal(target, followed.SharePath);
        Assert.Equal(Path.Combine(other, ".algosafe-annuaire"), pc1.Directory);
    }

    [Fact]
    public void FolderMovedByHandIsPutBackWhenItsLocationIsSigned()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299)) { output.WriteLine("Windows 10 1709+ requis : essai ignoré."); return; }

        var (share, link, pc1, protector) = MovableFolder();
        Places.TestRoots.Add(share); // le partage simulé tient lieu de \\serveur\partage
        var original = link.SharePath;
        var asked = new List<FolderAgent.Relocation>();
        var agent = Start(link, pc1, protector, asked);
        agent.SyncNow();
        agent.SetMoveControl(Algosafe.Core.Keys.FolderKeys.MoveByOwner, null);
        Assert.Equal("Algosafe", agent.Current!.Location);
        Assert.Equal(Algosafe.Core.Keys.FolderKeys.ControlledFormat, agent.Current.Format);
        Stop(agent);

        // Rangé à la main ailleurs : suivi, puis remis en place par l'agent de la propriétaire.
        var moved = Path.Combine(share, "Archives", "Essai");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        Directory.Move(original, moved);
        asked.Clear();
        agent = Start(link, pc1, protector, asked);
        agent.SyncNow();
        var r = Assert.Single(asked);
        Assert.Equal(moved, r.SharePath);
        Stop(agent);
        var (followed, problems) = FolderRelocation.Apply(pc1, link, r, output.WriteLine);
        Assert.Empty(problems);
        pc1.Folders[0] = followed;

        asked.Clear();
        agent = Start(followed, pc1, protector, asked);
        agent.SyncNow();
        Assert.True(agent.PlaceRefused);
        r = Assert.Single(asked);
        Assert.True(r.MoveShare);
        Assert.Equal(original, r.SharePath);
        Stop(agent);
        (followed, problems) = FolderRelocation.Apply(pc1, followed, r, output.WriteLine);
        Assert.Empty(problems);
        Assert.True(Directory.Exists(original));

        // Déplacé par Algosafe : emplacement signé, plus rien à remettre en place.
        pc1.Folders[0] = followed;
        asked.Clear();
        agent = Start(followed, pc1, protector, asked);
        agent.SyncNow();
        Assert.False(agent.PlaceRefused, agent.LastStatus);
        agent.MoveTo(Path.Combine(share, "Archives"));
        r = Assert.Single(asked);
        Assert.Equal(moved, r.SharePath);
        Assert.Equal("Archives", agent.Current!.Location);
        Stop(agent);
        (followed, problems) = FolderRelocation.Apply(pc1, followed, r, output.WriteLine);
        Assert.Empty(problems);
        pc1.Folders[0] = followed;
        asked.Clear();
        agent = Start(followed, pc1, protector, asked);
        agent.SyncNow();
        Assert.Empty(asked);
        Assert.False(agent.PlaceRefused, agent.LastStatus);
        Assert.True(File.Exists(Path.Combine(share, "Algosafe", FolderAgent.MoveHints, followed.FolderId + ".txt")));
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyDirectory(d, Path.Combine(to, Path.GetFileName(d)));
    }
}

/// <summary>
/// Les essais qui déclarent des racines Cloud Files partagent le fournisseur du processus (même identifiant, lectures
/// autorisées par l'essai lui-même) : ils ne tournent pas en même temps.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class CloudFilesCollection
{
    public const string Name = "Racines Cloud Files";
}
