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
[Collection(CloudFilesCollection.Name)]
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
        var link = new FolderLink(folderPath, "Essai");
        _agent = new FolderAgent(link, config, protector, output.WriteLine);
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
        Assert.Single(Directory.GetFiles(Path.Combine(folderPath, ".algosafe", "corbeille"), "*.sec"));

        // Retrait du dossier de ce poste : l'agent est arrêté, puis la racine désinscrite (Windows efface alors les
        // fichiers jamais ouverts). Un passage demandé ensuite ne doit rien supprimer du partage.
        _agent.SyncNow(); // copie en clair effacée (délai 0) : le fichier restant redevient un espace réservé
        _agent.Dispose();
        CloudFiles.SyncRoot.Unregister(Path.Combine(_base, "local", "Essai"));
        _agent.SyncNow();
        Assert.Single(Directory.GetFiles(folderPath, "*.sec"));
        Assert.Single(Directory.GetFiles(Path.Combine(folderPath, ".algosafe", "corbeille"), "*.sec"));

        // Le dossier revient sur ce poste (ré-ajout, réinstallation) : les fichiers effacés par Windows sont recréés
        // depuis le partage, jamais mis dans la corbeille du partage.
        link.ForgetRemovedPlaceholders(Path.Combine(_base, "local", "Essai"));
        _agent = new FolderAgent(link, config, protector, output.WriteLine);
        _agent.SyncNow();
        output.WriteLine("Statut après retour : " + _agent.LastStatus);
        Assert.Single(Directory.GetFiles(folderPath, "*.sec"));
        Assert.Single(Directory.GetFiles(Path.Combine(folderPath, ".algosafe", "corbeille"), "*.sec"));
        Assert.True(File.Exists(Path.Combine(_base, "local", "Essai", "Nouveau.txt")), "le fichier doit revenir sur le poste");
        Assert.Equal("créé localement", File.ReadAllText(Path.Combine(_base, "local", "Essai", "Nouveau.txt")));
    }

    [Fact]
    public void LargeFileOpensInSeveralBlocksAndGoesBackEncrypted()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 16299)) { output.WriteLine("Windows 10 1709+ requis : essai ignoré."); return; }

        var share = Path.Combine(_base, "partage");
        var folderPath = Path.Combine(share, "Essai");
        Directory.CreateDirectory(folderPath);
        var protector = new InsecureSimulationProtector("S-1-5-21-1-1-1-1001");
        var identities = new IdentityStore(Path.Combine(share, ".algosafe-annuaire"));
        identities.Create(protector);
        var (recovery, _, _) = RecoveryKeys.Generate("Essai", new Argon2Parameters(1024, 1, 1));
        var content = new byte[5 * 1024 * 1024 + 4321]; // plusieurs blocs de 1 Mio, dernier bloc partiel
        new Random(7).NextBytes(content);
        using (var key = identities.OpenOwn(protector))
        {
            var (record, ring) = FolderKeys.Create(protector, key, [recovery]);
            FolderJournal.Create(folderPath, record);
            using var folder = new SecureFolder(folderPath, FolderJournal.Load(folderPath), ring, identities.OpenOwn(protector), protector.CurrentUserSid);
            folder.Write("Grand fichier fictif.bin", new MemoryStream(content), DateTimeOffset.UtcNow);
        }

        CloudFiles.SyncRoot.AllowOwnProcessReads = true;
        var config = new AgentConfig { LocalRoot = Path.Combine(_base, "local"), PurgeMinutes = 0 };
        _agent = new FolderAgent(new FolderLink(folderPath, "Essai"), config, protector, output.WriteLine);
        _agent.SyncNow();
        var local = Path.Combine(_base, "local", "Essai", "Grand fichier fictif.bin");
        Assert.Equal(content.Length, new FileInfo(local).Length);
        Assert.Equal(content, File.ReadAllBytes(local));

        // Modifié localement (un octet au milieu) : renvoyé, puis relu depuis le partage à l'identique.
        content[3 * 1024 * 1024] ^= 0xFF;
        File.WriteAllBytes(local, content);
        _agent.SyncNow();
        using var check = new SecureFolder(folderPath, FolderJournal.Load(folderPath),
            FolderKeys.Unlock(FolderJournal.Load(folderPath).Current, protector), identities.OpenOwn(protector), protector.CurrentUserSid);
        var back = new MemoryStream();
        check.DecryptTo(check.List().Single().FileId, back);
        Assert.Equal(content, back.ToArray());
    }

    [Fact]
    public void SubfoldersAndOfflineModeWorkInExplorer()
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
            folder.CreateDirectory("Comptes rendus");
            folder.Write("Comptes rendus/Janvier.txt", new MemoryStream(Encoding.UTF8.GetBytes("réunion fictive")), DateTimeOffset.UtcNow);
        }
        SecureFolder Check() => new(folderPath, FolderJournal.Load(folderPath),
            FolderKeys.Unlock(FolderJournal.Load(folderPath).Current, protector), identities.OpenOwn(protector), protector.CurrentUserSid);

        CloudFiles.SyncRoot.AllowOwnProcessReads = true;
        var root = Path.Combine(_base, "local", "Essai");
        _agent = new FolderAgent(new FolderLink(folderPath, "Essai"), new AgentConfig { LocalRoot = Path.Combine(_base, "local"), PurgeMinutes = 0 },
            protector, output.WriteLine);
        _agent.SyncNow();
        output.WriteLine("Déclarée à l'Explorateur (états sur les icônes) : " + CloudFiles.ShellSyncRoot.IsRegistered(root));
        var view = new CloudFiles.CloudFilesView(root, () => false);
        Assert.Equal(["Comptes rendus"], view.EnumerateDirectories().Select(d => d.Path));
        Assert.NotNull(view.EnumerateDirectories().Single().DirId);
        Assert.False(view.Enumerate().Single().IsHydrated);
        Assert.Equal("réunion fictive", File.ReadAllText(Path.Combine(root, "Comptes rendus", "Janvier.txt")));

        // Nouveau dossier créé dans l'Explorateur, avec un fichier.
        Directory.CreateDirectory(Path.Combine(root, "Nouveau dossier"));
        File.WriteAllText(Path.Combine(root, "Nouveau dossier", "Note.txt"), "créée localement");
        _agent.SyncNow();
        using (var f = Check())
        {
            Assert.Equal(["Comptes rendus", "Nouveau dossier"], f.ListDirectories().Select(d => d.Path).Order());
            Assert.Contains(f.List(), e => e.Name == "Nouveau dossier/Note.txt");
        }
        Assert.DoesNotContain(Directory.GetDirectories(folderPath), d => Path.GetFileName(d).Contains("Nouveau"));

        // Renommage du dossier, puis déplacement d'un fichier d'un dossier à l'autre.
        Directory.Move(Path.Combine(root, "Nouveau dossier"), Path.Combine(root, "Notes"));
        _agent.SyncNow();
        File.Move(Path.Combine(root, "Comptes rendus", "Janvier.txt"), Path.Combine(root, "Notes", "Janvier.txt"));
        _agent.SyncNow();
        using (var f = Check())
        {
            Assert.Equal(["Comptes rendus", "Notes"], f.ListDirectories().Select(d => d.Path).Order());
            Assert.Equal(["Notes/Janvier.txt", "Notes/Note.txt"], f.List().Select(e => e.Name).Order());
        }

        // Disponible hors ligne sur un disque sans BitLocker : mode parano imposé, rien de déchiffré d'avance.
        _agent.SyncNow(); // efface les copies en clair (délai 0)
        Assert.All(view.Enumerate(), x => Assert.False(x.IsHydrated));
        try
        {
            DiskEncryption.TestOverride = _ => false;
            _agent.KeepOffline = true;
            Assert.True(_agent.ParanoidForced);
            Assert.True(_agent.Paranoid);
            _agent.SyncNow();
            Assert.All(view.Enumerate(), x => Assert.False(x.IsHydrated, x.Name + " ne devrait pas être en clair (disque sans BitLocker)"));
            // Rien n'est gardé en clair : pas de coche verte pleine dans l'Explorateur.
            Assert.All(view.Enumerate(), x => Assert.False(x.Pinned, x.Name + " ne devrait pas être « toujours conservé » en mode parano"));
            Assert.False(view.RootPinned);
            _agent.KeepOffline = false;

            // Avec BitLocker : tout est déchiffré sur le poste et y reste.
            DiskEncryption.TestOverride = _ => true;
            _agent.KeepOffline = true;
            Assert.False(_agent.Paranoid);
            _agent.SyncNow();
            Assert.All(view.Enumerate(), x => Assert.True(x.IsHydrated, x.Name + " devrait être disponible hors ligne"));
            _agent.SyncNow();
            Assert.All(view.Enumerate(), x => Assert.True(x.IsHydrated));
            // Icône « toujours conservé sur cet appareil » (coche verte pleine) sur le dossier et ses fichiers.
            Assert.True(view.RootPinned, "le dossier disponible hors ligne doit être « toujours conservé »");
            Assert.All(view.Enumerate(), x => Assert.True(x.Pinned, x.Name + " devrait être « toujours conservé »"));
            _agent.KeepOffline = false;
            _agent.SyncNow();
            Assert.False(view.RootPinned, "plus hors ligne : « toujours conserver » doit être retiré");
            Assert.All(view.Enumerate(), x => Assert.False(x.Pinned, x.Name + " ne devrait plus être « toujours conservé »"));
        }
        finally { DiskEncryption.TestOverride = null; }

        // Suppression d'un dossier : il part dans la corbeille avec son contenu.
        Directory.Delete(Path.Combine(root, "Notes"), recursive: true);
        _agent.SyncNow();
        using (var f = Check())
        {
            Assert.Equal(["Comptes rendus"], f.ListDirectories().Select(d => d.Path));
            Assert.Empty(f.List());
        }
        output.WriteLine("Statut : " + _agent.LastStatus);
    }
}
