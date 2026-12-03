using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

/// <summary>Retirer le chiffrement d'un dossier (menu de l'agent, clic droit de l'Explorateur).</summary>
public class FolderDecryptionTests
{
    private sealed class Env : IDisposable
    {
        public User Owner = new("S-1-5-21-8-8-8-1001");
        public User Writer = new("S-1-5-21-8-8-8-1002");
        public string Root = TestData.TempDir();
        public string Share => Path.Combine(Root, "dossier");
        public IdentityStore Store;
        public PinStore OwnerPins, WriterPins;

        public Env()
        {
            Store = new IdentityStore(Path.Combine(Root, "annuaire"));
            Store.Create(Owner.Protector);
            Store.Create(Writer.Protector);
            using (var ownerKey = Store.OpenOwn(Owner.Protector))
            {
                var (genesis, ring) = FolderKeys.Create(Owner.Protector, ownerKey, [TestData.Recovery.Public], "Essai");
                ring.Dispose();
                FolderJournal.Create(Share, genesis);
            }
            new FolderAccess(() => FolderJournal.Load(Share), Owner.Protector, Store)
                .Add(Writer.Sid, Role.Writer, FolderAccess.Fingerprint(Store.Find(Writer.Sid)!.PublicKey));
            OwnerPins = new PinStore(Path.Combine(Root, "pins-owner"));
            WriterPins = new PinStore(Path.Combine(Root, "pins-writer"));
        }

        public SecureFolder Open(User u) => SecureFolder.Open(Share, u.Protector, Store, u == Owner ? OwnerPins : WriterPins);
        public void Dispose() { Owner.Dispose(); Writer.Dispose(); }
    }

    private static MemoryStream Text(string s) => new(System.Text.Encoding.UTF8.GetBytes(s));

    [Fact]
    public void TheOwnerDecryptsTheWholeFolderInPlace()
    {
        using var e = new Env();
        var modified = new DateTimeOffset(2025, 3, 4, 10, 0, 0, TimeSpan.Zero);
        using (var f = e.Open(e.Owner))
        {
            f.Write("planning.xlsx", Text("gardes de nuit"), modified);
            f.CreateDirectory("Comptes rendus");
            f.CreateDirectory("Comptes rendus/2026");
            f.CreateDirectory("Vide");
            f.Write("Comptes rendus/2026/janvier.docx", Text("réunion"), modified);
            var id = f.List().Single(x => x.Name == "planning.xlsx").FileId;
            f.Write("planning.xlsx", Text("gardes de nuit v2"), modified, id); // une version précédente
            f.Delete(f.Write("brouillon.txt", Text("à jeter"), modified).FileId); // un élément dans la corbeille
        }
        using (var w = e.Open(e.Writer)) { } // le poste du rédacteur a épinglé le journal

        using (var f = e.Open(e.Owner))
        {
            var survey = FolderDecryption.Inspect(f);
            Assert.Empty(survey.Blockers);
            Assert.Equal(2, survey.Files);
            Assert.Equal(3, survey.Directories);
            Assert.True(survey.Versions >= 1);
            Assert.True(survey.TrashItems >= 1);

            var result = FolderDecryption.Run(f);
            Assert.True(result.Finished);
            Assert.Equal(2, result.Decrypted);
            Assert.Empty(result.Failed);
        }

        Assert.Equal("gardes de nuit v2", File.ReadAllText(Path.Combine(e.Share, "planning.xlsx")));
        Assert.Equal("réunion", File.ReadAllText(Path.Combine(e.Share, "Comptes rendus", "2026", "janvier.docx")));
        Assert.True(Directory.Exists(Path.Combine(e.Share, "Vide")));
        Assert.Equal(modified.UtcDateTime, File.GetLastWriteTimeUtc(Path.Combine(e.Share, "planning.xlsx")));
        Assert.Empty(Directory.GetFiles(e.Share, "*.sec", SearchOption.AllDirectories));
        Assert.DoesNotContain(Directory.GetDirectories(e.Share), d => Guid.TryParse(Path.GetFileName(d), out _));
        Assert.False(FolderJournal.Exists(e.Share)); // ce n'est plus un dossier Algosafe
        var archive = Path.Combine(e.Share, FolderDecryption.ArchiveDirectory);
        Assert.Equal("journal", Path.GetFileName(Assert.Single(Directory.GetDirectories(archive))));

        // Le poste du rédacteur reconnaît la marque signée par le propriétaire.
        var folderId = FolderJournal.Load(e.Share, null, null, Path.Combine(archive, "journal")).Current.FolderId;
        var mark = FolderDecryption.Check(e.Share, e.WriterPins, folderId);
        Assert.NotNull(mark);
        Assert.True(mark.Finished);
        Assert.Equal(e.Owner.Sid, mark.Sid);

        // Le dossier peut de nouveau être chiffré sur place : le reste de l'ancien journal n'est pas pris pour un fichier.
        var again = FolderImport.Inspect(e.Share);
        Assert.Empty(again.Blockers);
        Assert.Equal(2, again.Files);
    }

    [Fact]
    public void AWriterCannotRemoveTheEncryption()
    {
        using var e = new Env();
        using (var f = e.Open(e.Owner)) f.Write("a.txt", Text("a"), DateTimeOffset.UtcNow);
        using var w = e.Open(e.Writer);
        Assert.NotEmpty(FolderDecryption.Inspect(w).Blockers);
        Assert.Throws<UnauthorizedAccessException>(() => FolderDecryption.Run(w));
        Assert.True(FolderJournal.Exists(e.Share));
        Assert.Single(Directory.GetFiles(e.Share, "*.sec"));
    }

    [Fact]
    public void AMarkSignedByANonAdministratorIsIgnored()
    {
        using var e = new Env();
        using (var o = e.Open(e.Owner)) o.Write("a.txt", Text("a"), DateTimeOffset.UtcNow);
        Guid folderId;
        using (var w = e.Open(e.Writer))
        {
            folderId = w.Journal.Current.FolderId;
            // Le rédacteur fabrique une marque avec sa propre signature (comme le ferait un poste modifié).
            var forged = Path.Combine(e.Share, FolderJournal.MetaDirectory, "dechiffrement.json");
            using var o = e.Open(e.Owner);
            var r = FolderDecryption.Run(o, cancel: new CancellationToken(canceled: true)); // marque « en cours » valide, rien de fait
            Assert.False(r.Finished);
            Assert.NotNull(FolderDecryption.Check(e.Share, e.WriterPins, folderId));
            var json = File.ReadAllText(forged);
            File.WriteAllText(forged, json.Replace(e.Owner.Sid, e.Writer.Sid));
            Assert.Null(FolderDecryption.Check(e.Share, e.WriterPins, folderId));
        }
        // Un poste qui n'a jamais ouvert le dossier ne peut rien vérifier.
        Assert.Null(FolderDecryption.Check(e.Share, new PinStore(TestData.TempDir()), folderId));
    }

    [Fact]
    public void AStoppedRunCanBeResumedAndNamesAlreadyTakenGetASuffix()
    {
        using var e = new Env();
        using (var f = e.Open(e.Owner))
        {
            f.Write("a.txt", Text("chiffré"), DateTimeOffset.UtcNow);
            f.Write("b.txt", Text("b"), DateTimeOffset.UtcNow);
            f.CreateDirectory("Sous");
            f.Write("Sous/c.txt", Text("c"), DateTimeOffset.UtcNow);
        }
        File.WriteAllText(Path.Combine(e.Share, "a.txt"), "déposé en clair"); // même nom, déposé à côté sans Algosafe
        using (var f = e.Open(e.Owner))
        {
            int calls = 0;
            using var stop = new CancellationTokenSource();
            var progress = new SyncProgress(_ => { if (++calls == 2) stop.Cancel(); });
            var first = FolderDecryption.Run(f, progress, stop.Token);
            Assert.False(first.Finished);
            Assert.True(first.NotDone > 0);
            Assert.True(FolderJournal.Exists(e.Share));
            Assert.True(FolderDecryption.Inspect(f).Resuming);

            var second = FolderDecryption.Run(f);
            Assert.True(second.Finished);
        }
        Assert.Equal("déposé en clair", File.ReadAllText(Path.Combine(e.Share, "a.txt")));
        Assert.Equal("chiffré", File.ReadAllText(Path.Combine(e.Share, "a (2).txt")));
        Assert.Equal("c", File.ReadAllText(Path.Combine(e.Share, "Sous", "c.txt")));
    }

    /// <summary>Progression synchrone (Progress&lt;T&gt; passe par le contexte de synchronisation, trop tard pour l'essai).</summary>
    private sealed class SyncProgress(Action<(int, int, string)> report) : IProgress<(int Done, int Total, string Path)>
    {
        public void Report((int Done, int Total, string Path) value) => report(value);
    }
}
