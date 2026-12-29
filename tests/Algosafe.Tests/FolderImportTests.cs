using Algosafe.Core.Text;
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
        var progress = new SyncProgress(p => { if (p.Item == 1) cancel.Cancel(); });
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

    /// <summary>Contenu brut (octets du partage) de chaque fichier sous <paramref name="root"/>, par chemin relatif.</summary>
    private static Dictionary<string, byte[]> Snapshot(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(root, f), File.ReadAllBytes);

    /// <summary>
    /// Un dossier Algosafe rangé dans le dossier chiffré ensuite, et l'annuaire / les fiches de présence posés à côté de
    /// lui, restent tels quels : ce ne sont pas des fichiers en clair (jusqu'à la 0.50.0, ils étaient chiffrés une seconde
    /// fois et retirés, ce qui rendait le dossier rangé dedans injoignable).
    /// </summary>
    [Fact]
    public void ANestedAlgosafeFolderAndTheTechnicalFoldersAreLeftAlone()
    {
        var share = TestData.TempDir();
        var innerPath = Path.Combine(share, "Équipe");
        Directory.CreateDirectory(innerPath);
        var (inner, innerOwner) = Secure(innerPath);
        using var _io = innerOwner;
        using (inner) inner.Write("protocole.docx", new MemoryStream("version 3"u8.ToArray()), DateTimeOffset.UtcNow);
        Directory.CreateDirectory(Path.Combine(share, ".algosafe-annuaire"));
        File.WriteAllText(Path.Combine(share, ".algosafe-annuaire", "S-1-5-21-1-2-3-1001.json"), "{}");
        Directory.CreateDirectory(Path.Combine(share, ".algosafe-postes"));
        File.WriteAllText(Path.Combine(share, ".algosafe-postes", "ABCDEF.json"), "{}");
        File.WriteAllText(Path.Combine(share, "notes.txt"), "à chiffrer");
        var before = Snapshot(innerPath);

        var survey = FolderImport.Inspect(share);
        Assert.Empty(survey.Blockers);
        Assert.Equal(1, survey.Files);

        var (folder, owner) = Secure(share);
        using var _o = owner;
        using var _f = folder;
        Assert.Equal("notes.txt", Assert.Single(folder.FindPlainFiles()).LogicalPath);
        var result = FolderImport.Run(folder);
        Assert.Equal(1, result.Encrypted);
        Assert.Empty(folder.FindPlainFiles());
        Assert.True(File.Exists(Path.Combine(share, ".algosafe-annuaire", "S-1-5-21-1-2-3-1001.json")));
        Assert.True(File.Exists(Path.Combine(share, ".algosafe-postes", "ABCDEF.json")));
        Assert.Equal(before.Keys.Order(), Snapshot(innerPath).Keys.Order());
        Assert.Empty(NestedFolderRepair.Find(folder.List()));
    }

    /// <summary>
    /// Réparation d'un dossier rangé dedans chiffré par erreur par une version précédente : ses fichiers sont remis à
    /// leur place octet pour octet, il se rouvre, et la copie du dossier englobant part à la corbeille.
    /// </summary>
    [Fact]
    public void ANestedFolderEncryptedByMistakeIsPutBack()
    {
        var share = TestData.TempDir();
        var innerPath = Path.Combine(share, "Équipe");
        Directory.CreateDirectory(innerPath);
        var (inner, innerOwner) = Secure(innerPath);
        using var _io = innerOwner;
        using (inner)
        {
            inner.CreateDirectory("Comptes rendus");
            inner.Write("Comptes rendus/janvier.docx", new MemoryStream("réunion"u8.ToArray()), DateTimeOffset.UtcNow);
            inner.Write("protocole.docx", new MemoryStream("version 3"u8.ToArray()), DateTimeOffset.UtcNow);
        }
        var before = Snapshot(innerPath);
        var (folder, owner) = Secure(share);
        using var _o = owner;
        using var _f = folder;

        // Ce que faisait la 0.50.0 : chaque fichier du dossier rangé dedans pris pour un fichier en clair.
        foreach (var f in Directory.GetFiles(innerPath, "*", SearchOption.AllDirectories))
            folder.EncryptPlainFile(new SecureFolder.PlainFile(f, "Équipe/" + Path.GetRelativePath(innerPath, f).Replace(Path.DirectorySeparatorChar, '/'), new FileInfo(f).Length));
        Assert.False(FolderJournal.Exists(innerPath));

        var nested = Assert.Single(NestedFolderRepair.Find(folder.List()));
        Assert.Equal("Équipe", nested.LogicalPath);
        Assert.Equal(before.Count, nested.Files);
        var result = NestedFolderRepair.Restore(folder, nested);
        Assert.Empty(result.Failed);
        Assert.Equal(before.Count, result.Restored);
        Assert.True(result.Trashed);

        Assert.True(FolderJournal.Exists(innerPath));
        var after = Snapshot(innerPath);
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        foreach (var (k, v) in before) Assert.Equal(v, after[k]);
        Assert.DoesNotContain(folder.List(), e => e.Name.StartsWith("Équipe/", StringComparison.Ordinal));
        Assert.Contains(folder.ListTrash(), t => t.IsDirectory && t.Name == "Équipe");
        Assert.Empty(folder.FindPlainFiles());

        var journal = FolderJournal.Load(innerPath);
        using var reopened = new SecureFolder(innerPath, journal, FolderKeys.Unlock(journal.Current, innerOwner.Protector),
            Algosafe.Core.Signing.SigningKey.ImportPrivate(innerOwner.Key.ExportPrivate()), innerOwner.Sid);
        Assert.Equal("version 3", Read(reopened, "protocole.docx"));
        Assert.Equal("réunion", Read(reopened, "Comptes rendus/janvier.docx"));
    }

    [Fact]
    public void ListingAFolderShowsThatItMovesForwardAndCanBeStopped()
    {
        var share = TestData.TempDir();
        Directory.CreateDirectory(Path.Combine(share, "Sous"));
        File.WriteAllText(Path.Combine(share, "a.txt"), "a");
        var seen = new List<WorkProgress>();
        FolderImport.Inspect(share, new SyncProgress(seen.Add));
        Assert.Equal(2, seen.Count); // un signal par répertoire
        Assert.Contains("1 ", seen[1].Name);
        Assert.EndsWith("Sous", seen[1].Name);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => FolderImport.Inspect(share, cancel: cancel.Token));
    }

    /// <summary>Rappel synchrone (<see cref="Progress{T}"/> passe par le contexte et arriverait trop tard).</summary>
    private sealed class SyncProgress(Action<WorkProgress> report) : IProgress<WorkProgress>
    {
        public void Report(WorkProgress value) => report(value);
    }
}
