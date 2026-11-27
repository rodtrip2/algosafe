using System.Text;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Sync;
using Xunit.Abstractions;

namespace Algosafe.Agent.Tests;

/// <summary>
/// Essai réel de Cloud Files sous Windows (exécuté par la CI Windows). DPAPI-NG est simulé, car les
/// machines de CI ne sont pas dans un domaine ; tout le reste (espaces réservés, ouverture à la demande,
/// renvoi chiffré, effacement de la copie en clair) passe par Windows.
/// </summary>
public class CloudFilesTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "algosafe-cf-" + Guid.NewGuid().ToString("N")[..8]);
    private FolderAgent? _agent;

    public void Dispose()
    {
        _agent?.Dispose();
        try { CloudFiles.SyncRoot.Unregister(Path.Combine(_base, "local", "Essai")); } catch (IOException) { }
    }

    [Fact]
    public void PlaceholdersOpenOnDemandAndChangesGoBackEncrypted()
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
            folder.Write("Bonjour été.txt", new MemoryStream(Encoding.UTF8.GetBytes("contenu fictif")), DateTimeOffset.UtcNow);
        }

        CloudFiles.SyncRoot.AllowOwnProcessReads = true; // ici, c'est l'essai lui-même qui ouvre les fichiers
        var config = new AgentConfig { LocalRoot = Path.Combine(_base, "local"), PurgeMinutes = 0 };
        _agent = new FolderAgent(new FolderLink(folderPath, "Essai"), config, protector, output.WriteLine);
        _agent.SyncNow();
        var local = Path.Combine(_base, "local", "Essai", "Bonjour été.txt");
        Assert.True(File.Exists(local), "l'espace réservé doit apparaître");
        Assert.Equal(14, new FileInfo(local).Length);

        // Plusieurs passages de synchronisation ne doivent pas déchiffrer un fichier que personne n'a ouvert.
        _agent.SyncNow();
        _agent.SyncNow();
        var view = new CloudFiles.CloudFilesView(Path.Combine(_base, "local", "Essai"), () => false);
        Assert.False(view.Enumerate().Single().IsHydrated, "l'agent a déchiffré un fichier que personne n'a ouvert");

        // Lecture : Windows appelle FETCH_DATA, l'agent déchiffre.
        Assert.Equal("contenu fictif", File.ReadAllText(local));

        // Modification locale : renvoyée chiffrée sous le même identifiant.
        File.WriteAllText(local, "modifié localement");
        _agent.SyncNow();
        var secs = Directory.GetFiles(folderPath, "*.sec");
        Assert.Single(secs);
        Assert.DoesNotContain("modifié", Encoding.Latin1.GetString(File.ReadAllBytes(secs[0])));

        // Nouveau fichier créé dans l'Explorateur.
        File.WriteAllText(Path.Combine(_base, "local", "Essai", "Nouveau.txt"), "créé localement");
        _agent.SyncNow();
        Assert.Equal(2, Directory.GetFiles(folderPath, "*.sec").Length);

        // Effacement de la copie en clair (délai réglé à 0 pour l'essai) : le fichier redevient un espace réservé.
        _agent.SyncNow();
        _agent.SyncNow();
        output.WriteLine("Statut : " + _agent.LastStatus);
        Assert.Equal("modifié localement", File.ReadAllText(local)); // se rouvre à la demande

        // Renommage dans l'Explorateur : répercuté sur le partage (même identifiant).
        var renamed = Path.Combine(_base, "local", "Essai", "Renommé.txt");
        File.Move(local, renamed);
        _agent.SyncNow();
        Assert.Equal(2, Directory.GetFiles(folderPath, "*.sec").Length);
        using (var check = new SecureFolder(folderPath, FolderJournal.Load(folderPath),
                   FolderKeys.Unlock(FolderJournal.Load(folderPath).Current, protector), identities.OpenOwn(protector), protector.CurrentUserSid))
        {
            var names = check.List().Select(e => e.Name).Order().ToList();
            Assert.Equal(["Nouveau.txt", "Renommé.txt"], names);
        }

        // Suppression : le fichier part dans la corbeille du dossier.
        File.Delete(renamed);
        _agent.SyncNow();
        Assert.Single(Directory.GetFiles(folderPath, "*.sec"));
        Assert.Single(Directory.GetFiles(Path.Combine(folderPath, ".algosafe", "corbeille")));
    }
}
