using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Signing;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

// Audit du 30/11, « poste et partage » : plafonds à la lecture du partage (F5), liste refusant un auteur sans droit
// d'écriture (M2).

public partial class SyncEngineTests
{
    [Fact]
    public void AnOversizedJournalEntryIsRefused()
    {
        var third = Path.Combine(FolderJournal.JournalDirectory(_dir), "000003.json");
        using (var fs = File.Create(third)) fs.SetLength(ShareLimits.ChainEntry + 1);
        var ex = Assert.Throws<InvalidDataException>(() => FolderJournal.Load(_dir));
        Assert.Contains("anormalement gros", ex.Message);
    }

    [Theory]
    [InlineData(4, 1, 1)]
    [InlineData(ShareLimits.Argon2MaxMemoryKiB + 1, 1, 1)]
    [InlineData(1024, 0, 1)]
    [InlineData(1024, ShareLimits.Argon2MaxIterations + 1, 1)]
    [InlineData(1024, 1, ShareLimits.Argon2MaxParallelism + 1)]
    public void OutOfBoundsArgon2ParametersAreRefused(int memory, int iterations, int parallelism)
    {
        Assert.Throws<InvalidDataException>(() => ShareLimits.Check(new Argon2Parameters(memory, iterations, parallelism)));
        ShareLimits.Check(Argon2Parameters.Default);
    }

    [Fact]
    public void AFileSignedByAKeyWithoutWriteAccessIsLeftOutOfTheList()
    {
        _claireFolder.Write("vrai.txt", new MemoryStream("écrit par Claire"u8.ToArray()), _clock.GetUtcNow());
        // Quelqu'un qui a la clé du dossier (un lecteur, par exemple) fabrique un fichier signé d'une clé à lui.
        var j = FolderJournal.Load(_dir);
        using var forger = new SecureFolder(_dir, j, FolderKeys.Unlock(j.Current, _marc.Protector), SigningKey.Generate(), _marc.Sid);
        // (le fichier est écrit sur le partage ; la relecture qui suit l'écriture le refuse déjà)
        Assert.Throws<InvalidDataException>(() => forger.Write("piège.txt", new MemoryStream("fabriqué"u8.ToArray()), _clock.GetUtcNow()));
        Assert.Equal(2, Directory.GetFiles(_dir, "*.sec").Length);

        var errors = new List<string>();
        var list = _claireFolder.List(errors);
        Assert.Equal("vrai.txt", Assert.Single(list).Name);
        Assert.Contains(errors, e => e.Contains("sans droit d'écriture"));
    }
}

public partial class SyncEngineTests
{
    [Fact]
    public void AnEndedTemporaryAccessIsEnforcedByTheMembersOwnPc()
    {
        var file = _claireFolder.Write("note.txt", new MemoryStream("contenu fictif"u8.ToArray()), _clock.GetUtcNow());
        var journal = FolderJournal.Load(_dir);
        var ring = FolderKeys.Unlock(journal.Current, _marc.Protector); // clé obtenue pendant l'accès
        journal.Append(FolderKeys.SetExpiry(journal.Current, _marc.Sid, DateTimeOffset.UtcNow.AddMinutes(-1), _claire.Protector, _claire.Key));

        // L'agent d'un administrateur n'est pas passé : Marc est encore dans la liste, mais son poste refuse de lui-même.
        var j = FolderJournal.Load(_dir);
        Assert.NotNull(j.Current.Member(_marc.Sid));
        Assert.Throws<AccessEndedException>(() => FolderKeys.Unlock(j.Current, _marc.Protector));
        using var marc = new SecureFolder(_dir, j, ring, SigningKey.ImportPrivate(_marc.Key.ExportPrivate()), _marc.Sid);
        Assert.NotNull(marc.AccessEnd);
        Assert.False(marc.CanWrite);
        Assert.Throws<AccessEndedException>(() => marc.DecryptTo(file.FileId, Stream.Null));
        Assert.Throws<UnauthorizedAccessException>(() => marc.Write("autre.txt", new MemoryStream("x"u8.ToArray()), _clock.GetUtcNow()));
    }
}
