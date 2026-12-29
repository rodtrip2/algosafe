using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

/// <summary>Droits vérifiés avant de chiffrer, et fichiers laissés en clair à la demande de la personne.</summary>
public class WriteCheckTests
{
    private sealed class FakeProbe(string[] denied, string[] mine) : IAccessProbe
    {
        public Dictionary<string, int> Busy { get; init; } = []; // nombre de réponses « ouvert » avant que le fichier soit libre
        public AccessState Check(AccessItem item) =>
            denied.Contains(item.Name) ? AccessState.Denied : Busy.TryGetValue(item.Name, out var n) && (Busy[item.Name] = n - 1) >= 0 ? AccessState.InUse : AccessState.Allowed;
        public bool CanChangeRights(AccessItem item) => mine.Contains(item.Name);
    }

    private static string Tree()
    {
        var share = TestData.TempDir();
        Directory.CreateDirectory(Path.Combine(share, "Sous"));
        File.WriteAllText(Path.Combine(share, "a.txt"), "a");
        File.WriteAllText(Path.Combine(share, "Sous", "b.txt"), "b");
        File.WriteAllText(Path.Combine(share, "Sous", "c.txt"), "c");
        return share;
    }

    [Fact]
    public void EveryFileAndTheFolderItselfAreChecked()
    {
        var share = Tree();
        var survey = FolderImport.Inspect(share);
        var items = WriteCheck.Items(share, survey.FilePaths, [Path.Combine(share, "Fermé")]);
        Assert.Equal(["", "Fermé", "Sous/b.txt", "Sous/c.txt", "a.txt"], items.Select(i => i.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(AccessItemKind.Root, items[0].Kind);
        Assert.Equal(AccessItemKind.Directory, items[1].Kind);

        Assert.Empty(WriteCheck.Run(items, new FakeProbe([], [])).Denied);
        var issues = WriteCheck.Run(items, new FakeProbe(["a.txt", "Sous/b.txt"], ["a.txt"])).Denied;
        Assert.Equal([("a.txt", true), ("Sous/b.txt", false)], issues.Select(i => (i.Item.Name, i.CanFix)).ToArray());
        // Correction déjà tentée sans succès : plus proposée.
        Assert.False(WriteCheck.Run(items, new FakeProbe(["a.txt"], ["a.txt"]), new HashSet<string> { Path.Combine(share, "a.txt") }).Denied.Single().CanFix);

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => WriteCheck.Run(items, new FakeProbe([], []), cancel: cancel.Token));
    }

    [Fact]
    public void OpenFilesAreReportedApartUnlessTheyAreFreeAgainAMomentLater()
    {
        var share = Tree();
        var items = WriteCheck.Items(share, FolderImport.Inspect(share).FilePaths, []);
        var report = WriteCheck.Run(items, new FakeProbe(["Sous/c.txt"], []) { Busy = { ["a.txt"] = 100, ["Sous/b.txt"] = 1 } });
        Assert.Equal("Sous/c.txt", Assert.Single(report.Denied).Item.Name);
        Assert.Equal("a.txt", Assert.Single(report.InUse).Name); // « b.txt » n'était tenu qu'un instant
    }

    [Theory]
    [InlineData("budget.xlsx", "~$budget.xlsx")]
    [InlineData("rapport annuel.docx", "~$pport annuel.docx")]
    [InlineData("contrat.docx", "~$ontrat.docx")]
    public void TheOfficeMarkerNamesThePersonWhoOpenedTheDocument(string document, string marker)
    {
        var dir = TestData.TempDir();
        var path = Path.Combine(dir, document);
        Assert.Null(DocumentOwner.Of(path));
        byte[] name = System.Text.Encoding.Latin1.GetBytes("Zoé Martin");
        File.WriteAllBytes(Path.Combine(dir, marker), [(byte)name.Length, .. name, .. new byte[150]]);
        Assert.Equal("Zoé Martin", DocumentOwner.Of(path));
        Assert.True(DocumentOwner.IsMarker(Path.Combine(dir, marker)));
        Assert.False(DocumentOwner.IsMarker(path));
        File.WriteAllBytes(Path.Combine(dir, marker), [4, 7, 8, 9, 10]); // contenu quelconque : ignoré
        Assert.Null(DocumentOwner.Of(path));
    }

    [Fact]
    public void TheLibreOfficeMarkerIsReadToo()
    {
        var dir = TestData.TempDir();
        File.WriteAllText(Path.Combine(dir, ".~lock.notes.odt#"), ",DOMAINE/zmartin,POSTE,29.12.2026 10:00,file:///profil;");
        Assert.Equal("DOMAINE/zmartin", DocumentOwner.Of(Path.Combine(dir, "notes.odt")));
    }

    [Fact]
    public void SkippedFilesStayPlainAndTheRestIsEncrypted()
    {
        var share = Tree();
        using var owner = new User("S-1-5-21-6-6-6-1001");
        var (genesis, ring) = FolderKeys.Create(owner.Protector, owner.Key, [TestData.Recovery.Public], "Essai");
        ring.Dispose();
        var journal = FolderJournal.Create(share, genesis);
        using var folder = new SecureFolder(share, journal, FolderKeys.Unlock(journal.Current, owner.Protector),
            Algosafe.Core.Signing.SigningKey.ImportPrivate(owner.Key.ExportPrivate()), owner.Sid);

        var result = FolderImport.Run(folder, skip: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Sous/b.txt" });

        Assert.Equal((2, 0, 0, 1), (result.Encrypted, result.Failed.Count, result.NotDone, result.Skipped));
        Assert.Equal("b", File.ReadAllText(Path.Combine(share, "Sous", "b.txt")));
        Assert.Equal(["Sous/b.txt"], folder.FindPlainFiles().Select(p => p.LogicalPath).ToArray());
        Assert.Equal(["Sous/c.txt", "a.txt"], folder.List().Select(e => e.Name).Order(StringComparer.Ordinal).ToArray());
    }
}
