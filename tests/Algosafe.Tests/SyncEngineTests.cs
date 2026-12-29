using System.Text;
using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Sync;
using Microsoft.Extensions.Time.Testing;

namespace Algosafe.Tests;

/// <summary>Vue locale en mémoire qui imite les espaces réservés de Cloud Files.</summary>
public sealed class FakeLocalView : ILocalView
{
    public sealed class Entry { public Guid? Id; public byte[]? Content; public long Length; public DateTimeOffset LastWrite; public bool InUse; public bool Pinned; public FileMarks Marks; }
    public Dictionary<string, Entry> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Sous-dossiers : chemin → identifiant (null si créé par l'utilisateur).</summary>
    public Dictionary<string, Guid?> Dirs { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;
    public SyncEngine? Engine { get; set; }

    public IReadOnlyList<LocalFile> Enumerate() =>
        Files.Where(kv => !Blocked.Any(b => FolderPaths.IsUnder(kv.Key, b))).Select(kv => new LocalFile(kv.Key, kv.Value.Id, kv.Value.Content is not null, kv.Value.LastWrite, kv.Value.Length, kv.Value.InUse, kv.Value.Pinned, kv.Value.Marks)).ToList();
    public IReadOnlyList<LocalDirectory> EnumerateDirectories() =>
        Dirs.Where(kv => !Blocked.Any(b => FolderPaths.IsUnder(kv.Key, b) && !FolderPaths.Same(kv.Key, b)))
            .OrderBy(kv => FolderPaths.Depth(kv.Key)).Select(kv => new LocalDirectory(kv.Key, Blocked.Contains(kv.Key) ? null : kv.Value)).ToList();
    /// <summary>Sous-dossiers que Windows refuse de lire (essais).</summary>
    public HashSet<string> Blocked { get; } = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyCollection<string> Unreadable => Blocked;
    public LocalFile? Refresh(string name) => Enumerate().FirstOrDefault(f => FolderPaths.Same(f.Name, name));
    public void CreatePlaceholder(RemoteEntry e) { RequireParent(e.Name); Files[e.Name] = new Entry { Id = e.FileId, Length = e.Length, LastWrite = e.Modified, Marks = (e.Marks ?? FileMarks.None) | (ReadOnly ? FileMarks.ReadOnly : 0) }; }
    /// <summary>Vue d'un lecteur : tout est en lecture seule.</summary>
    public bool ReadOnly { get; set; }
    public void SetMarks(string name, RemoteEntry e, FileMarks marks) => Files[name].Marks = marks;
    public void ReplacePlaceholder(string localName, RemoteEntry e) { Files.Remove(localName); CreatePlaceholder(e); }
    public void Remove(string name) => Files.Remove(name);
    public void Move(string from, string to) { RequireParent(to); var f = Files[from]; Files.Remove(from); Files[to] = f; }
    public void Dehydrate(string name) => Files[name].Content = null;
    public void Hydrate(string name) => Open(Engine!, name);
    /// <summary>Appelé quand le moteur lit un fichier local (pour imiter une ouverture simultanée).</summary>
    public Action<string>? BeforeRead { get; set; }
    public Stream OpenRead(string name) { BeforeRead?.Invoke(name); return OpenReadCore(name); }
    private Stream OpenReadCore(string name) => new MemoryStream(Files[name].Content ?? throw new IOException("non téléchargé"));
    public void MarkInSync(string name, RemoteEntry e) { var f = Files[name]; Files.Remove(name); f.Id = e.FileId; Files[e.Name] = f; }
    public void CreateDirectory(RemoteDirectory d) { RequireParent(d.Path); Dirs[d.Path] = d.DirId; }
    public void MarkDirectoryInSync(string path, RemoteDirectory d) => Dirs[path] = d.DirId;
    public void MoveDirectory(string from, string to)
    {
        RequireParent(to);
        if (Dirs.ContainsKey(to)) throw new IOException("existe déjà : " + to);
        string Map(string p) => FolderPaths.IsUnder(p, from) ? to + p[from.Length..] : p;
        foreach (var k in Dirs.Keys.Where(k => FolderPaths.IsUnder(k, from)).ToList()) { var v = Dirs[k]; Dirs.Remove(k); Dirs[Map(k)] = v; }
        foreach (var k in Files.Keys.Where(k => FolderPaths.IsUnder(k, from)).ToList()) { var v = Files[k]; Files.Remove(k); Files[Map(k)] = v; }
    }
    public void CopyToPlain(string name, string copyName)
    {
        RequireParent(copyName);
        if (Files.ContainsKey(copyName)) throw new IOException("existe déjà : " + copyName);
        var f = Files[name];
        var bytes = (f.Content ?? throw new IOException("non téléchargé")).ToArray();
        Files[copyName] = new Entry { Id = null, Content = bytes, Length = bytes.Length, LastWrite = f.LastWrite };
    }
    public void RemoveDirectory(string path)
    {
        foreach (var k in Dirs.Keys.Where(k => FolderPaths.IsUnder(k, path)).ToList()) Dirs.Remove(k);
        foreach (var k in Files.Keys.Where(k => FolderPaths.IsUnder(k, path)).ToList()) Files.Remove(k);
    }
    private void RequireParent(string path)
    {
        var parent = FolderPaths.Parent(path);
        if (parent.Length > 0 && !Dirs.ContainsKey(parent)) throw new IOException("dossier parent absent : " + parent);
    }

    // Actions de l'utilisateur
    public void UserWrites(string name, string text, Guid? keepId = null)
    {
        RequireParent(name);
        var bytes = Encoding.UTF8.GetBytes(text);
        Files.TryGetValue(name, out var existing);
        Files[name] = new Entry { Id = keepId ?? existing?.Id, Content = bytes, Length = bytes.Length, LastWrite = Now() };
    }
    public void UserCreatesDir(string path) { RequireParent(path); Dirs[path] = null; }
    public void Open(SyncEngine engine, string name)
    {
        var f = Files[name];
        var ms = new MemoryStream();
        engine.Hydrate(f.Id!.Value, ms);
        f.Content = ms.ToArray();
    }
    public string Text(string name) => Encoding.UTF8.GetString(Files[name].Content!);
}

public partial class SyncEngineTests : IDisposable
{
    private readonly User _claire = new("S-1-5-21-1-1-1-1001");
    private readonly User _marc = new("S-1-5-21-1-1-1-1002");
    private readonly string _dir = TestData.TempDir();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.Zero));
    private readonly SecureFolder _claireFolder;
    private readonly SecureFolder _marcFolder;

    public SyncEngineTests()
    {
        var (record, ring) = FolderKeys.Create(_claire.Protector, _claire.Key, [TestData.Recovery.Public], "Cardiologie");
        var journal = FolderJournal.Create(_dir, record);
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.Writer, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        _claireFolder = new SecureFolder(_dir, FolderJournal.Load(_dir), FolderKeys.Unlock(journal.Current, _claire.Protector), _claire.Key, _claire.Sid);
        _marcFolder = new SecureFolder(_dir, FolderJournal.Load(_dir), FolderKeys.Unlock(journal.Current, _marc.Protector), _marc.Key, _marc.Sid);
    }

    public void Dispose() { _claire.Dispose(); _marc.Dispose(); }

    private (SyncEngine Engine, FakeLocalView View) Agent(SecureFolder folder, string user)
    {
        var view = new FakeLocalView { Now = () => _clock.GetUtcNow() };
        var engine = new SyncEngine(folder, view, new SyncState(), user, _clock);
        view.Engine = engine;
        return (engine, view);
    }

    [Fact]
    public void NewLocalFileIsEncryptedAndAppearsElsewhereAsPlaceholder()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("Planning.txt", "gardes de décembre");
        Assert.Contains(claire.Reconcile(), a => a.Kind == SyncActionKind.Uploaded);
        Assert.Single(Directory.GetFiles(_dir, "*.sec"));

        Assert.Contains(marc.Reconcile(), a => a.Kind == SyncActionKind.PlaceholderCreated && a.Name == "Planning.txt");
        Assert.False(mv.Enumerate().Single().IsHydrated); // en ligne par défaut : rien en clair sur le disque
        mv.Open(marc, "Planning.txt");
        Assert.Equal("gardes de décembre", mv.Text("Planning.txt"));
    }

    [Fact]
    public void OpeningAFileDuringASyncPassDoesNotWaitForIt()
    {
        // Windows appelle Hydrate sur un autre fil pendant qu'un passage est en cours (antivirus, Explorateur…) :
        // l'ouverture ne doit pas attendre la fin du passage, sinon les deux se bloquent jusqu'à l'abandon par Windows.
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("Note.txt", "contenu fictif");
        claire.Reconcile();
        marc.Reconcile();
        mv.UserWrites("Nouveau.txt", "créé par Marc");
        bool opened = false;
        mv.BeforeRead = _ =>
        {
            var ms = new MemoryStream();
            opened = Task.Run(() => marc.Hydrate(mv.Files["Note.txt"].Id!.Value, ms)).Wait(TimeSpan.FromSeconds(10));
            mv.Files["Note.txt"].Content = ms.ToArray();
        };
        marc.Reconcile();
        Assert.True(opened, "l'ouverture a attendu la fin du passage");
        mv.BeforeRead = null;
        // L'ouverture est prise en compte au passage suivant : le fichier n'est pas renvoyé comme modifié.
        Assert.DoesNotContain(marc.Reconcile(), a => a.Kind == SyncActionKind.Uploaded);
    }

    [Fact]
    public void ModificationIsSentBackUnderSameId()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("Note.txt", "v1");
        claire.Reconcile();
        marc.Reconcile();
        mv.Open(marc, "Note.txt");
        mv.UserWrites("Note.txt", "v2 par Marc");
        Assert.Contains(marc.Reconcile(), a => a.Kind == SyncActionKind.Uploaded);
        Assert.Single(Directory.GetFiles(_dir, "*.sec"));

        Assert.Contains(claire.Reconcile(), a => a.Kind == SyncActionKind.PlaceholderUpdated);
        cv.Open(claire, "Note.txt");
        Assert.Equal("v2 par Marc", cv.Text("Note.txt"));
        Assert.Single(Directory.GetFiles(Path.Combine(_dir, ".algosafe", "versions"), "*.sec", SearchOption.AllDirectories));
    }

    [Fact]
    public void BothSidesModifiedKeepsBothVersions()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("Note.txt", "v1");
        claire.Reconcile();
        marc.Reconcile();
        mv.Open(marc, "Note.txt");
        cv.UserWrites("Note.txt", "version de Claire");
        mv.UserWrites("Note.txt", "version de Marc");
        claire.Reconcile();                       // Claire envoie la sienne en premier

        var actions = marc.Reconcile();           // Marc découvre le conflit
        Assert.Contains(actions, a => a.Kind == SyncActionKind.Conflict);
        marc.Reconcile();
        var names = mv.Enumerate().Select(f => f.Name).Order().ToList();
        Assert.Equal(2, names.Count);
        Assert.Contains("Note.txt", names);
        Assert.Contains(names, n => n.StartsWith("Note (conflit Marc ") && n.EndsWith(".txt"));
        mv.Open(marc, "Note.txt");
        Assert.Equal("version de Claire", mv.Text("Note.txt"));
        mv.Open(marc, names.Single(n => n.Contains("conflit")));
        Assert.Equal("version de Marc", mv.Text(names.Single(n => n.Contains("conflit"))));
    }

    [Fact]
    public void ClearCopyIsPurgedOneHourAfterLastUse()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("Note.txt", "secret");
        claire.Reconcile();
        marc.Reconcile();
        mv.Open(marc, "Note.txt");
        mv.Files["Note.txt"].InUse = true;
        _clock.Advance(TimeSpan.FromHours(2));
        marc.Reconcile();                          // ouvert : on n'y touche pas
        Assert.True(mv.Enumerate().Single().IsHydrated);

        mv.Files["Note.txt"].InUse = false;
        _clock.Advance(TimeSpan.FromMinutes(59));
        Assert.DoesNotContain(marc.Reconcile(), a => a.Kind == SyncActionKind.Purged);
        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Contains(marc.Reconcile(), a => a.Kind == SyncActionKind.Purged);
        Assert.False(mv.Enumerate().Single().IsHydrated);
    }

    [Fact]
    public void DeletionGoesToFolderRecycleBin()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("Note.txt", "à supprimer");
        claire.Reconcile();
        marc.Reconcile();
        mv.Remove("Note.txt");
        Assert.Contains(marc.Reconcile(), a => a.Kind == SyncActionKind.DeletedRemote);
        Assert.Empty(Directory.GetFiles(_dir, "*.sec"));
        Assert.Single(Directory.GetFiles(Path.Combine(_dir, ".algosafe", "corbeille"), "*.sec"));
        Assert.Contains(claire.Reconcile(), a => a.Kind == SyncActionKind.DeletedLocal);
        Assert.Empty(cv.Files);
    }

    [Fact]
    public void OfficeStyleSaveIsSeenAsModification()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("Rapport.docx", "v1");
        claire.Reconcile();
        // Word : écrit un temporaire, supprime l'original, renomme le temporaire.
        cv.UserWrites("~WRL0001.tmp", "v2");
        cv.Remove("Rapport.docx");
        var tmp = cv.Files["~WRL0001.tmp"]; cv.Files.Remove("~WRL0001.tmp"); cv.Files["Rapport.docx"] = tmp;
        Assert.Contains(claire.Reconcile(), a => a.Kind == SyncActionKind.Uploaded && a.Name == "Rapport.docx");
        Assert.Single(Directory.GetFiles(_dir, "*.sec"));
        using var ms = new MemoryStream();
        _marcFolder.DecryptTo(_claireFolder.List().Single().FileId, ms);
        Assert.Equal("v2", Encoding.UTF8.GetString(ms.ToArray()));
    }

    [Fact]
    public void LocalRenameIsPropagated()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("Brouillon.txt", "contenu");
        claire.Reconcile();
        marc.Reconcile();
        var f = mv.Files["Brouillon.txt"]; mv.Files.Remove("Brouillon.txt"); mv.Files["Final.txt"] = f; // renommé dans l'Explorateur
        Assert.Contains(marc.Reconcile(), a => a.Kind == SyncActionKind.Uploaded && a.Name == "Final.txt");
        claire.Reconcile();
        Assert.Equal(["Final.txt"], cv.Files.Keys);
        cv.Open(claire, "Final.txt");
        Assert.Equal("contenu", cv.Text("Final.txt"));
    }

    [Fact]
    public void TemporaryFilesAreIgnored()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("~$Rapport.docx", "verrou Office");
        cv.UserWrites("x.tmp", "temp");
        Assert.DoesNotContain(claire.Reconcile(), a => a.Kind == SyncActionKind.Uploaded);
        Assert.Empty(Directory.GetFiles(_dir, "*.sec"));
    }

    [Fact]
    public void FileOpenDuringSyncIsNotUploadedYet()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("Note.txt", "brouillon");
        cv.Files["Note.txt"].InUse = true;
        Assert.Contains(claire.Reconcile(), a => a.Kind == SyncActionKind.Skipped);
        cv.Files["Note.txt"].InUse = false;
        Assert.Contains(claire.Reconcile(), a => a.Kind == SyncActionKind.Uploaded);
    }

    [Fact]
    public void ReaderCannotUploadButStillReads()
    {
        var lea = new User("S-1-5-21-1-1-1-1003");
        var journal = FolderJournal.Load(_dir);
        using (var ring = FolderKeys.Unlock(journal.Current, _claire.Protector))
            journal.Append(FolderKeys.AddMember(journal.Current, ring, lea.Sid, Role.Reader, lea.Key.PublicKey, _claire.Protector, _claire.Key));
        var leaFolder = new SecureFolder(_dir, FolderJournal.Load(_dir), FolderKeys.Unlock(journal.Current, lea.Protector), lea.Key, lea.Sid);
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (leaAgent, lv) = Agent(leaFolder, "Léa");
        cv.UserWrites("Note.txt", "à lire");
        claire.Reconcile();
        leaAgent.Reconcile();
        lv.Open(leaAgent, "Note.txt");
        Assert.Equal("à lire", lv.Text("Note.txt"));
        lv.UserWrites("Note.txt", "tentative");
        Assert.Contains(leaAgent.Reconcile(), a => a.Kind == SyncActionKind.Error);
        using var ms = new MemoryStream();
        _claireFolder.DecryptTo(_claireFolder.List().Single().FileId, ms);
        Assert.Equal("à lire", Encoding.UTF8.GetString(ms.ToArray()));
    }

    /// <summary>Lecteur (ou rédacteur repassé lecteur) qui a modifié un fichier : sa version n'est jamais effacée.</summary>
    [Fact]
    public void ReaderChangesAreKeptWhenTheShareChangesOrDeletes()
    {
        var lea = new User("S-1-5-21-1-1-1-1004");
        var journal = FolderJournal.Load(_dir);
        using (var ring = FolderKeys.Unlock(journal.Current, _claire.Protector))
            journal.Append(FolderKeys.AddMember(journal.Current, ring, lea.Sid, Role.Reader, lea.Key.PublicKey, _claire.Protector, _claire.Key));
        var leaFolder = new SecureFolder(_dir, FolderJournal.Load(_dir), FolderKeys.Unlock(journal.Current, lea.Protector), lea.Key, lea.Sid);
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (leaAgent, lv) = Agent(leaFolder, "Léa");
        cv.UserWrites("Note.txt", "v1");
        cv.UserWrites("Plan.txt", "plan v1");
        claire.Reconcile();
        leaAgent.Reconcile();
        lv.Open(leaAgent, "Note.txt");
        lv.Open(leaAgent, "Plan.txt");
        lv.UserWrites("Note.txt", "travail de Léa");
        lv.UserWrites("Plan.txt", "plan de Léa");

        // Le partage change un fichier et en supprime un autre.
        cv.UserWrites("Note.txt", "v2 de Claire");
        cv.Files.Remove("Plan.txt");
        claire.Reconcile();

        var actions = leaAgent.Reconcile();
        Assert.Equal(2, actions.Count(a => a.Kind == SyncActionKind.Conflict));
        var copies = lv.Files.Keys.Where(k => k.Contains("(conflit Léa")).OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.Equal(2, copies.Count);
        Assert.Equal("travail de Léa", lv.Text(copies.Single(k => k.StartsWith("Note"))));
        Assert.Equal("plan de Léa", lv.Text(copies.Single(k => k.StartsWith("Plan"))));
        Assert.All(copies, k => Assert.Null(lv.Files[k].Id)); // fichiers ordinaires, gardés sur ce poste seulement
        Assert.False(lv.Files.ContainsKey("Plan.txt"));
        lv.Open(leaAgent, "Note.txt");
        Assert.Equal("v2 de Claire", lv.Text("Note.txt"));

        // Les passages suivants ne les effacent pas et n'envoient rien.
        leaAgent.Reconcile();
        Assert.Equal(2, lv.Files.Keys.Count(k => k.Contains("(conflit Léa")));
        Assert.Single(_claireFolder.List());
    }

    [Fact]
    public void StateSurvivesRestart()
    {
        var path = Path.Combine(TestData.TempDir(), "etat.json");
        var (claire, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("Note.txt", "v1");
        claire.Reconcile();
        claire.State.Save(path);
        var restarted = new SyncEngine(_claireFolder, cv, SyncState.Load(path), "Claire", _clock);
        Assert.DoesNotContain(restarted.Reconcile(), a => a.Kind is SyncActionKind.Uploaded or SyncActionKind.Conflict);
    }
}
