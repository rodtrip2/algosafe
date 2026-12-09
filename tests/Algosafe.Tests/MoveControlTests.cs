using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

/// <summary>Qui peut renommer ou déplacer un dossier, et emplacement signé (0.39.0).</summary>
public class MoveControlTests
{
    private readonly User _claire = new("S-1-5-21-1-1-1-1001"); // propriétaire
    private readonly User _marc = new("S-1-5-21-1-1-1-1002");   // co-administrateur
    private readonly User _lea = new("S-1-5-21-1-1-1-1003");    // rédactrice
    private readonly User _paul = new("S-1-5-21-1-1-1-1004");   // rédacteur

    private (FolderJournal Journal, FolderKeyRing Ring) NewFolder()
    {
        var (record, ring) = FolderKeys.Create(_claire.Protector, _claire.Key, [TestData.Recovery.Public], "Cardiologie");
        var journal = FolderJournal.Create(Path.Combine(TestData.TempDir(), "Comptes rendus"), record);
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.CoAdmin, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _lea.Sid, Role.Writer, _lea.Key.PublicKey, _claire.Protector, _claire.Key));
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _paul.Sid, Role.Writer, _paul.Key.PublicKey, _claire.Protector, _claire.Key));
        return (journal, ring);
    }

    /// <summary>Relit le journal en entier, toutes vérifications comprises.</summary>
    private static FolderJournal Reload(FolderJournal journal) => FolderJournal.Load(journal.Folder);

    [Fact]
    public void FolderWithoutRuleKeepsItsFormatAndAdminsRename()
    {
        var (journal, _) = NewFolder();
        Assert.Null(journal.Current.Location);
        Assert.Equal(FolderKeys.MoveByAdmins, FolderKeys.MoveControlOf(journal.Current));
        Assert.True(FolderKeys.CanMove(journal.Current, _marc.Sid));
        Assert.False(FolderKeys.CanMove(journal.Current, _lea.Sid));
        journal.Append(FolderKeys.Rename(journal.Current, "Réunions", _marc.Protector, _marc.Key));
        Assert.Equal(FolderKeys.NamedFormat, journal.Current.Format);
        Assert.Throws<UnauthorizedAccessException>(() => FolderKeys.Rename(journal.Current, "Autre", _lea.Protector, _lea.Key));
    }

    [Fact]
    public void DesignatedMemberRenamesAndMovesButNothingElse()
    {
        var (journal, ring) = NewFolder();
        journal.Append(FolderKeys.SetMoveControl(journal.Current, FolderKeys.MoveByDesignated, [_lea.Sid], "partage/Algosafe", _claire.Protector, _claire.Key));
        Assert.Equal(FolderKeys.ControlledFormat, journal.Current.Format);
        Assert.Equal("partage/Algosafe", journal.Current.Location);
        Assert.True(FolderKeys.CanMove(journal.Current, _lea.Sid));
        Assert.False(FolderKeys.CanMove(journal.Current, _paul.Sid));

        journal.Append(FolderKeys.Rename(journal.Current, "Réunions", _lea.Protector, _lea.Key));
        journal.Append(FolderKeys.Move(journal.Current, "partage/Archives/2026", _lea.Protector, _lea.Key));
        Assert.Throws<UnauthorizedAccessException>(() => FolderKeys.Move(journal.Current, "partage", _paul.Protector, _paul.Key));
        // Léa n'est pas administratrice : elle ne change pas la liste d'accès.
        Assert.Throws<UnauthorizedAccessException>(() => FolderKeys.AddMember(journal.Current, ring, "S-1-5-21-1-1-1-1009", Role.Reader, _paul.Key.PublicKey, _lea.Protector, _lea.Key));
        var reloaded = Reload(journal);
        Assert.Equal("Réunions", reloaded.Current.Name);
        Assert.Equal("partage/Archives/2026", reloaded.Current.Location);
    }

    [Fact]
    public void DesignatedMemberCannotSlipOtherChangesIntoAPlaceEntry()
    {
        var (journal, _) = NewFolder();
        journal.Append(FolderKeys.SetMoveControl(journal.Current, FolderKeys.MoveByDesignated, [_lea.Sid], "partage", _claire.Protector, _claire.Key));
        var honest = FolderKeys.Rename(journal.Current, "Réunions", _lea.Protector, _lea.Key);
        // Même entrée, mais Léa se fait co-administratrice au passage : refusée.
        var members = honest.Members.Select(m => m.Sid == _lea.Sid ? m with { Role = Role.CoAdmin } : m).ToList();
        var forged = honest with { Members = members, Signature = null };
        forged = forged with { Signature = _lea.Key.Sign(forged.SignedBytes()) };
        Assert.Throws<InvalidDataException>(() => FolderKeys.VerifySuccessor(journal.Current, forged));
        // Ni changer la règle elle-même.
        var rule = honest with { MoveControl = FolderKeys.MoveByAdmins, Movers = null, Signature = null };
        rule = rule with { Format = FolderKeys.FormatFor(rule) };
        rule = rule with { Signature = _lea.Key.Sign(rule.SignedBytes()) };
        Assert.Throws<InvalidDataException>(() => FolderKeys.VerifySuccessor(journal.Current, rule));
        FolderKeys.VerifySuccessor(journal.Current, honest);
    }

    [Fact]
    public void OwnerOnlyRuleStopsCoAdmins()
    {
        var (journal, _) = NewFolder();
        journal.Append(FolderKeys.SetMoveControl(journal.Current, FolderKeys.MoveByOwner, null, "partage/Algosafe", _claire.Protector, _claire.Key));
        Assert.Throws<UnauthorizedAccessException>(() => FolderKeys.Rename(journal.Current, "Réunions", _marc.Protector, _marc.Key));
        // Une entrée de Marc qui renomme quand même est refusée à la vérification.
        var forged = journal.Current with
        {
            Name = "Réunions", Sequence = journal.Current.Sequence + 1, PreviousHash = journal.Current.Hash(), AuthorSid = _marc.Sid, Signature = null,
        };
        forged = forged with { Signature = _marc.Key.Sign(forged.SignedBytes()) };
        Assert.Throws<InvalidDataException>(() => FolderKeys.VerifySuccessor(journal.Current, forged));
        journal.Append(FolderKeys.Move(journal.Current, "partage/Archives", _claire.Protector, _claire.Key));
        Assert.Equal("partage/Archives", Reload(journal).Current.Location);
    }

    [Fact]
    public void OnlyTheOwnerChoosesTheRule()
    {
        var (journal, _) = NewFolder();
        Assert.Throws<UnauthorizedAccessException>(() => FolderKeys.SetMoveControl(journal.Current, FolderKeys.MoveByAdmins, null, "partage", _marc.Protector, _marc.Key));
        Assert.Throws<ArgumentException>(() => FolderKeys.SetMoveControl(journal.Current, FolderKeys.MoveByDesignated, ["S-1-5-21-9"], "partage", _claire.Protector, _claire.Key));
        Assert.Throws<ArgumentException>(() => FolderKeys.SetMoveControl(journal.Current, "tout le monde", null, "partage", _claire.Protector, _claire.Key));
    }

    [Fact]
    public void RemovedDesignatedMemberLeavesTheListWhenACoAdminRemovesThem()
    {
        var (journal, ring) = NewFolder();
        journal.Append(FolderKeys.SetMoveControl(journal.Current, FolderKeys.MoveByDesignated, [_lea.Sid, _paul.Sid], "partage", _claire.Protector, _claire.Key));
        var (removed, newRing) = FolderKeys.RemoveMembers(journal.Current, ring, [_lea.Sid], _marc.Protector, _marc.Key)!.Value;
        newRing.Dispose();
        journal.Append(removed);
        Assert.Equal(new[] { _paul.Sid }, Reload(journal).Current.Movers!);
        Assert.Equal(FolderKeys.MoveByDesignated, journal.Current.MoveControl);
    }

    [Fact]
    public void LocationIsKeptOnceSetAndMustBeValid()
    {
        var (journal, _) = NewFolder();
        journal.Append(FolderKeys.SetMoveControl(journal.Current, FolderKeys.MoveByAdmins, null, "partage/Algosafe", _claire.Protector, _claire.Key));
        Assert.Throws<ArgumentException>(() => FolderKeys.Move(journal.Current, "partage/../secret", _claire.Protector, _claire.Key));
        Assert.Throws<ArgumentException>(() => FolderKeys.Move(journal.Current, @"partage\Algosafe", _claire.Protector, _claire.Key));
        Assert.Throws<InvalidOperationException>(() => FolderKeys.Move(journal.Current, "partage/Algosafe", _claire.Protector, _claire.Key));
        var removed = journal.Current with { Location = null, Sequence = journal.Current.Sequence + 1, PreviousHash = journal.Current.Hash(), Signature = null };
        removed = removed with { Format = FolderKeys.FormatFor(removed) };
        removed = removed with { Signature = _claire.Key.Sign(removed.SignedBytes()) };
        Assert.Throws<InvalidDataException>(() => FolderKeys.VerifySuccessor(journal.Current, removed));
        Assert.True(FolderKeys.IsValidLocation(""));
        Assert.False(FolderKeys.IsValidLocation("/partage"));
    }

    [Theory]
    [InlineData(@"\\srv\partage\Algosafe\Essai", "partage/Algosafe")]
    [InlineData(@"\\10.0.0.5\partage\Essai", "partage")]
    [InlineData(@"\\srv\partage", null)]
    public void UncLocationLeavesOutServerAndFolder(string path, string? expected) =>
        Assert.Equal(expected, FolderLocation.KeyOf(path, []));

    [Fact]
    public void LocationUnderAStorageRoot()
    {
        var root = Path.Combine(TestData.TempDir(), "kDrive");
        Assert.Equal("Projets", FolderLocation.KeyOf(Path.Combine(root, "Projets", "Essai"), [root]));
        Assert.Equal("", FolderLocation.KeyOf(Path.Combine(root, "Essai"), [root]));
        Assert.Null(FolderLocation.KeyOf(Path.Combine(TestData.TempDir(), "ailleurs", "Essai"), [root]));
        Assert.Equal(Path.Combine(root, "Archives", "Essai"), FolderLocation.PathFor(Path.Combine(root, "Projets", "Essai"), "Archives", [root]));
    }

    [Fact]
    public void UncPathForSignedLocation() =>
        Assert.Equal(@"\\SRV2\partage\Algosafe\Essai", FolderLocation.PathFor(@"\\SRV2\partage\Archives\Essai", "partage/Algosafe", []));

    [Fact]
    public void FleetRuleTakesTheStrictest()
    {
        var owner = new FleetSettings { FolderMoveControl = FolderKeys.MoveByOwner };
        var admins = new FleetSettings { FolderMoveControl = FolderKeys.MoveByAdmins };
        Assert.Equal(FolderKeys.MoveByOwner, FleetSettings.Strictest(admins, owner).FolderMoveControl);
        Assert.Equal(FolderKeys.MoveByOwner, FleetSettings.Strictest(owner, FleetSettings.None).FolderMoveControl);
        Assert.Equal(FolderKeys.MoveByAdmins, FleetSettings.None.With(admins).FolderMoveControl);
        Assert.DoesNotContain("folderMoveControl", System.Text.Json.JsonSerializer.Serialize(FleetSettings.None), StringComparison.OrdinalIgnoreCase);
    }
}
