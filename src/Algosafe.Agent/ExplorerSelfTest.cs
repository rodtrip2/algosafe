using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Algosafe.Agent.CloudFiles;
using Algosafe.Core.Diagnostics;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Sync;
using static Algosafe.Core.Diagnostics.SelfTestRun;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Essais du dossier local dans l'Explorateur, avec le vrai Cloud Files de ce poste : fichiers visibles, déchiffrés à l'ouverture
/// par un autre programme, renvoyés chiffrés, effacés du poste ensuite, et partage perdu puis retrouvé.
/// </summary>
internal sealed class ExplorerSelfTest(SelfTestRun run, string work, string share, string localRoot, string name,
    IMemberKeyProtector protector, IdentityStore identities)
{
    private const string Small = "Bonjour été.txt", Big = "Grand fichier.bin";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly string _folder = Path.Combine(share, "Essai Explorateur");
    private readonly string _local = Path.Combine(localRoot, name);
    private readonly byte[] _smallContent = "contenu fictif, été"u8.ToArray();
    private readonly byte[] _bigContent = RandomNumberGenerator.GetBytes(5 * 1024 * 1024 + 4321); // plusieurs blocs, le dernier incomplet
    private readonly List<string> _log = [];
    private FolderAgent? _agent;

    public void Run()
    {
        run.Group(T("Dossier dans l'Explorateur", "Folder in Explorer"));
        try
        {
            if (!run.Check(T("Déclarer le dossier et afficher ses fichiers", "Register the folder and show its files"), Start))
            {
                run.Check(T("Essais suivants de l'Explorateur", "Following Explorer tests"), () => throw new SelfTestSkippedException(T("le dossier local n'a pas pu être ouvert", "the local folder could not be opened")));
                return;
            }
            Tests();
        }
        finally
        {
            _agent?.Dispose();
            // Le déroulé de l'agent n'est utile que s'il y a un échec ici.
            if (run.Results.Any(r => r.Group == T("Dossier dans l'Explorateur", "Folder in Explorer") && r.Outcome == SelfTestOutcome.Failed))
                lock (_log) run.Log.AddRange(_log);
        }
    }

    private string? Start()
    {
        var (recovery, _, _) = RecoveryKeys.Generate("Récupération fictive");
        FolderCreation.Create(_folder, protector, identities, PinStore.Default(), services: null, service: null, personal: false, explicitRecovery: [recovery]);
        using (var folder = Open())
        {
            folder.Write(Small, new MemoryStream(_smallContent), DateTimeOffset.UtcNow);
            folder.Write(Big, new MemoryStream(_bigContent), DateTimeOffset.UtcNow);
        }
        // Copies en clair effacées dès la fermeture (délai 0), pour vérifier l'effacement sans attendre une heure.
        var config = new AgentConfig { LocalRoot = localRoot, PurgeMinutes = 0, Directory = identities.Directory };
        _agent = new FolderAgent(new FolderLink(_folder, name), config, protector, Log);
        _agent.SyncNow();
        Require(File.Exists(Local(Small)) && File.Exists(Local(Big)), T("les fichiers n'apparaissent pas : ", "the files do not appear: ") + _agent.LastStatus);
        Require(new FileInfo(Local(Big)).Length == _bigContent.Length, T("taille affichée fausse", "wrong size shown"));
        return ShellSyncRoot.IsRegistered(_local) ? T("états de synchronisation affichés sur les icônes", "sync states shown on the icons")
            : T("Cloud Files seul, sans les états sur les icônes", "Cloud Files only, without the states on the icons");
    }

    private void Tests()
    {
        run.Check(T("Aucun fichier déchiffré tant que personne ne l'ouvre", "No file decrypted while nobody opens it"), () =>
        {
            _agent!.SyncNow();
            _agent.SyncNow();
            var opened = Hydrated();
            if (opened.Count == 0) return null;
            string[] who;
            lock (_log) who = _log.Where(l => l.Contains("Ouvert : ")).ToArray();
            throw new SelfTestFailedException(T("déchiffrés sans ouverture : ", "decrypted without being opened: ") + string.Join(", ", opened) + " " + string.Join(" ; ", who));
        });
        run.Check(T("Ouvert par un autre programme : contenu exact", "Opened by another program: exact content"), () =>
        {
            Require(ReadElsewhere(Small).AsSpan().SequenceEqual(_smallContent), T("petit fichier différent", "small file differs"));
            var watch = Stopwatch.StartNew();
            Require(ReadElsewhere(Big).AsSpan().SequenceEqual(_bigContent), T("grand fichier différent", "large file differs"));
            return T($"grand fichier ouvert en {watch.Elapsed.TotalSeconds:0.0} s", $"large file opened in {watch.Elapsed.TotalSeconds:0.0} s");
        });
        run.Check(T("Modifié par un autre programme : renvoyé chiffré", "Changed by another program: sent back encrypted"), () =>
        {
            var changed = "modifié par un autre programme"u8.ToArray();
            WriteElsewhere(Small, changed);
            Until(() => OnShare(Small) is { } c && c.AsSpan().SequenceEqual(changed), T("la modification n'arrive pas sur le partage", "the change does not reach the share"));
            return null;
        });
        run.Check(T("Nouveau fichier, renommage, suppression", "New file, rename, deletion"), () =>
        {
            var content = "créé dans l'Explorateur"u8.ToArray();
            WriteElsewhere("Nouveau.txt", content);
            Until(() => OnShare("Nouveau.txt") is { } c && c.AsSpan().SequenceEqual(content), T("le nouveau fichier n'arrive pas sur le partage", "the new file does not reach the share"));
            File.Move(Local("Nouveau.txt"), Local("Renommé.txt"));
            Until(() => OnShare("Renommé.txt") is not null && OnShare("Nouveau.txt") is null, T("le renommage n'arrive pas sur le partage", "the rename does not reach the share"));
            File.Delete(Local("Renommé.txt"));
            Until(() => OnShare("Renommé.txt") is null, T("la suppression n'arrive pas sur le partage", "the deletion does not reach the share"));
            using var folder = Open();
            Require(folder.ListTrash().Any(i => i.Name == "Renommé.txt"), T("le fichier supprimé n'est pas dans la corbeille", "the deleted file is not in the recycle bin"));
            return null;
        });
        run.Check(T("« Lecture seule » et « Caché » conservés", "\"Read-only\" and \"Hidden\" kept"), () =>
        {
            const string marked = "Modèle.txt";
            const FileAttributes both = FileAttributes.ReadOnly | FileAttributes.Hidden;
            var content = "à ne pas modifier"u8.ToArray();
            using (var folder = Open()) folder.Write(marked, new MemoryStream(content), DateTimeOffset.UtcNow, marks: Core.Files.FileMarks.ReadOnly | Core.Files.FileMarks.Hidden);
            Until(() => File.Exists(Local(marked)), T("le fichier n'apparaît pas", "the file does not appear"));
            Require((File.GetAttributes(Local(marked)) & both) == both, T("attributs absents du poste", "attributes missing on the PC"));
            // Ouvert puis refermé : sa copie en clair doit être effacée malgré la lecture seule.
            Require(ReadElsewhere(marked).AsSpan().SequenceEqual(content), T("contenu différent", "content differs"));
            Until(() => !Hydrated().Contains(marked), T("la copie en clair d'un fichier en lecture seule reste sur le poste", "the clear copy of a read-only file remains on the PC"));
            Require((File.GetAttributes(Local(marked)) & both) == both, T("attributs perdus après l'effacement de la copie", "attributes lost after erasing the copy"));
            // Décochée dans l'Explorateur : transmis, sans faire venir le contenu.
            File.SetAttributes(Local(marked), File.GetAttributes(Local(marked)) & ~FileAttributes.ReadOnly);
            Until(() => MarksOnShare(marked) == Core.Files.FileMarks.Hidden, T("le changement d'attribut n'arrive pas sur le partage", "the attribute change does not reach the share"));
            Require(!Hydrated().Contains(marked), T("le changement d'attribut a déchiffré le fichier", "the attribute change decrypted the file"));
            // Changé ailleurs : posé ici.
            using (var folder = Open())
            {
                var e = folder.List().Single(x => x.Name == marked);
                folder.WriteFrom(e.FileId, marked, e.FileId, e.VersionTag, marks: Core.Files.FileMarks.ReadOnly);
            }
            Until(() => (File.GetAttributes(Local(marked)) & both) == FileAttributes.ReadOnly, T("le changement fait ailleurs n'arrive pas", "the change made elsewhere does not arrive"));
            _agent!.SyncNow();
            Require(MarksOnShare(marked) == Core.Files.FileMarks.ReadOnly, T("l'attribut reçu a été renvoyé différent", "the received attribute was sent back different"));
            // Nouveau fichier en lecture seule créé sur ce poste.
            WriteElsewhere("Consigne.txt", content);
            File.SetAttributes(Local("Consigne.txt"), FileAttributes.ReadOnly);
            Until(() => MarksOnShare("Consigne.txt") == Core.Files.FileMarks.ReadOnly, T("un fichier créé en lecture seule n'arrive pas avec sa marque", "a file created read-only does not arrive with its mark"));
            return null;
        });
        run.Check(T("Copies en clair effacées du poste après fermeture", "Clear copies erased from the PC after closing"), () =>
        {
            Until(() => Hydrated().Count == 0, T("des copies en clair restent sur le poste", "clear copies remain on the PC"));
            return null;
        });
        run.Check(T("Partage perdu puis retrouvé : aucun fichier supprimé", "Share lost then back: no file deleted"), ShareLost);
        run.Check(T("Dossier retiré de ce poste : partage intact", "Folder removed from this PC: share intact"), () =>
        {
            var before = Names();
            _agent!.SyncNow();
            _agent.Dispose();
            SyncRoot.Unregister(_local);
            Require(Names().SequenceEqual(before), T("le contenu du partage a changé", "the content of the share changed"));
            return null;
        });
    }

    private string? ShareLost()
    {
        var before = Names();
        var away = _folder + " (absent)";
        try { Directory.Move(_folder, away); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SelfTestSkippedException(T("le dossier du partage ne peut pas être rendu injoignable ici : ", "the share folder cannot be made unreachable here: ") + ex.Message);
        }
        try
        {
            _agent!.SyncNow();
            Require(_agent.LastStatus != FolderAgent.UpToDate, T("l'agent se dit à jour sans partage", "the agent says it is up to date without a share"));
            Require(File.Exists(Local(Small)) && File.Exists(Local(Big)), T("des fichiers ont disparu du poste", "files disappeared from the PC"));
        }
        finally { Directory.Move(away, _folder); }
        Until(() => _agent!.LastStatus == FolderAgent.UpToDate, T("l'agent ne redevient pas à jour", "the agent does not become up to date again"));
        Require(Names().SequenceEqual(before), T("le contenu du partage a changé", "the content of the share changed"));
        return null;
    }

    private void Log(string line) { lock (_log) _log.Add($"{DateTime.Now:HH:mm:ss.fff} {line}"); }

    private string Local(string file) => Path.Combine(_local, file);

    private SecureFolder Open() => SecureFolder.Open(_folder, protector, identities, PinStore.Default());

    private List<string> Names()
    {
        using var folder = Open();
        return folder.List().Select(e => e.Name).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Contenu d'un fichier relu depuis le partage, ou null s'il n'y est pas.</summary>
    private byte[]? OnShare(string file)
    {
        using var folder = Open();
        if (folder.List().SingleOrDefault(e => e.Name == file) is not { } entry) return null;
        var output = new MemoryStream();
        folder.DecryptTo(entry.FileId, output);
        return output.ToArray();
    }

    private Core.Files.FileMarks? MarksOnShare(string file)
    {
        using var folder = Open();
        return folder.List().SingleOrDefault(e => e.Name == file)?.Marks;
    }

    private List<string> Hydrated() => new CloudFilesView(_local, () => false).Enumerate().Where(f => f.IsHydrated).Select(f => f.Name).ToList();

    /// <summary>Refait des passages de synchronisation jusqu'à ce que <paramref name="done"/> soit vrai.</summary>
    private void Until(Func<bool> done, string otherwise)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            run.Cancel.ThrowIfCancellationRequested();
            _agent!.SyncNow();
            try { if (done()) return; }
            catch (IOException) when (watch.Elapsed < Patience) { } // fichier en cours de remplacement
            if (watch.Elapsed > Patience) throw new SelfTestFailedException($"{otherwise} ({_agent.LastStatus})");
            Thread.Sleep(500);
        }
    }

    private byte[] ReadElsewhere(string file)
    {
        var copy = Path.Combine(work, "relu.bin");
        CopyElsewhere(Local(file), copy);
        return File.ReadAllBytes(copy);
    }

    private void WriteElsewhere(string file, byte[] content)
    {
        var source = Path.Combine(work, "a-ecrire.bin");
        File.WriteAllBytes(source, content);
        CopyElsewhere(source, Local(file));
    }

    private void CopyElsewhere(string from, string to)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var a in new[] { SelfTest.CopyCommand, from, to }) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(Patience * 2))
        {
            process.Kill();
            throw new SelfTestFailedException(T("l'autre programme attend toujours le fichier", "the other program is still waiting for the file"));
        }
        Require(process.ExitCode == 0, T("l'autre programme n'a pas pu lire ou écrire : ", "the other program could not read or write: ") + error.Result);
    }
}
