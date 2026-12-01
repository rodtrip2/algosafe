using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

// Limites des correctifs de l'audit réduites : journal restauré puis modifié (choix d'un administrateur), anciennes
// versions et corbeille d'une personne retirée rechiffrées si ce poste les connaissait.

public partial class SyncEngineTests
{
    /// <summary>Restauration du partage puis modification par un administrateur : le journal du partage diverge.</summary>
    private PinStore DivergedJournal()
    {
        var pins = new PinStore(TestData.TempDir());
        RemoveMarc();
        Assert.Equal(3, SecureFolder.LoadJournal(_dir, pins).Entries.Count);
        File.Delete(Path.Combine(FolderJournal.JournalDirectory(_dir), "000003.json"));
        var journal = FolderJournal.Load(_dir);
        journal.Append(FolderKeys.SetExpiry(journal.Current, _marc.Sid, DateTimeOffset.UtcNow.AddDays(30), _claire.Protector, _claire.Key));
        return pins;
    }

    [Fact]
    public void ADivergentJournalIsRefusedThenPutBackByAnAdministrator()
    {
        var pins = DivergedJournal();
        var folderId = FolderJournal.Load(_dir).Current.FolderId;

        // Le retrait de Marc, perdu dans la restauration, ne se recolle pas à la nouvelle entrée : refus, rien n'est écrit.
        var ex = Assert.Throws<InvalidDataException>(() => SecureFolder.LoadJournal(_dir, pins));
        Assert.Contains("remplacée", ex.Message);
        Assert.NotNull(FolderJournal.Load(_dir).Current.Member(_marc.Sid));
        Assert.Single(ChainCopies.DivergentEntries(pins, folderId.ToString(), FolderJournal.JournalDirectory(_dir)));

        // L'administrateur remet le journal de ce poste : la modification faite depuis est mise de côté, à refaire.
        var aside = SecureFolder.RestoreJournalFromThisPc(_dir, folderId, pins);
        var set = Assert.Single(aside);
        Assert.NotNull(set.Member(_marc.Sid)!.Expires);
        var j = SecureFolder.LoadJournal(_dir, pins);
        Assert.Equal(3, j.Entries.Count);
        Assert.Null(j.Current.Member(_marc.Sid));
        Assert.Single(Directory.GetFiles(Path.Combine(_dir, FolderJournal.MetaDirectory, "journal-ecarte"), "*.json", SearchOption.AllDirectories));
    }

    [Fact]
    public void AnAdministratorCanKeepTheShareJournalOnThisPc()
    {
        var pins = DivergedJournal();
        var folderId = FolderJournal.Load(_dir).Current.FolderId;
        Assert.Throws<InvalidDataException>(() => SecureFolder.LoadJournal(_dir, pins));

        pins.ForgetLatest(folderId.ToString());
        var j = SecureFolder.LoadJournal(_dir, pins);
        Assert.NotNull(j.Current.Member(_marc.Sid));
        Assert.Empty(ChainCopies.DivergentEntries(pins, folderId.ToString(), FolderJournal.JournalDirectory(_dir)));
    }

    [Fact]
    public void OldVersionsOfARemovedWriterAreReencryptedWhenThisPcKnewThem()
    {
        var v1 = _marcFolder.Write("marc.txt", new MemoryStream("version 1"u8.ToArray()), _clock.GetUtcNow());
        var v2 = _marcFolder.Write("marc.txt", new MemoryStream("version 2"u8.ToArray()), _clock.GetUtcNow(), v1.FileId, v1.VersionTag);
        var gone = _marcFolder.Write("brouillon.txt", new MemoryStream("mis à la corbeille"u8.ToArray()), _clock.GetUtcNow());
        _marcFolder.Delete(gone.FileId, gone.VersionTag);

        // Juste avant le retrait, le poste de l'administrateur retient tout ce qu'il accepte (versions et corbeille comprises).
        var known = new KnownVersions(Path.Combine(TestData.TempDir(), "connues.txt"));
        Assert.True(known.Add(_claireFolder.AcceptedVersions()) >= 3);
        RemoveMarc();

        // Après le retrait, Marc remplace son fichier avec l'ancienne clé : la version 2 rejoint les versions précédentes.
        var forged = _marcFolder.Write("marc.txt", new MemoryStream("piégé"u8.ToArray()), _clock.GetUtcNow(), v2.FileId, v2.VersionTag);
        var j = FolderJournal.Load(_dir);
        using var claire = new SecureFolder(_dir, j, FolderKeys.Unlock(j.Current, _claire.Protector),
            SigningKey.ImportPrivate(_claire.Key.ExportPrivate()), _claire.Sid) { IsKnownVersion = known.Contains };

        var r = claire.ReencryptOldFiles(j.RevokedBelow());
        // Seule la version piégée reste à l'ancienne clé ; les versions précédentes et la corbeille sont rechiffrées.
        Assert.Single(r.Errors, e => e.Contains("ancienne clé"));
        using var ring = FolderKeys.Unlock(j.Current, _claire.Protector);
        uint KeyVersion(string path)
        {
            using var s = File.OpenRead(path);
            return EncryptedFile.ReadInfo(s, ring.ForVersion).FolderKeyVersion;
        }
        var versions = Directory.GetFiles(Path.Combine(_dir, FolderJournal.MetaDirectory, "versions", v1.FileId.ToString()), "*.sec");
        Assert.Equal(2, versions.Length);
        Assert.All(versions, v => Assert.Equal(j.Current.KeyVersion, KeyVersion(v)));
        var trash = Directory.GetFiles(Path.Combine(_dir, FolderJournal.MetaDirectory, "corbeille"), "*.sec");
        Assert.All(trash, t => Assert.Equal(j.Current.KeyVersion, KeyVersion(t)));

        // Sans la mémoire du poste, la version piégée est toujours refusée.
        claire.IsKnownVersion = null;
        Assert.Throws<InvalidDataException>(() => claire.DecryptTo(forged.FileId, Stream.Null));
    }
}
