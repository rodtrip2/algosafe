using Algosafe.Core.Files;
using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;

namespace Algosafe.Tests;

/// <summary>0.54.0 : déplacement de l'annuaire et du parc, renvoi signé suivi par les postes.</summary>
public sealed class FleetMoveTests : IDisposable
{
    private readonly User _installer = new("S-1-5-21-6-6-6-800");
    private readonly string _root = TestData.TempDir(), _old, _new;
    private readonly PinStore _post = new(TestData.TempDir());
    private readonly FleetDirectory _fleet;

    public FleetMoveTests()
    {
        _old = Directory.CreateDirectory(Path.Combine(_root, "Service")).FullName;
        _new = Directory.CreateDirectory(Path.Combine(_root, "Commun")).FullName;
        _fleet = FleetDirectory.Create(Path.Combine(_old, FleetDirectory.DefaultName), FleetRules.Create(_installer.Key, _installer.Sid, "Installateur"), new PinStore(TestData.TempDir()));
        _fleet.Append(FleetRules.SetSettings(_fleet.Current, new FleetSettings(AutoUpdate: false), _installer.Key, _installer.Sid));
        var certificates = Directory.CreateDirectory(Path.Combine(Annuaire(_old), CertificateStore.FolderName)).FullName;
        File.WriteAllText(Path.Combine(Annuaire(_old), "S-1-5-21-6-6-6-801.reglages"), "reglages");
        File.WriteAllText(Path.Combine(certificates, "a.b.json"), "certificat");
        Directory.CreateDirectory(FleetMove.UpdatesIn(_old));
        File.WriteAllText(Path.Combine(FleetMove.UpdatesIn(_old), "manifeste.json"), "version");
        File.WriteAllText(Path.Combine(_old, "licence.algosafe-licence"), "licence");
        File.WriteAllText(Path.Combine(_old, "autre.txt"), "pas à Algosafe");
        FleetDirectory.PinExplicit(_fleet.Path, _post, _fleet.Fingerprint);
    }

    public void Dispose() => _installer.Dispose();

    private static string Annuaire(string parent) => Path.Combine(parent, TechnicalFolders.Directory);
    private FleetDirectory Move() => FleetMove.Run(_fleet, _new, _installer.Key, _installer.Sid);
    private FleetDirectory Followed(List<string>? log = null) => FleetDirectory.LoadPinned(_fleet.Path, _post)!.FollowMerges(_post, log is null ? null : log.Add);

    [Fact]
    public void EverythingIsCopiedAndPinnedPostsFollow()
    {
        var moved = Move();
        Assert.Equal(_fleet.Fingerprint, moved.Fingerprint);
        Assert.Equal("reglages", File.ReadAllText(Path.Combine(Annuaire(_new), "S-1-5-21-6-6-6-801.reglages")));
        Assert.Equal("certificat", File.ReadAllText(Path.Combine(Annuaire(_new), CertificateStore.FolderName, "a.b.json")));
        Assert.True(File.Exists(Path.Combine(_new, "licence.algosafe-licence")));
        Assert.False(File.Exists(Path.Combine(_new, "autre.txt")));
        Assert.False(FleetMove.HasNotice(_new));
        Assert.True(File.Exists(Path.Combine(Annuaire(_old), "S-1-5-21-6-6-6-801.reglages"))); // rien n'est supprimé

        Assert.Equal(moved.Path, Followed().Path);
        Assert.Equal(Annuaire(_new), FleetMove.Resolve(Annuaire(_old), _post));
        Assert.Equal(FleetMove.UpdatesIn(_new), FleetMove.Resolve(FleetMove.UpdatesIn(_old), _post));
        Assert.Null(FleetMove.Resolve(Annuaire(_new), _post));
        Assert.Null(FleetMove.Resolve(Path.Combine(_old, "Donnees"), _post));
        Assert.Null(FleetMove.Resolve(Annuaire(_old), new PinStore(TestData.TempDir()))); // poste qui ne suit pas ce parc

        // Une version plus ancienne d'Algosafe lit toujours l'ancien dossier ; plus rien ne s'y ajoute.
        Assert.Equal(2, FleetDirectory.Load(_fleet.Path).Versions.Count);
        Assert.Throws<InvalidOperationException>(() => _fleet.Append(FleetRules.SetSettings(_fleet.Current, FleetSettings.None, _installer.Key, _installer.Sid)));
        moved.Append(FleetRules.SetSettings(moved.Current, new FleetSettings(Paranoid: true), _installer.Key, _installer.Sid));
        Assert.True(Followed().Current.Settings.Paranoid);
    }

    [Fact]
    public void ASecondMoveIsFollowedFromTheFirstPlace()
    {
        var third = Directory.CreateDirectory(Path.Combine(_root, "Ailleurs")).FullName;
        FleetMove.Run(Move(), third, _installer.Key, _installer.Sid);
        Assert.Equal(Annuaire(third), FleetMove.Resolve(Annuaire(_old), _post));
    }

    [Fact]
    public void AForgedOrAlteredPointerIsIgnored()
    {
        using var intruder = new User("S-1-5-21-6-6-6-802");
        Assert.Throws<UnauthorizedAccessException>(() => FleetMove.Run(_fleet, _new, intruder.Key, intruder.Sid));
        Assert.Throws<UnauthorizedAccessException>(() => FleetMove.Run(_fleet, _new, intruder.Key, _installer.Sid));
        Move();
        var file = Path.Combine(_fleet.Path, FleetMove.NoticeName);
        File.WriteAllText(file, File.ReadAllText(file).Replace("Commun", "Pirate"));
        var log = new List<string>();
        Assert.Equal(_fleet.Path, Followed(log).Path);
        Assert.Contains(log, l => l.Contains("non signé"));
        File.WriteAllText(file, "null");
        Assert.Equal(_fleet.Path, Followed().Path);
        Assert.Null(FleetMove.Resolve(Annuaire(_old), _post));
    }

    [Fact]
    public void MissingDifferentOrShortenedTargetKeepsTheOldPlace()
    {
        var moved = Move();
        File.Delete(Path.Combine(moved.Path, "000002.json"));
        Assert.Equal(_fleet.Path, Followed().Path);
        Directory.Delete(moved.Path, recursive: true);
        Assert.Equal(_fleet.Path, Followed().Path);
        using var other = new User("S-1-5-21-6-6-6-803");
        FleetDirectory.Create(moved.Path, FleetRules.Create(other.Key, other.Sid, "Autre"), new PinStore(TestData.TempDir()));
        Assert.Equal(_fleet.Path, Followed().Path);
        Assert.Null(FleetMove.Resolve(Annuaire(_old), _post));
    }

    [Fact]
    public void AFailedCopyLeavesNothingBehind()
    {
        Assert.Throws<IOException>(() => FleetMove.Run(_fleet, _new, _installer.Key, _installer.Sid, copied: (_, _) => throw new IOException("disque plein")));
        Assert.Empty(Directory.EnumerateFiles(_new, "*", SearchOption.AllDirectories));
        Assert.False(FleetMove.HasNotice(_old));
        Assert.Equal(_fleet.Path, Followed().Path);
        Move(); // un nouvel essai aboutit
    }

    [Fact]
    public void FilesAddedDuringTheCopyAreNotLost()
    {
        bool added = false;
        FleetMove.Run(_fleet, _new, _installer.Key, _installer.Sid, copied: (from, _) =>
        {
            if (added || !from.EndsWith(FleetDirectory.DefaultName + Path.DirectorySeparatorChar + "000001.json", StringComparison.Ordinal)) return;
            added = true;
            File.WriteAllText(Path.Combine(Annuaire(_old), "S-1-5-21-6-6-6-804.json"), "arrivée pendant la copie");
        });
        Assert.True(added);
        Assert.True(File.Exists(Path.Combine(Annuaire(_new), "S-1-5-21-6-6-6-804.json")));
    }

    [Fact]
    public void UnsuitableDestinationsAreRefused()
    {
        Assert.Throws<InvalidOperationException>(() => FleetMove.Check(_fleet, _old));
        Assert.Throws<InvalidOperationException>(() => FleetMove.Check(_fleet, Annuaire(_old)));
        Assert.Throws<DirectoryNotFoundException>(() => FleetMove.Check(_fleet, Path.Combine(_root, "absent")));
        Directory.CreateDirectory(Annuaire(_new));
        FleetMove.Check(_fleet, _new); // dossier vide : accepté
        File.WriteAllText(Path.Combine(Annuaire(_new), "S-1-5-21-6-6-6-805.json"), "{}");
        Assert.Throws<InvalidOperationException>(() => FleetMove.Check(_fleet, _new));
    }

    [Fact]
    public void TheOwnRecordCopiedByTheInstallerIsAcceptedThenTakenBack()
    {
        const string sid = "S-1-5-21-6-6-6-806";
        var user = new InsecureSimulationProtector(sid);
        var owners = new Dictionary<string, string>();
        string? OwnerOf(string path) => owners.GetValueOrDefault(path);
        OwnIdentityGuard Guard() => new(new PinStore(TestData.TempDir()), OwnerOf);
        var guard = Guard();
        var created = new IdentityStore(Annuaire(_old)) { OwnGuard = guard }.Create(user);
        Move();
        var copy = Path.Combine(Annuaire(_new), sid + ".json");
        owners[copy] = _installer.Sid;

        // Poste qui connaît déjà la clé : accepté. Poste neuf : refusé tant que la personne n'a pas repris sa fiche.
        var store = new IdentityStore(Annuaire(_new)) { OwnGuard = guard };
        using (var key = store.OpenOwn(user)) Assert.Equal(created.PublicKey, key.PublicKey);
        Assert.Throws<IdentityTamperedException>(() => new IdentityStore(Annuaire(_new)) { OwnGuard = Guard() }.OpenOwn(user));
        Assert.True(store.TakeBackOwn(user));
        Assert.Equal(created.PublicKey, store.Find(sid)!.PublicKey);
        owners[copy] = sid;
        Assert.False(store.TakeBackOwn(user));
        using (new IdentityStore(Annuaire(_new)) { OwnGuard = Guard() }.OpenOwn(user)) { }
    }
}
