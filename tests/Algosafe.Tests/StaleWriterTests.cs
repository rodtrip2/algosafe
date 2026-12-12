using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    [Fact]
    public void FileWrittenWithAnOldKeyByARemovedMemberIsRefused()
    {
        // Claire retire Marc : nouvelle version de clé.
        var journal = FolderJournal.Load(_dir);
        using (var ring = FolderKeys.Unlock(journal.Current, _claire.Protector))
        {
            var (record, newRing) = FolderKeys.RemoveMember(journal.Current, ring, _marc.Sid, _claire.Protector, _claire.Key);
            newRing.Dispose();
            journal.Append(record);
        }
        using var claireNow = new SecureFolder(_dir, FolderJournal.Load(_dir), FolderKeys.Unlock(FolderJournal.Load(_dir).Current, _claire.Protector),
            Algosafe.Core.Signing.SigningKey.ImportPrivate(_claire.Key.ExportPrivate()), _claire.Sid);
        var (claire, cv) = Agent(claireNow, "Claire");
        claire.Reconcile();

        // Marc, avec son ancien journal et ses anciennes clés, dépose un fichier.
        _marcFolder.Write("piege.txt", new MemoryStream("contenu piégé"u8.ToArray()), _clock.GetUtcNow());
        var actions = claire.Reconcile();
        Assert.False(cv.Files.ContainsKey("piege.txt"));
        Assert.Contains(actions, a => a.Kind == SyncActionKind.Error && a.Detail!.Contains("ancienne clé"));

        // Un fichier normal de Claire passe toujours.
        cv.UserWrites("normal.txt", "ok");
        claire.Reconcile();
        Assert.Contains(claireNow.List(), e => e.Name == "normal.txt");
    }
}

/// <summary>Revue du 12/12 (E1) : un rédacteur passé lecteur ne fait plus accepter ses fichiers.</summary>
public class DemotionWithoutRotationTests : IDisposable
{
    private readonly User _claire = new("S-1-5-21-1-1-1-1001");
    private readonly User _paul = new("S-1-5-21-1-1-1-1003");
    private readonly string _dir = TestData.TempDir();
    public void Dispose() { _claire.Dispose(); _paul.Dispose(); }

    [Fact]
    public void AddMemberRefusesToDemoteAWriterWithoutANewKey()
    {
        var (record, ring) = FolderKeys.Create(_claire.Protector, _claire.Key, [TestData.Recovery.Public], "Compta");
        using (ring)
        {
            var journal = FolderJournal.Create(_dir, record);
            journal.Append(FolderKeys.AddMember(journal.Current, ring, _paul.Sid, Role.Writer, _paul.Key.PublicKey, _claire.Protector, _claire.Key));
            Assert.Throws<InvalidOperationException>(() =>
                FolderKeys.AddMember(journal.Current, ring, _paul.Sid, Role.Reader, _paul.Key.PublicKey, _claire.Protector, _claire.Key));
        }
    }

    [Fact]
    public void WriterKeyFollowsTheLastEntryOfTheKeyVersion()
    {
        var (record, ring) = FolderKeys.Create(_claire.Protector, _claire.Key, [TestData.Recovery.Public], "Compta");
        using (ring)
        {
            var journal = FolderJournal.Create(_dir, record);
            journal.Append(FolderKeys.AddMember(journal.Current, ring, _paul.Sid, Role.Writer, _paul.Key.PublicKey, _claire.Protector, _claire.Key));
            Assert.NotNull(journal.WriterKey(_paul.Key.Fingerprint, 1));
            // Entrée écrite sans nouvelle version de clé (ancien outil) : Paul lecteur.
            journal.Append(FolderKeys.SetRole(journal.Current, _paul.Sid, Role.Reader, _claire.Protector, _claire.Key));
            Assert.Equal(1u, journal.Current.KeyVersion);
            Assert.Null(journal.WriterKey(_paul.Key.Fingerprint, 1));
        }
    }
}
