using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

/// <summary>Dossier déplacé sur le partage (0.38.0) : retrouvé par identifiant, chemins retenus transposés.</summary>
public class ShareMoveTests
{
    private readonly User _claire = new("S-1-5-21-1-1-1-1001");

    private Guid NewFolder(string path)
    {
        var (record, ring) = FolderKeys.Create(_claire.Protector, _claire.Key, [TestData.Recovery.Public], "Cardiologie");
        ring.Dispose();
        FolderJournal.Create(path, record);
        return record.FolderId;
    }

    [Fact]
    public void MovedFolderIsFoundTwoLevelsDownButNotInsideAnotherAlgosafeFolder()
    {
        var share = TestData.TempDir();
        var id = NewFolder(Path.Combine(share, "Algosafe", "Essai"));
        NewFolder(Path.Combine(share, "Algosafe", "Autre"));
        var moved = Path.Combine(share, "Archives", "2026", "Essai");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        Directory.Move(Path.Combine(share, "Algosafe", "Essai"), moved);

        Assert.Equal([moved], ShareMove.FindById([share], id, depth: 3));
        Assert.Empty(ShareMove.FindById([share], id, depth: 2)); // trop profond
        Assert.Equal([moved], ShareMove.FindById([Path.Combine(share, "Archives")], id));
        Assert.Empty(ShareMove.FindById([share], Guid.NewGuid(), depth: 3));
        Assert.Empty(ShareMove.FindById([Path.Combine(share, "absent")], id));
    }

    [Fact]
    public void TwoCopiesAreBothReported()
    {
        var share = TestData.TempDir();
        var id = NewFolder(Path.Combine(share, "A", "Essai"));
        Directory.CreateDirectory(Path.Combine(share, "B"));
        CopyDirectory(Path.Combine(share, "A", "Essai"), Path.Combine(share, "B", "Essai - Copie"));
        var found = ShareMove.FindById([share, Path.Combine(share, "A")], id);
        Assert.Equal(2, found.Count);
    }

    [Fact]
    public void SearchStopsAfterItsBudget()
    {
        var share = TestData.TempDir();
        for (int i = 0; i < 20; i++) Directory.CreateDirectory(Path.Combine(share, $"vide {i:00}"));
        var id = NewFolder(Path.Combine(share, "zz Essai"));
        Assert.Empty(ShareMove.FindById([share], id, maxDirectories: 5));
        Assert.Single(ShareMove.FindById([share], id));
    }

    [Theory]
    [InlineData(@"\\srv1\partage\Algosafe\Essai", @"\\srv2\donnees\Algosafe\Essai", @"\\srv1\partage", @"\\srv2\donnees")]
    [InlineData(@"\\srv\partage\Algosafe\Essai", @"\\srv\partage\Archives\Essai", @"\\srv\partage\Algosafe", @"\\srv\partage\Archives")]
    [InlineData(@"\\10.0.0.5\partage\Essai", @"\\SRV-FICHIERS\partage\Essai", @"\\10.0.0.5", @"\\SRV-FICHIERS")]
    [InlineData(@"Z:\Algosafe\Essai", @"Y:\Algosafe\Essai", @"Z:", @"Y:")]
    public void PrefixesAreWhatChanged(string from, string to, string oldPrefix, string newPrefix)
    {
        var p = ShareMove.Prefixes(from, to);
        Assert.NotNull(p);
        Assert.Equal(oldPrefix, p.Value.OldPrefix);
        Assert.Equal(newPrefix, p.Value.NewPrefix);
    }

    [Fact]
    public void MapKeepsWhatFollowsTheOldPrefix()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(@"Y:\Algosafe\.algosafe-annuaire", ShareMove.Map(@"Z:\Algosafe\.algosafe-annuaire", ("Z:", "Y:")));
        Assert.Equal(@"\\srv2\donnees\Algosafe\liste", ShareMove.Map(@"\\SRV1\partage\Algosafe\liste", (@"\\srv1\partage", @"\\srv2\donnees")));
        Assert.Null(ShareMove.Map(@"\\srv1\autre\Algosafe", (@"\\srv1\partage", @"\\srv2\donnees")));
    }

    [Fact]
    public void SamePathHasNoPrefixes() =>
        Assert.Null(ShareMove.Prefixes(@"\\srv\partage\Essai", @"\\SRV\partage\Essai\"));

    [Fact]
    public void RelatedPathsFollowOnlyWhenTheyMoved()
    {
        var root = TestData.TempDir();
        var oldRoot = Path.Combine(root, "ancien");
        var newRoot = Path.Combine(root, "nouveau");
        Directory.CreateDirectory(Path.Combine(newRoot, ".algosafe-annuaire"));
        Directory.CreateDirectory(Path.Combine(oldRoot, "resté"));
        Directory.CreateDirectory(Path.Combine(newRoot, "resté"));
        var prefixes = ShareMove.Prefixes(Path.Combine(oldRoot, "Essai"), Path.Combine(newRoot, "Essai"))!.Value;

        Assert.Equal(Path.Combine(newRoot, ".algosafe-annuaire"), ShareMove.Moved(Path.Combine(oldRoot, ".algosafe-annuaire"), prefixes));
        Assert.Null(ShareMove.Moved(Path.Combine(oldRoot, "resté"), prefixes));          // encore à l'ancien endroit
        Assert.Null(ShareMove.Moved(Path.Combine(oldRoot, "absent"), prefixes));         // absent des deux côtés
        Assert.Null(ShareMove.Moved(Path.Combine(root, "ailleurs", "x"), prefixes));     // pas sous l'ancien emplacement
        Assert.Null(ShareMove.Moved(null, prefixes));
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyDirectory(d, Path.Combine(to, Path.GetFileName(d)));
    }
}
