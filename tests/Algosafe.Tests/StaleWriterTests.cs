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
