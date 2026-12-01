using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    /// <summary>Paul est ajouté puis retiré : renvoie le dossier rouvert par Claire et Marc, et la clé v1 que Paul a gardée.</summary>
    private (SecureFolder Claire, SecureFolder Marc, byte[] PaulKey) AddThenRemovePaul(User paul)
    {
        var journal = FolderJournal.Load(_dir);
        using var ring = FolderKeys.Unlock(journal.Current, _claire.Protector);
        journal.Append(FolderKeys.AddMember(journal.Current, ring, paul.Sid, Role.Writer, paul.Key.PublicKey, _claire.Protector, _claire.Key));
        var paulKey = FolderKeys.Unlock(journal.Current, paul.Protector).ForVersion(1)!.ToArray();
        var (removed, ring2) = FolderKeys.RemoveMember(journal.Current, ring, paul.Sid, _claire.Protector, _claire.Key);
        ring2.Dispose();
        journal.Append(removed);
        var j = FolderJournal.Load(_dir);
        return (new SecureFolder(_dir, j, FolderKeys.Unlock(j.Current, _claire.Protector), _claire.Key, _claire.Sid),
                new SecureFolder(_dir, FolderJournal.Load(_dir), FolderKeys.Unlock(j.Current, _marc.Protector), _marc.Key, _marc.Sid),
                paulKey);
    }

    [Fact]
    public void RemovingAMemberMarksOlderKeyVersionsForReencryption()
    {
        Assert.Equal(0u, _claireFolder.Journal.RevokedBelow());
        using var paul = new User("S-1-5-21-1-1-1-1003");
        var (claire, marc, _) = AddThenRemovePaul(paul);
        using (claire) using (marc)
            Assert.Equal(2u, claire.Journal.RevokedBelow());
    }

    [Fact]
    public void OldFilesAreReencryptedSoARemovedMemberCanNoLongerReadThem()
    {
        var f = _claireFolder;
        f.CreateDirectory("Sous");
        var a = f.Write("Sous/a.txt", Text("contenu a"), DateTimeOffset.UtcNow);
        var b = f.Write("b.txt", Text("v1"), DateTimeOffset.UtcNow);
        b = f.Write("b.txt", Text("v2"), DateTimeOffset.UtcNow, b.FileId, b.VersionTag); // une version précédente
        var c = f.Write("c.txt", Text("à jeter"), DateTimeOffset.UtcNow);
        f.Delete(c.FileId); // dans la corbeille

        using var paul = new User("S-1-5-21-1-1-1-1003");
        var (claire, marc, paulKey) = AddThenRemovePaul(paul);
        using (claire) using (marc)
        {
            bool PaulReads(string file)
            {
                using var s = File.OpenRead(file);
                try { EncryptedFile.ReadInfo(s, v => v == 1 ? paulKey : null); return true; }
                catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or UnauthorizedAccessException or InvalidDataException) { return false; }
            }
            string[] All() => Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)
                .Where(p => p.EndsWith(".sec") || p.EndsWith(SecureFolder.DirectoryMetaFile)).ToArray();
            Assert.Equal(5, All().Count(PaulReads)); // a, b, version de b, c (corbeille), en-tête de Sous

            var first = claire.ReencryptOldFiles(claire.Journal.RevokedBelow(), maxBytes: 1);
            Assert.Equal(1, first.Done);
            Assert.True(first.Remaining >= 4); // 4 éléments chiffrés, plus les événements du journal d'activité
            var rest = claire.ReencryptOldFiles(claire.Journal.RevokedBelow());
            Assert.Equal(0, rest.Remaining);
            Assert.Equal(first.Remaining, rest.Done);
            Assert.Empty(rest.Errors);
            // Le journal d'activité est rechiffré et reste lisible (resigné par l'administrateur, auteur inchangé).
            var rejected = new List<string>();
            var activity = marc.ReadActivity(DateTimeOffset.MinValue, rejected);
            Assert.Empty(rejected);
            Assert.Contains(activity, e => e.Kind == ActivityKind.Created && e.Path == "Sous/a.txt" && e.Sid == _claire.Sid);
            foreach (var act in Directory.EnumerateFiles(Path.Combine(_dir, ".algosafe", "activite"), "*.json", SearchOption.AllDirectories))
                Assert.Contains("\"KeyVersion\":2", File.ReadAllText(act));
            Assert.DoesNotContain(All(), PaulReads);
            Assert.Equal(0, claire.ReencryptOldFiles(2).Remaining);

            // Tout reste lisible, au même endroit, sous le même nom.
            var (dirs, files) = marc.Scan();
            Assert.Equal(["Sous"], dirs.Select(d => d.Path));
            Assert.Equal(["b.txt", "Sous/a.txt"], files.Select(e => e.Name).Order());
            Assert.All(files, e => Assert.Equal(2u, e.KeyVersion));
            var o = new MemoryStream();
            marc.DecryptTo(a.FileId, o);
            Assert.Equal("contenu a", System.Text.Encoding.UTF8.GetString(o.ToArray()));
            Assert.Single(claire.ListVersions(b.FileId));
            Assert.Single(claire.ListTrash());
        }
    }

    [Fact]
    public void OtherWorkstationsAdoptAReencryptedFileWithoutDownloadOrConflict()
    {
        var (claireAgent, cv) = Agent(_claireFolder, "Claire");
        var (marcAgent, mv) = Agent(_marcFolder, "Marc");
        cv.UserWrites("lu.txt", "lu");
        cv.UserWrites("modifié.txt", "v1");
        claireAgent.Reconcile();
        marcAgent.Reconcile();
        mv.Open(marcAgent, "lu.txt");
        mv.Open(marcAgent, "modifié.txt");
        marcAgent.Reconcile();

        using var paul = new User("S-1-5-21-1-1-1-1003");
        var (claire, marc, _) = AddThenRemovePaul(paul);
        using (claire) using (marc)
        {
            Assert.Equal(0, claire.ReencryptOldFiles(2).Remaining); // 2 fichiers et les événements du journal d'activité
            mv.UserWrites("modifié.txt", "v2 de Marc");
            var engine = new SyncEngine(marc, mv, marcAgent.State, "Marc", _clock);
            mv.Engine = engine;
            var actions = engine.Reconcile();
            Assert.DoesNotContain(actions, x => x.Kind is SyncActionKind.Conflict or SyncActionKind.PlaceholderUpdated or SyncActionKind.Downloaded);
            Assert.Contains(actions, x => x.Kind == SyncActionKind.Uploaded && x.Name == "modifié.txt");
            Assert.Equal("lu", mv.Text("lu.txt")); // copie locale gardée telle quelle
            var o = new MemoryStream();
            claire.DecryptTo(claire.List().Single(e => e.Name == "modifié.txt").FileId, o);
            Assert.Equal("v2 de Marc", System.Text.Encoding.UTF8.GetString(o.ToArray()));
        }
    }
}

public partial class SyncEngineTests
{
    [Fact]
    public void AReencryptionMarkFromAWriterIsNotTrusted()
    {
        var (claireAgent, cv) = Agent(_claireFolder, "Claire");
        cv.UserWrites("note.txt", "v1");
        claireAgent.Reconcile();
        var e = _claireFolder.List().Single();

        // Marc, simple rédacteur, change le contenu en prétendant n'avoir fait que rechiffrer.
        using var ring = FolderKeys.Unlock(_marcFolder.Journal.Current, _marc.Protector);
        var tmp = e.SecPath + ".faux";
        using (var o = File.Create(tmp))
            EncryptedFile.Encrypt(new MemoryStream("changé en douce"u8.ToArray()), o,
                new FileMetadata("note.txt", 15, e.Modified, Guid.Empty, e.VersionTag, (e.Revision ?? 0) + 1), ring.Current, ring.CurrentVersion, _marc.Key, e.FileId);
        File.Move(tmp, e.SecPath, overwrite: true);

        var actions = claireAgent.Reconcile();
        Assert.Contains(actions, x => x.Name == "note.txt" && x.Kind is SyncActionKind.Downloaded or SyncActionKind.PlaceholderUpdated);
    }
}

public class ReencryptFormatTests
{
    [Fact]
    public void TheReencryptionMarkIsSealedWithTheOtherExtensions()
    {
        var key = Algosafe.Core.Crypto.Primitives.RandomKey();
        using var author = Algosafe.Core.Signing.SigningKey.Generate();
        var tag = new string('A', 64);
        var parent = Guid.NewGuid();
        foreach (var m in new[] { new FileMetadata("a.txt", 1, DateTimeOffset.UtcNow, parent, tag), new FileMetadata("a.txt", 1, DateTimeOffset.UtcNow, null, tag) })
        {
            var output = new MemoryStream();
            EncryptedFile.Encrypt(new MemoryStream([1]), output, m, key, 1, author);
            output.Position = 0;
            var back = EncryptedFile.ReadInfo(output, _ => key).Metadata;
            Assert.Equal(m.Location, back.Location);
            Assert.Equal(tag, back.ReencryptedFrom);
        }
    }
}
