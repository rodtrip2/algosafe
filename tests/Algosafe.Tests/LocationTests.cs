using System.Text;
using Algosafe.Core.Crypto;
using Algosafe.Core.Files;
using Algosafe.Core.Signing;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

public partial class SyncEngineTests
{
    [Fact]
    public void AFileMovedByHandOnTheShareIsRejectedAndKeptLocally()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserCreatesDir("Direction");
        cv.UserCreatesDir("Public");
        cv.UserWrites("Direction/salaires.txt", "confidentiel");
        claire.Reconcile();
        marc.Reconcile();

        // Quelqu'un qui a des droits NTFS sur le partage déplace le fichier vers un sous-dossier plus ouvert.
        var e = _claireFolder.List().Single();
        var pub = _claireFolder.FindDirectory("Public")!;
        File.Move(e.SecPath, Path.Combine(pub.PhysicalPath, Path.GetFileName(e.SecPath)));

        var errors = new List<string>();
        Assert.Empty(_marcFolder.List(errors));
        Assert.Contains(errors, x => x.Contains("emplacement non signé"));
        Assert.Contains(e.FileId, _marcFolder.Unreadable);

        marc.Reconcile();
        Assert.Contains("Direction/salaires.txt", mv.Files.Keys); // pas pris pour une suppression
        Assert.DoesNotContain("Public/salaires.txt", mv.Files.Keys);
    }

    [Fact]
    public void ASubfolderMovedByHandOnTheShareIsRejected()
    {
        var (claire, cv) = Agent(_claireFolder, "Claire");
        var (marc, mv) = Agent(_marcFolder, "Marc");
        cv.UserCreatesDir("Direction");
        cv.UserCreatesDir("Public");
        cv.UserWrites("Direction/salaires.txt", "confidentiel");
        claire.Reconcile();
        marc.Reconcile();

        var dir = _claireFolder.FindDirectory("Direction")!;
        var pub = _claireFolder.FindDirectory("Public")!;
        Directory.Move(dir.PhysicalPath, Path.Combine(pub.PhysicalPath, Path.GetFileName(dir.PhysicalPath)));

        var errors = new List<string>();
        var (dirs, files) = _marcFolder.Scan(errors);
        Assert.Equal(["Public"], dirs.Select(d => d.Path));
        Assert.Empty(files);
        Assert.Contains(errors, x => x.Contains("emplacement non signé"));

        marc.Reconcile();
        Assert.Contains("Direction/salaires.txt", mv.Files.Keys);
        Assert.DoesNotContain(mv.Files.Keys, k => k.StartsWith("Public/Direction"));
    }

    [Fact]
    public void MovesMadeByAlgosafeAreSignedForTheirNewPlace()
    {
        var f = _claireFolder;
        f.CreateDirectory("A");
        f.CreateDirectory("B");
        f.CreateDirectory("A/Sous");
        var big = string.Concat(Enumerable.Range(0, 30000).Select(i => $"{i};")); // plusieurs blocs, rechiffrés en flux
        var e = f.Write("A/note.txt", Text(big), DateTimeOffset.UtcNow);
        f.Move(e.FileId, "B/note.txt", e.VersionTag);
        var sub = f.FindDirectory("A/Sous")!;
        f.MoveDirectory(sub.DirId, "B/Sous", sub.VersionTag);
        f.MoveDirectory(f.FindDirectory("B/Sous")!.DirId, "Sous");

        var errors = new List<string>();
        var (dirs, files) = _marcFolder.Scan(errors);
        Assert.Empty(errors);
        Assert.Equal(["B/note.txt"], files.Select(x => x.Name));
        Assert.Equal(["A", "B", "Sous"], dirs.Select(d => d.Path).Order());
        var o = new MemoryStream();
        _marcFolder.DecryptTo(e.FileId, o);
        Assert.Equal(big, Encoding.UTF8.GetString(o.ToArray()));
    }

    [Fact]
    public void AFalsifiedFileIsNotResignedByAMove()
    {
        var f = _claireFolder;
        f.CreateDirectory("A");
        f.CreateDirectory("B");
        var e = f.Write("A/note.txt", Text(new string('x', 100000)), DateTimeOffset.UtcNow);
        var bytes = File.ReadAllBytes(e.SecPath);
        bytes[^200] ^= 1;
        File.WriteAllBytes(e.SecPath, bytes);
        f.Scan();

        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => f.Move(e.FileId, "B/note.txt"));
        Assert.True(File.Exists(e.SecPath));
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, ".algosafe", "tmp")));
        Assert.Empty(Directory.GetFiles(f.FindDirectory("B")!.PhysicalPath, "*.sec"));
    }

    [Fact]
    public void AnItemRestoredFromTheTrashToAnotherPlaceIsResigned()
    {
        var f = _claireFolder;
        f.CreateDirectory("A");
        f.CreateDirectory("A/Sous");
        var e = f.Write("A/note.txt", Text("contenu"), DateTimeOffset.UtcNow);
        f.Delete(e.FileId);
        f.DeleteDirectory(f.FindDirectory("A/Sous")!.DirId);
        f.DeleteDirectory(f.FindDirectory("A")!.DirId);
        // A est vidé de la corbeille : ses éléments reviennent à la racine.
        foreach (var t in f.ListTrash().Where(t => t.Name == "A")) Directory.Delete(t.PhysicalPath, true);
        foreach (var t in f.ListTrash()) f.RestoreFromTrash(t);

        var errors = new List<string>();
        var (dirs, files) = _marcFolder.Scan(errors);
        Assert.Empty(errors);
        Assert.Equal(["note.txt"], files.Select(x => x.Name));
        Assert.Equal(["Sous"], dirs.Select(d => d.Path));
    }
}

public class LocationFormatTests
{
    private static readonly byte[] FolderKey = Primitives.RandomKey();

    private static FileMetadata RoundTrip(FileMetadata m)
    {
        using var author = SigningKey.Generate();
        var output = new MemoryStream();
        EncryptedFile.Encrypt(new MemoryStream([1, 2, 3]), output, m, FolderKey, 1, author);
        output.Position = 0;
        return EncryptedFile.ReadInfo(output, v => v == 1 ? FolderKey : null).Metadata;
    }

    [Fact]
    public void LocationIsSealedWithTheName()
    {
        var parent = Guid.NewGuid();
        Assert.Equal(parent, RoundTrip(new FileMetadata("a.txt", 3, DateTimeOffset.UtcNow, parent)).Location);
        Assert.Equal(Guid.Empty, RoundTrip(new FileMetadata("a.txt", 3, DateTimeOffset.UtcNow, Guid.Empty)).Location);
        // Nom long : l'extension tombe au bord du bourrage, qui s'agrandit.
        var name = new string('n', 256 - 18 - 17 + 1) + ".txt";
        Assert.Equal(parent, RoundTrip(new FileMetadata(name, 3, DateTimeOffset.UtcNow, parent)).Location);
    }

    [Fact]
    public void FilesWrittenBeforeThisProtectionHaveNoLocation()
    {
        Assert.Null(RoundTrip(new FileMetadata("ancien.txt", 3, DateTimeOffset.UtcNow)).Location);
    }
}
