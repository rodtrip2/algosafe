using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

/// <summary>Chiffrement sur place d'un dossier ordinaire (clic droit « Ajouter à Algosafe »).</summary>
public class FolderImportTests
{
    /// <summary>Fait du dossier existant <paramref name="share"/> un dossier Algosafe, comme la fenêtre « Chiffrer un dossier existant ».</summary>
    private static (SecureFolder Folder, User Owner) Secure(string share)
    {
        var owner = new User("S-1-5-21-6-6-6-1001");
        var (genesis, ring) = FolderKeys.Create(owner.Protector, owner.Key, [TestData.Recovery.Public], "Essai");
        ring.Dispose();
        var journal = FolderJournal.Create(share, genesis);
        var folder = new SecureFolder(share, journal, FolderKeys.Unlock(journal.Current, owner.Protector),
            Algosafe.Core.Signing.SigningKey.ImportPrivate(owner.Key.ExportPrivate()), owner.Sid);
        return (folder, owner);
    }

    private static string Read(SecureFolder f, string name)
    {
        var ms = new MemoryStream();
        f.DecryptTo(f.List().Single(e => e.Name == name).FileId, ms);
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    [Fact]
    public void AnOrdinaryFolderIsEncryptedInPlaceKeepingItsTree()
    {
        var share = TestData.TempDir();
        File.WriteAllText(Path.Combine(share, "planning.xlsx"), "gardes de nuit");
        Directory.CreateDirectory(Path.Combine(share, "Comptes rendus", "2026"));
        File.WriteAllText(Path.Combine(share, "Comptes rendus", "2026", "janvier.docx"), "réunion d'équipe");
        File.WriteAllText(Path.Combine(share, "desktop.ini"), "[.ShellClassInfo]");
        var before = File.GetLastWriteTimeUtc(Path.Combine(share, "planning.xlsx"));

        var survey = FolderImport.Inspect(share);
        Assert.Empty(survey.Blockers);
        Assert.Equal(2, survey.Files);
        Assert.Equal(2, survey.Directories);

        var (folder, owner) = Secure(share);
        using var _o = owner;
        using var _f = folder;
        var result = FolderImport.Run(folder);
        Assert.Equal(2, result.Encrypted);
        Assert.Empty(result.Failed);
        Assert.Equal(0, result.NotDone);

        Assert.False(File.Exists(Path.Combine(share, "planning.xlsx")));
        Assert.False(Directory.Exists(Path.Combine(share, "Comptes rendus")));
        Assert.True(File.Exists(Path.Combine(share, "desktop.ini"))); // laissé : ce n'est pas un fichier de l'utilisateur
        Assert.Equal("gardes de nuit", Read(folder, "planning.xlsx"));
        Assert.Equal("réunion d'équipe", Read(folder, "Comptes rendus/2026/janvier.docx"));
        Assert.True(Math.Abs((before - folder.List().Single(e => e.Name == "planning.xlsx").Modified.UtcDateTime).TotalSeconds) < 2); // date d'origine gardée
        Assert.Empty(folder.FindPlainFiles());
    }

    [Fact]
    public void AFileOpenElsewhereStaysUnencryptedAndCanBeTakenLater()
    {
        if (!OperatingSystem.IsWindows()) return; // verrous de partage des fichiers : propres à Windows
        var share = TestData.TempDir();
        File.WriteAllText(Path.Combine(share, "ouvert.xlsx"), "en cours d'édition");
        File.WriteAllText(Path.Combine(share, "libre.txt"), "fermé");
        var (folder, owner) = Secure(share);
        using var _o = owner;
        using var _f = folder;

        FolderImport.Result result;
        using (new FileStream(Path.Combine(share, "ouvert.xlsx"), FileMode.Open, FileAccess.ReadWrite, FileShare.Read)) // ouvert en écriture par un tableur
            result = FolderImport.Run(folder);
        Assert.Equal(1, result.Encrypted);
        Assert.Equal("ouvert.xlsx", Assert.Single(result.Failed).Path);
        Assert.True(File.Exists(Path.Combine(share, "ouvert.xlsx")));
        Assert.DoesNotContain(folder.List(), e => e.Name == "ouvert.xlsx");

        // Fermé : un nouveau passage le reprend.
        var again = FolderImport.Run(folder);
        Assert.Equal(1, again.Encrypted);
        Assert.Equal("en cours d'édition", Read(folder, "ouvert.xlsx"));
    }

    [Fact]
    public void StoppingLeavesTheRestForLater()
    {
        var share = TestData.TempDir();
        for (int i = 0; i < 3; i++) File.WriteAllText(Path.Combine(share, $"f{i}.txt"), $"contenu {i}");
        var (folder, owner) = Secure(share);
        using var _o = owner;
        using var _f = folder;
        using var cancel = new CancellationTokenSource();
        var progress = new SyncProgress(p => { if (p.Done == 1) cancel.Cancel(); });
        var result = FolderImport.Run(folder, progress, cancel.Token);
        Assert.Equal(1, result.Encrypted);
        Assert.Equal(2, result.NotDone);
        Assert.Equal(2, folder.FindPlainFiles().Count);
    }

    [Fact]
    public void ReservedNamesAndAlgosafeFoldersAreRefused()
    {
        var plain = TestData.TempDir();
        Directory.CreateDirectory(Path.Combine(plain, Guid.NewGuid().ToString()));
        File.WriteAllText(Path.Combine(plain, "ancien.sec"), "?");
        Assert.Contains(FolderImport.Inspect(plain).Blockers, b => b.Contains("ancien.sec"));

        var share = TestData.TempDir();
        var (folder, owner) = Secure(share);
        using var _o = owner;
        using var _f = folder;
        Assert.NotEmpty(FolderImport.Inspect(share).Blockers);
        var inside = Path.Combine(share, "Nouveau dossier");
        Directory.CreateDirectory(inside);
        Assert.NotEmpty(FolderImport.Inspect(inside).Blockers);
        Assert.Equal(Path.GetFullPath(share).TrimEnd(Path.DirectorySeparatorChar), FolderImport.EnclosingAlgosafeFolder(inside));
        Assert.Null(FolderImport.EnclosingAlgosafeFolder(plain));
    }

    /// <summary>Rappel synchrone (<see cref="Progress{T}"/> passe par le contexte et arriverait trop tard).</summary>
    private sealed class SyncProgress(Action<(int Done, int Total, string Path)> report) : IProgress<(int Done, int Total, string Path)>
    {
        public void Report((int Done, int Total, string Path) value) => report(value);
    }
}
