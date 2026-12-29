using System.Text;
using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Sync;
using Microsoft.Extensions.Time.Testing;

namespace Algosafe.Tests;

/// <summary>Attributs « lecture seule », « caché » et « système » gardés dans les métadonnées et transmis entre postes (0.58.0).</summary>
public sealed class FileMarksTests : IDisposable
{
    private const FileMarks Both = FileMarks.ReadOnly | FileMarks.Hidden;
    private readonly User _claire = new("S-1-5-21-8-8-8-1001"), _marc = new("S-1-5-21-8-8-8-1002"), _lea = new("S-1-5-21-8-8-8-1003");
    private readonly string _dir = TestData.TempDir();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero));
    private readonly SecureFolder _claireFolder, _marcFolder, _leaFolder;

    public FileMarksTests()
    {
        var (record, ring) = FolderKeys.Create(_claire.Protector, _claire.Key, [TestData.Recovery.Public], "Cardiologie");
        var journal = FolderJournal.Create(_dir, record);
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.Writer, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _lea.Sid, Role.Reader, _lea.Key.PublicKey, _claire.Protector, _claire.Key));
        SecureFolder Open(User u) => new(_dir, FolderJournal.Load(_dir), FolderKeys.Unlock(journal.Current, u.Protector), u.Key, u.Sid);
        (_claireFolder, _marcFolder, _leaFolder) = (Open(_claire), Open(_marc), Open(_lea));
    }

    public void Dispose() { _claire.Dispose(); _marc.Dispose(); _lea.Dispose(); }

    private (SyncEngine Engine, FakeLocalView View) Agent(SecureFolder folder, string user)
    {
        var view = new FakeLocalView { Now = () => _clock.GetUtcNow(), ReadOnly = !folder.CanWrite };
        var engine = new SyncEngine(folder, view, new SyncState(), user, _clock);
        view.Engine = engine;
        return (engine, view);
    }

    private FileMarks? OnShare(string name = "Note.txt") => _claireFolder.List().Single(e => e.Name == name).Marks;

    private static MemoryStream Text(string s) => new(Encoding.UTF8.GetBytes(s));

    [Fact]
    public void MarksFollowTheFileThroughRenamesNewVersionsAndRestores()
    {
        var plain = _claireFolder.Write("ordinaire.txt", Text("a"), _clock.GetUtcNow());
        Assert.Null(plain.Marks);
        var e = _claireFolder.Write("Note.txt", Text("v1"), _clock.GetUtcNow(), marks: Both);
        Assert.Equal(Both, OnShare());
        e = _claireFolder.Write("Note.txt", Text("v2"), _clock.GetUtcNow(), e.FileId, e.VersionTag);
        Assert.Equal(Both, e.Marks); // nouveau contenu sans avis sur les attributs : gardés
        e = _claireFolder.WriteFrom(e.FileId, "Autre.txt", e.FileId, e.VersionTag);
        Assert.Equal(Both, OnShare("Autre.txt"));
        e = _claireFolder.WriteFrom(e.FileId, "Autre.txt", e.FileId, e.VersionTag, marks: FileMarks.None);
        Assert.Equal(FileMarks.None, OnShare("Autre.txt")); // retirés : noté aussi
        var before = _claireFolder.ListVersions(e.FileId).OrderByDescending(v => v.ReplacedAt).First();
        Assert.Equal(Both, _claireFolder.RestoreVersion(e.FileId, before).Marks);
    }

    [Fact]
    public void EncryptingAReadOnlyFileKeepsTheMarkAndRemovingEncryptionPutsItBack()
    {
        var path = Path.Combine(_dir, "Modèle.txt");
        File.WriteAllText(path, "modèle");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        Assert.Equal(1, FolderImport.Run(_claireFolder).Encrypted);
        Assert.False(File.Exists(path));
        Assert.Equal(FileMarks.ReadOnly, OnShare("Modèle.txt"));

        var restored = Path.Combine(TestData.TempDir(), "Modèle.txt");
        File.WriteAllText(restored, "modèle");
        FileMarking.Apply(restored, OnShare("Modèle.txt"));
        Assert.True(File.GetAttributes(restored).HasFlag(FileAttributes.ReadOnly));
        File.SetAttributes(restored, FileAttributes.Normal);
    }

    [Fact]
    public void AMarkSetOnOnePcReachesTheOthersWithoutOpeningTheFile()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("Note.txt", "contenu");
        claire.Reconcile();
        marc.Reconcile();
        marc.Reconcile();
        Assert.Null(OnShare());

        mv.Files["Note.txt"].Marks = FileMarks.ReadOnly; // case cochée dans l'Explorateur
        Assert.Contains(marc.Reconcile(), a => a.Kind == SyncActionKind.Uploaded && a.Detail == "attributs modifiés");
        Assert.Null(mv.Files["Note.txt"].Content);
        Assert.Equal(FileMarks.ReadOnly, OnShare());
        claire.Reconcile();
        Assert.Equal(FileMarks.ReadOnly, cv.Files["Note.txt"].Marks);

        // Puis décochée sur l'autre poste.
        claire.Reconcile();
        cv.Files["Note.txt"].Marks = FileMarks.None;
        claire.Reconcile();
        marc.Reconcile();
        Assert.Equal(FileMarks.None, mv.Files["Note.txt"].Marks);
        foreach (var engine in new[] { claire, marc, claire, marc })
            Assert.DoesNotContain(engine.Reconcile(), a => a.Kind is SyncActionKind.Uploaded or SyncActionKind.PlaceholderUpdated); // stable
        Assert.Equal("contenu", Encoding.UTF8.GetString(Read()));
    }

    private byte[] Read()
    {
        var ms = new MemoryStream();
        _claireFolder.DecryptTo(_claireFolder.List().Single().FileId, ms);
        return ms.ToArray();
    }

    [Fact]
    public void AReaderSeesEverythingReadOnlyAndSendsNothing()
    {
        _claireFolder.Write("Note.txt", Text("a"), _clock.GetUtcNow(), marks: FileMarks.Hidden);
        _claireFolder.Write("Libre.txt", Text("b"), _clock.GetUtcNow());
        var (lea, lv) = Agent(_leaFolder, "Léa");
        lea.Reconcile();
        lea.Reconcile();
        Assert.Equal((Both, FileMarks.ReadOnly), (lv.Files["Note.txt"].Marks, lv.Files["Libre.txt"].Marks));
        lv.Files["Note.txt"].Marks = FileMarks.None;
        Assert.DoesNotContain(lea.Reconcile(), a => a.Kind is SyncActionKind.Uploaded or SyncActionKind.Error);
        Assert.Equal(Both, lv.Files["Note.txt"].Marks); // remis
        Assert.Equal(FileMarks.Hidden, OnShare());
    }

    /// <summary>Mise à jour de l'agent : ce que les postes ont déjà ne déclenche ni envoi, ni retrait.</summary>
    [Fact]
    public void UpgradingSendsNothingAndAppliesWhatTheShareSays()
    {
        _claireFolder.Write("Ancien.txt", Text("a"), _clock.GetUtcNow());
        _claireFolder.Write("Note.txt", Text("b"), _clock.GetUtcNow(), marks: FileMarks.ReadOnly);
        var (marc, mv) = Agent(_marcFolder, "Marc");
        marc.Reconcile();
        foreach (var i in marc.State.Items.Values) i.Marks = null; // état écrit par la version précédente
        mv.Files["Ancien.txt"].Marks = FileMarks.ReadOnly; // posé sur ce poste seulement, avant la mise à jour
        mv.Files["Note.txt"].Marks = FileMarks.None; // reçu par une version qui ignorait la marque
        Assert.DoesNotContain(marc.Reconcile(), a => a.Kind == SyncActionKind.Uploaded);
        Assert.Equal((FileMarks.ReadOnly, FileMarks.ReadOnly), (mv.Files["Ancien.txt"].Marks, mv.Files["Note.txt"].Marks));
        Assert.Null(OnShare("Ancien.txt"));
    }

    [Fact]
    public void AnOfficeStyleSaveKeepsTheMark()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        _claireFolder.Write("Rapport.docx", Text("v1"), _clock.GetUtcNow(), marks: FileMarks.Hidden);
        claire.Reconcile();
        claire.Reconcile();
        cv.Files.Remove("Rapport.docx"); // l'application remplace le fichier par un neuf, sans attribut
        cv.UserWrites("Rapport.docx", "v2");
        claire.Reconcile();
        Assert.Equal(FileMarks.Hidden, OnShare("Rapport.docx"));
        claire.Reconcile();
        Assert.Equal(FileMarks.Hidden, cv.Files["Rapport.docx"].Marks);
        Assert.Equal("v2", Encoding.UTF8.GetString(Read()));
    }
}
