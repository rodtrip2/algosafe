using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

// Revue du 12/12, M4 : à la première ouverture sur un poste, un journal raccourci (entrées supprimées sur le partage)
// est repéré par les fichiers signés avec une version de clé plus récente.

public partial class SyncEngineTests
{
    /// <summary>Retire Marc (nouvelle version de clé), fait écrire Claire avec cette version, puis supprime l'entrée du retrait.</summary>
    private void WriteAfterRemovalThenTruncate()
    {
        RemoveMarc();
        var j = FolderJournal.Load(_dir);
        using var claire = new SecureFolder(_dir, j, FolderKeys.Unlock(j.Current, _claire.Protector),
            SigningKey.ImportPrivate(_claire.Key.ExportPrivate()), _claire.Sid);
        claire.Write("apres-retrait.txt", new MemoryStream("écrit avec la nouvelle clé"u8.ToArray()), _clock.GetUtcNow());
        File.Delete(Path.Combine(FolderJournal.JournalDirectory(_dir), "000003.json"));
    }

    [Fact]
    public void ANewPcRefusesAJournalShorterThanTheSignedFiles()
    {
        WriteAfterRemovalThenTruncate();
        var pins = new PinStore(TestData.TempDir());
        var ex = Assert.Throws<InvalidDataException>(() => SecureFolder.LoadJournal(_dir, pins));
        Assert.Contains("raccourci", ex.Message);
        // Rien n'est épinglé : une fois le journal réparé, le poste l'adopte normalement.
        Assert.Null(pins.Get(FolderJournal.Load(_dir).Current.FolderId));
    }

    [Fact]
    public void AFileWithAnUnknownAuthorDoesNotBlockTheFirstOpen()
    {
        WriteAfterRemovalThenTruncate();
        // Le fichier récent est remplacé par un fichier d'un inconnu, ou abîmé : il ne prouve rien.
        var stranger = SigningKey.Generate();
        var known = FolderJournal.Load(_dir).Current.KeyVersion;
        foreach (var f in Directory.GetFiles(_dir, "*.sec", SearchOption.AllDirectories))
        {
            using var s = new FileStream(f, FileMode.Open, FileAccess.ReadWrite);
            if (s.Length < 200) continue;
            var b = new byte[4];
            s.Position = 24;
            s.ReadExactly(b);
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(b) <= known) continue;
            s.Position = 100;
            s.Write(stranger.Fingerprint);
        }
        var pins = new PinStore(TestData.TempDir());
        Assert.Equal(2, SecureFolder.LoadJournal(_dir, pins).Entries.Count);
    }

    [Fact]
    public void AnIntactJournalIsAdoptedOnANewPc()
    {
        RemoveMarc();
        var j = FolderJournal.Load(_dir);
        using (var claire = new SecureFolder(_dir, j, FolderKeys.Unlock(j.Current, _claire.Protector),
            SigningKey.ImportPrivate(_claire.Key.ExportPrivate()), _claire.Sid))
            claire.Write("apres-retrait.txt", new MemoryStream("écrit avec la nouvelle clé"u8.ToArray()), _clock.GetUtcNow());
        var pins = new PinStore(TestData.TempDir());
        Assert.Equal(3, SecureFolder.LoadJournal(_dir, pins).Entries.Count);
    }
}
