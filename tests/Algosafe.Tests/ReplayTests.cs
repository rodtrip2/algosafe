using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

// Audit du 30/11, M5 : une ancienne version valide remise sur le partage (copiée depuis .algosafe\versions) est refusée
// par les postes qui ont déjà reçu une version plus récente.

public partial class SyncEngineTests
{
    /// <summary>Claire écrit deux versions ; renvoie le fichier et le chemin de la première, archivée.</summary>
    private (RemoteEntry Current, string OldSec) TwoVersions()
    {
        var v1 = _claireFolder.Write("planning.txt", new MemoryStream("ancien planning"u8.ToArray()), _clock.GetUtcNow());
        var v2 = _claireFolder.Write("planning.txt", new MemoryStream("nouveau planning"u8.ToArray()), _clock.GetUtcNow(), v1.FileId, v1.VersionTag);
        Assert.Equal(1, v1.Revision);
        Assert.Equal(2, v2.Revision);
        var old = Assert.Single(Directory.GetFiles(Path.Combine(_dir, FolderJournal.MetaDirectory, "versions", v1.FileId.ToString()), "*.sec"));
        return (v2, old);
    }

    [Fact]
    public void RevisionsGoUpWithEveryWriteRenameAndRestore()
    {
        var (v2, _) = TwoVersions();
        var renamed = _claireFolder.WriteFrom(v2.FileId, "planning 2027.txt", v2.FileId, v2.VersionTag);
        Assert.Equal(3, renamed.Revision);
        var restored = _claireFolder.RestoreVersion(v2.FileId, _claireFolder.ListVersions(v2.FileId).Last());
        Assert.Equal(4, restored.Revision);
        // Conflit : la copie est un nouveau fichier, elle repart de 1.
        var copy = _claireFolder.WriteFrom(v2.FileId, "planning (copie).txt", Guid.NewGuid());
        Assert.Equal(1, copy.Revision);
    }

    [Fact]
    public void AnOldVersionPutBackOnTheShareIsRefusedAndOverwrittenByAWriterHoldingTheLatest()
    {
        var (current, oldSec) = TwoVersions();
        var (marc, mv) = Agent(_marcFolder, "Marc");
        marc.Reconcile();
        mv.Open(marc, "planning.txt"); // Marc a la dernière version sur son poste
        marc.Reconcile();

        // Quelqu'un qui écrit sur le partage remet l'ancienne version, valide et signée par Claire.
        File.Copy(oldSec, current.SecPath, overwrite: true);
        var actions = marc.Reconcile();
        Assert.Contains(actions, a => a.Kind == SyncActionKind.Uploaded && a.Detail!.Contains("version plus ancienne"));
        var now = _claireFolder.Find(current.FileId)!;
        Assert.Equal(3, now.Revision);
        var ms = new MemoryStream();
        _claireFolder.DecryptTo(current.FileId, ms);
        Assert.Equal("nouveau planning", System.Text.Encoding.UTF8.GetString(ms.ToArray()));
    }

    [Fact]
    public void AnOldVersionIsRefusedAtOpeningUntilTheUserAcceptsIt()
    {
        var (current, oldSec) = TwoVersions();
        var (marc, mv) = Agent(_marcFolder, "Marc");
        marc.Reconcile(); // espace réservé seulement : rien à renvoyer
        File.Copy(oldSec, current.SecPath, overwrite: true);

        var actions = marc.Reconcile();
        Assert.Contains(actions, a => a.Kind == SyncActionKind.Error && a.Detail!.Contains("version plus ancienne"));
        Assert.Equal([current.FileId], marc.ReplayedFiles);
        Assert.Throws<InvalidDataException>(() => mv.Open(marc, "planning.txt"));

        // Serveur restauré depuis une sauvegarde : l'utilisateur accepte les versions plus anciennes.
        Assert.Equal(1, marc.AcceptOlderVersions());
        marc.Reconcile();
        mv.Open(marc, "planning.txt");
        Assert.Equal("ancien planning", mv.Text("planning.txt"));
    }

    [Fact]
    public void TheRevisionIsSealedAfterTheOtherExtensions()
    {
        var key = Algosafe.Core.Crypto.Primitives.RandomKey();
        using var author = Algosafe.Core.Signing.SigningKey.Generate();
        var m = new FileMetadata("a.txt", 1, DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000), Guid.NewGuid(), new string('B', 64), 42, FileMarks.ReadOnly | FileMarks.System);
        var ms = new MemoryStream();
        EncryptedFile.Encrypt(new MemoryStream([7]), ms, m, key, 1, author, Guid.NewGuid());
        ms.Position = 0;
        Assert.Equal(m, EncryptedFile.ReadInfo(ms, _ => key).Metadata);
        Assert.Throws<ArgumentException>(() => EncryptedFile.Encrypt(new MemoryStream([7]), new MemoryStream(), m with { Revision = 0 }, key, 1, author, Guid.NewGuid()));
    }

    [Fact]
    public void TheRefusedListIsReadWithoutWaitingForAPassInProgress()
    {
        // Un passage peut durer (tout le contenu téléchargé quand un dossier devient disponible hors ligne) : le menu de
        // l'icône lit cette liste et restait figé jusqu'à la fin du passage. On rend la liste du dernier passage terminé.
        var (current, oldSec) = TwoVersions();
        var (marc, _) = Agent(_marcFolder, "Marc");
        marc.Reconcile();
        File.Copy(oldSec, current.SecPath, overwrite: true);
        marc.Reconcile();
        Assert.Equal([current.FileId], marc.ReplayedFiles);

        var gate = typeof(SyncEngine).GetField("_gate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(marc)!;
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var pass = new Thread(() => { lock (gate) { held.Set(); release.Wait(TimeSpan.FromSeconds(30)); } });
        pass.Start();
        Assert.True(held.Wait(TimeSpan.FromSeconds(10)));
        try
        {
            IReadOnlyCollection<Guid>? seen = null;
            var read = new Thread(() => seen = marc.ReplayedFiles);
            read.Start();
            Assert.True(read.Join(TimeSpan.FromSeconds(5)), "la liste attend la fin du passage");
            Assert.Equal([current.FileId], seen);
        }
        finally { release.Set(); pass.Join(); }
    }
}
