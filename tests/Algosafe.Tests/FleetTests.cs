using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;

namespace Algosafe.Tests;

public class FleetTests
{
    private static (FleetDirectory Fleet, PinStore Pins) NewFleet(User installer)
    {
        var pins = new PinStore(TestData.TempDir());
        var fleet = FleetDirectory.Create(Path.Combine(TestData.TempDir(), FleetDirectory.DefaultName),
            FleetRules.Create(installer.Key, installer.Sid, "Installateur"), pins);
        return (fleet, pins);
    }

    [Fact]
    public void InstallerSetsFleetSettingsAndExceptions()
    {
        using var inst = new User("S-1-5-21-7-7-7-700");
        var (fleet, pins) = NewFleet(inst);
        fleet.Append(FleetRules.SetSettings(fleet.Current, new FleetSettings(OffDomain: false, MaxOfflineDays: 14, AutoUpdate: true), inst.Key, inst.Sid));
        fleet.Append(FleetRules.SetException(fleet.Current, "Équipe de nuit", ["S-1-5-21-7-7-7-801", "K-0123"],
            new FleetSettings(MaxOfflineDays: 30, Paranoid: true), inst.Key, inst.Sid));

        var reloaded = FleetDirectory.LoadPinned(fleet.Path, pins)!;
        Assert.Equal(3, reloaded.Current.Sequence);
        Assert.Equal(new FleetSettings(OffDomain: false, MaxOfflineDays: 14, AutoUpdate: true), reloaded.Current.For("S-1-5-21-7-7-7-999"));
        Assert.Equal(new FleetSettings(OffDomain: false, MaxOfflineDays: 30, Paranoid: true, AutoUpdate: true), reloaded.Current.For("K-0123"));

        // Retirer l'exception.
        fleet.Append(FleetRules.SetException(fleet.Current, "équipe de nuit", [], FleetSettings.None, inst.Key, inst.Sid));
        Assert.Empty(FleetDirectory.LoadPinned(fleet.Path, pins)!.Current.Exceptions);
    }

    [Fact]
    public void RequiredLicenceIsSignedAndAbsentFromOldBytes()
    {
        using var inst = new User("S-1-5-21-7-7-7-720");
        using var other = new User("S-1-5-21-7-7-7-721");
        var (fleet, pins) = NewFleet(inst);
        Assert.DoesNotContain("requiredLicence", System.Text.Encoding.UTF8.GetString(fleet.Current.ToJson()));
        fleet.Append(FleetRules.SetRequiredLicence(fleet.Current, "  Établissement d'essai ", inst.Key, inst.Sid));
        Assert.Equal("Établissement d'essai", FleetDirectory.LoadPinned(fleet.Path, pins)!.Current.RequiredLicence);
        // Seul un installateur peut l'exiger ou la retirer.
        Assert.Throws<UnauthorizedAccessException>(() => FleetRules.SetRequiredLicence(fleet.Current, null, other.Key, other.Sid));
        fleet.Append(FleetRules.SetRequiredLicence(fleet.Current, null, inst.Key, inst.Sid));
        var after = FleetDirectory.LoadPinned(fleet.Path, pins)!.Current;
        Assert.Null(after.RequiredLicence);
        Assert.DoesNotContain("requiredLicence", System.Text.Encoding.UTF8.GetString(after.ToJson()));
    }

    [Fact]
    public void IndividualSettingsComeAfterGroupsAndLeaveOldBytesUntouched()
    {
        using var inst = new User("S-1-5-21-7-7-7-710");
        var (fleet, pins) = NewFleet(inst);
        fleet.Append(FleetRules.SetSettings(fleet.Current, new FleetSettings(MaxOfflineDays: 14), inst.Key, inst.Sid));
        // Sans réglage individuel, le champ n'apparaît pas dans le JSON signé (agents antérieurs : mêmes octets).
        Assert.DoesNotContain("people", System.Text.Encoding.UTF8.GetString(fleet.Current.ToJson()), StringComparison.OrdinalIgnoreCase);

        fleet.Append(FleetRules.SetException(fleet.Current, "Nuit", ["S-1-5-21-7-7-7-811"], new FleetSettings(MaxOfflineDays: 30, Paranoid: true), inst.Key, inst.Sid));
        fleet.Append(FleetRules.SetPerson(fleet.Current, "S-1-5-21-7-7-7-811", "Alice", new FleetSettings(MaxOfflineDays: 7) { AutoStart = true }, inst.Key, inst.Sid));

        var r = FleetDirectory.LoadPinned(fleet.Path, pins)!.Current;
        Assert.Equal(new FleetSettings(MaxOfflineDays: 7, Paranoid: true) { AutoStart = true }, r.For("S-1-5-21-7-7-7-811"));
        Assert.Equal(new FleetSettings(MaxOfflineDays: 14), r.For("S-1-5-21-7-7-7-812"));

        // Réglages vides : la personne est retirée, et le champ disparaît du JSON.
        fleet.Append(FleetRules.SetPerson(fleet.Current, "S-1-5-21-7-7-7-811", "Alice", FleetSettings.None, inst.Key, inst.Sid));
        var after = FleetDirectory.LoadPinned(fleet.Path, pins)!.Current;
        Assert.Null(after.People);
        Assert.Equal(new FleetSettings(MaxOfflineDays: 30, Paranoid: true), after.For("S-1-5-21-7-7-7-811"));

        Assert.Throws<InvalidDataException>(() => FleetRules.SetPerson(fleet.Current, "S-1-5-21-7-7-7-811", "Alice", new FleetSettings(MaxOfflineDays: 9), inst.Key, inst.Sid));
    }

    [Fact]
    public void OnlyInstallersCanSignAndTheChainCannotBeRewritten()
    {
        using var inst = new User("S-1-5-21-7-7-7-701");
        using var intruder = new User("S-1-5-21-7-7-7-702");
        var (fleet, pins) = NewFleet(inst);

        Assert.Throws<UnauthorizedAccessException>(() => FleetRules.SetSettings(fleet.Current, new FleetSettings(AutoUpdate: false), intruder.Key, intruder.Sid));
        // Un intrus qui se fait passer pour l'installateur (même SID, autre clé) est refusé lui aussi.
        Assert.Throws<UnauthorizedAccessException>(() => FleetRules.SetSettings(fleet.Current, FleetSettings.None, intruder.Key, inst.Sid));

        // Version écrite à la main sur le partage, signée par l'intrus avec ses propres installateurs.
        var forged = fleet.Current with
        {
            Sequence = 2, PreviousHash = fleet.Current.Hash(), Installers = [new FleetInstaller(intruder.Sid, "Intrus", intruder.Key.PublicKey)],
            SignerSid = intruder.Sid, Signature = [],
        };
        forged = forged with { Signature = intruder.Key.Sign(forged.SignedBytes()) };
        File.WriteAllBytes(Path.Combine(fleet.Path, "000002.json"), forged.ToJson());
        Assert.Throws<InvalidDataException>(() => FleetDirectory.LoadPinned(fleet.Path, pins));
    }

    [Fact]
    public void InstallersCanBeAddedWithTheSpokenFingerprintThenSign()
    {
        using var inst = new User("S-1-5-21-7-7-7-703");
        using var second = new User("S-1-5-21-7-7-7-704");
        var (fleet, pins) = NewFleet(inst);
        var store = new IdentityStore(TestData.TempDir());
        var record = store.Create(second.Protector);
        using var secondKey = store.OpenOwn(second.Protector);
        var spoken = Convert.ToHexString(SigningPublicKey.FingerprintOf(record.PublicKey))[..32];

        Assert.Throws<InvalidDataException>(() => FleetRules.InstallerFromStore(store, second.Sid, "Second", "00000000"));
        // 16 caractères suffisent pour un membre, pas pour un installateur (revue du 12/12, F3).
        Assert.Throws<InvalidDataException>(() => FleetRules.InstallerFromStore(store, second.Sid, "Second", spoken[..16]));
        fleet.Append(FleetRules.AddInstaller(fleet.Current, FleetRules.InstallerFromStore(store, second.Sid, "Second", spoken), inst.Key, inst.Sid));
        fleet.Append(FleetRules.SetSettings(fleet.Current, new FleetSettings(OfflineAllowed: false), secondKey, second.Sid));
        fleet.Append(FleetRules.RemoveInstaller(fleet.Current, inst.Sid, secondKey, second.Sid));

        var reloaded = FleetDirectory.LoadPinned(fleet.Path, pins)!;
        Assert.Equal([second.Sid], reloaded.Current.Installers.Select(i => i.Sid));
        // Le dernier installateur ne peut pas être retiré.
        Assert.Throws<InvalidOperationException>(() => FleetRules.RemoveInstaller(reloaded.Current, second.Sid, secondKey, second.Sid));
        // Message clair même avec une autre clé : « dernier installateur » passe avant la vérification de la clé (0.36.5).
        var ex = Assert.Throws<InvalidOperationException>(() => FleetRules.RemoveInstaller(reloaded.Current, second.Sid, inst.Key, second.Sid));
        Assert.Contains("dernier installateur", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InstallerKeyIsFoundInTheCopyKeptByThePcAfterTheRecordWasRecreated()
    {
        var dir = TestData.TempDir();
        using var me = new User("S-1-5-21-7-7-7-707");
        var pins = new PinStore(Path.Combine(dir, "epingles"));
        var first = new IdentityStore(Path.Combine(dir, "annuaire-1")) { OwnGuard = new OwnIdentityGuard(pins) };
        var original = first.Create(me.Protector);
        // Nouvel annuaire (ou fiche supprimée) : une autre clé est créée là-bas.
        var second = new IdentityStore(Path.Combine(dir, "annuaire-2")) { OwnGuard = new OwnIdentityGuard(pins) };
        Directory.CreateDirectory(second.Directory);
        var other = new IdentityStore(second.Directory) { OwnGuard = null }.Create(me.Protector);
        Assert.NotEqual(original.PublicKey, other.PublicKey);

        using var key = second.OpenSavedCopy(me.Protector, original.PublicKey);
        Assert.NotNull(key);
        Assert.Equal(original.PublicKey, key!.PublicKey);
        Assert.Null(second.OpenSavedCopy(me.Protector, other.PublicKey)); // jamais mémorisée par ce poste
        using var stranger = new User("S-1-5-21-7-7-7-708");
        Assert.Null(second.OpenSavedCopy(stranger.Protector, original.PublicKey)); // copie d'un autre compte
    }

    [Fact]
    public void FleetIsIgnoredUntilPinnedExplicitly()
    {
        using var inst = new User("S-1-5-21-7-7-7-705");
        using var intruder = new User("S-1-5-21-7-7-7-706");
        var (fleet, _) = NewFleet(inst);
        var fake = NewFleet(intruder).Fleet;
        var pins = new PinStore(TestData.TempDir()); // un autre poste

        Assert.Null(FleetDirectory.LoadPinned(fleet.Path, pins)); // jamais d'épinglage à la première ouverture
        Assert.Throws<ArgumentException>(() => FleetDirectory.PinExplicit(fleet.Path, pins, "ABCD"));
        Assert.Throws<InvalidDataException>(() => FleetDirectory.PinExplicit(fake.Path, pins, fleet.Fingerprint));
        FleetDirectory.PinExplicit(fleet.Path, pins, fleet.Fingerprint[..16].ToLowerInvariant());
        Assert.NotNull(FleetDirectory.LoadPinned(fleet.Path, pins));
    }

    [Fact]
    public void InvalidOfflineDurationIsRefused()
    {
        using var inst = new User("S-1-5-21-7-7-7-707");
        var (fleet, _) = NewFleet(inst);
        Assert.Throws<InvalidDataException>(() => FleetRules.SetSettings(fleet.Current, new FleetSettings(MaxOfflineDays: 3), inst.Key, inst.Sid));
    }

    [Fact]
    public void CacheRoundTripsAndDescribes()
    {
        var path = Path.Combine(TestData.TempDir(), "parc.json");
        Assert.Equal(FleetSettings.None, FleetCache.Read(path));
        var s = new FleetSettings(OffDomain: false, Paranoid: true);
        FleetCache.Write(s, path);
        Assert.Equal(s, FleetCache.Read(path));
        Assert.Equal("sans domaine interdit, mode parano imposé", s.Describe());
        Assert.Equal("aucun réglage imposé", FleetSettings.None.Describe());
        Assert.Equal("no-domain forbidden, paranoid mode enforced", s.DescribeIn(english: true));
    }

    [Fact]
    public void AutoStartIsSignedAndAbsentFromTheJsonWhenFree()
    {
        using var inst = new User("S-1-5-21-7-7-7-700");
        var (fleet, pins) = NewFleet(inst);
        // Libre : le JSON signé reste celui des versions antérieures (aucun champ autoStart).
        Assert.DoesNotContain("autoStart", System.Text.Encoding.UTF8.GetString(fleet.Current.ToJson()));

        fleet.Append(FleetRules.SetSettings(fleet.Current, new FleetSettings(AutoUpdate: true) { AutoStart = false }, inst.Key, inst.Sid));
        fleet.Append(FleetRules.SetException(fleet.Current, "Accueil", ["K-0123"], new FleetSettings { AutoStart = true }, inst.Key, inst.Sid));
        var reloaded = FleetDirectory.LoadPinned(fleet.Path, pins)!;
        Assert.Contains("\"autoStart\": false", System.Text.Encoding.UTF8.GetString(reloaded.Versions[1].ToJson()));
        Assert.False(reloaded.Current.For("S-1-5-21-7-7-7-999").AutoStart);
        Assert.True(reloaded.Current.For("K-0123").AutoStart);
        Assert.True(reloaded.Current.For("K-0123").AutoUpdate);
        Assert.Equal("mises à jour automatiques oui, démarrage automatique non", reloaded.Current.Settings.DescribeIn(false));
        Assert.Equal("automatic updates on, automatic start off", reloaded.Current.Settings.DescribeIn(true));

        var path = Path.Combine(TestData.TempDir(), "parc.json");
        FleetCache.Write(reloaded.Current.For("K-0123"), path);
        Assert.Equal(reloaded.Current.For("K-0123"), FleetCache.Read(path));
    }

    [Fact]
    public void FolderIconIsSignedAndAbsentWhenFree()
    {
        using var inst = new User("S-1-5-21-7-7-7-702");
        var (fleet, pins) = NewFleet(inst);
        Assert.DoesNotContain("folderIcon", System.Text.Encoding.UTF8.GetString(fleet.Current.ToJson()));
        fleet.Append(FleetRules.SetSettings(fleet.Current, new FleetSettings { FolderIcon = "b" }, inst.Key, inst.Sid));
        fleet.Append(FleetRules.SetException(fleet.Current, "Direction", ["K-0789"], new FleetSettings { FolderIcon = "d" }, inst.Key, inst.Sid));
        var reloaded = FleetDirectory.LoadPinned(fleet.Path, pins)!;
        Assert.Equal("b", reloaded.Current.For("S-1-5-21-7-7-7-999").FolderIcon);
        Assert.Equal("d", reloaded.Current.For("K-0789").FolderIcon);
        Assert.Equal("icône des dossiers B", reloaded.Current.Settings.DescribeIn(false));
        var path = Path.Combine(TestData.TempDir(), "parc.json");
        FleetCache.Write(reloaded.Current.For("K-0789"), path);
        Assert.Equal("d", FleetCache.Read(path).FolderIcon);
    }

    [Fact]
    public void SharedAccountsAndPersonalFoldersAreSignedAndAbsentWhenFree()
    {
        using var inst = new User("S-1-5-21-7-7-7-701");
        var (fleet, pins) = NewFleet(inst);
        var genesis = System.Text.Encoding.UTF8.GetString(fleet.Current.ToJson());
        Assert.DoesNotContain("personalFolders", genesis);
        Assert.DoesNotContain("sharedAccount", genesis);
        Assert.True(fleet.Current.For("S-1-5-21-7-7-7-999").PersonalFolderAllowed);

        fleet.Append(FleetRules.SetSettings(fleet.Current, new FleetSettings { PersonalFolders = true }, inst.Key, inst.Sid));
        fleet.Append(FleetRules.SetException(fleet.Current, "Postes de soins", ["S-1-5-21-7-7-7-1001", "K-0456"], new FleetSettings { SharedAccount = true }, inst.Key, inst.Sid));
        var reloaded = FleetDirectory.LoadPinned(fleet.Path, pins)!;
        Assert.Equal(["S-1-5-21-7-7-7-1001", "K-0456"], reloaded.Current.SharedAccounts().ToArray());
        Assert.True(reloaded.Current.For("S-1-5-21-7-7-7-999").PersonalFolderAllowed);
        var shared = reloaded.Current.For("K-0456");
        Assert.True(shared.SharedAccount);
        Assert.True(shared.PersonalFolders); // hérité du parc, mais le compte partagé l'emporte
        Assert.False(shared.PersonalFolderAllowed);
        Assert.Equal("dossier personnel autorisé, compte partagé", shared.DescribeIn(false));
        Assert.Equal("personal folder allowed, shared account", shared.DescribeIn(true));
        Assert.False(new FleetSettings { PersonalFolders = false }.PersonalFolderAllowed);

        var path = Path.Combine(TestData.TempDir(), "parc.json");
        FleetCache.Write(shared, path);
        Assert.Equal(shared, FleetCache.Read(path));
    }

    /// <summary>
    /// Réglages du parc écrits par un agent 0.4.1 sous Windows (fichiers figés) : une version plus récente doit les relire avec la même
    /// signature et la même empreinte. Toute propriété publique ajoutée à FleetSettings ou FleetRecord change le JSON
    /// resérialisé, donc les octets signés : elle doit être ignorée quand elle est nulle, ou [JsonIgnore] si elle est calculée.
    /// </summary>
    [Fact]
    public void FleetSettingsWrittenByOlderAgentsStillVerify()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "parc-0.4.1");
        var fleet = FleetDirectory.Load(dir);
        Assert.Equal("9D80BD83CDFB85247F5B086095F4B690C8C1646C63A20D15443D91CD87507D64", fleet.Fingerprint);
        Assert.Equal(2, fleet.Current.Sequence);
        Assert.False(fleet.Current.Settings.AutoStart);
        Assert.True(fleet.Current.Settings.AutoUpdate);
        Assert.True(fleet.Current.Settings.PersonalFolderAllowed);
    }

    /// <summary>Parc neuf (0.46.0) : protection post-quantique activée d'emblée, et l'installateur peut toujours la couper.</summary>
    [Fact]
    public void NewFleetTurnsPostQuantumOnAndInstallerCanTurnItOff()
    {
        using var inst = new User("S-1-5-21-7-7-7-710");
        var (fleet, pins) = NewFleet(inst);
        Assert.True(fleet.Current.Settings.PostQuantum);
        Assert.True(fleet.Current.For("S-1-5-21-7-7-7-999").PostQuantum);
        Assert.False(FleetRules.PostQuantumUndecided(fleet.Current));
        Assert.Contains("protection post-quantique oui", fleet.Current.Change);

        fleet.Append(FleetRules.SetSettings(fleet.Current, fleet.Current.Settings with { PostQuantum = false }, inst.Key, inst.Sid));
        var reloaded = FleetDirectory.LoadPinned(fleet.Path, pins)!;
        Assert.False(reloaded.Current.Settings.PostQuantum);
        Assert.False(FleetRules.PostQuantumUndecided(reloaded.Current)); // « Non » choisi : plus d'invitation
    }

    /// <summary>
    /// Parc d'avant 0.46.0 (réglages figés d'un agent 0.4.1) : rien décidé pour le post-quantique, donc invitation ; l'activation
    /// rapide garde les autres réglages et la chaîne reste vérifiable.
    /// </summary>
    [Fact]
    public void OlderFleetIsInvitedAndQuickActivationKeepsOtherSettings()
    {
        var old = FleetDirectory.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "parc-0.4.1"));
        Assert.True(FleetRules.PostQuantumUndecided(old.Current));

        using var inst = new User("S-1-5-21-7-7-7-711");
        var (fleet, pins) = NewFleet(inst);
        fleet.Append(FleetRules.SetSettings(fleet.Current, new FleetSettings(AutoUpdate: true) { AutoStart = false }, inst.Key, inst.Sid));
        Assert.True(FleetRules.PostQuantumUndecided(fleet.Current));
        fleet.Append(FleetRules.EnablePostQuantum(fleet.Current, inst.Key, inst.Sid));
        var reloaded = FleetDirectory.LoadPinned(fleet.Path, pins)!;
        Assert.Equal(new FleetSettings(AutoUpdate: true) { AutoStart = false, PostQuantum = true }, reloaded.Current.Settings);
        Assert.False(FleetRules.PostQuantumUndecided(reloaded.Current));

        using var other = new User("S-1-5-21-7-7-7-712");
        Assert.Throws<UnauthorizedAccessException>(() => FleetRules.EnablePostQuantum(reloaded.Current, other.Key, other.Sid));
    }

    /// <summary>Poste sans parc (0.47.0) : post-quantique activé par défaut, coupé au choix de la personne, et un responsable garde le dernier mot.</summary>
    [Fact]
    public void WithoutFleetPostQuantumIsOnUnlessTurnedOff()
    {
        Assert.True(FleetRules.WithoutFleet(FleetSettings.None, postQuantumOff: false).PostQuantum);
        Assert.False(FleetRules.WithoutFleet(FleetSettings.None, postQuantumOff: true).PostQuantum);
        var fromManager = new FleetSettings(Paranoid: true) { PostQuantum = false };
        Assert.Equal(fromManager, FleetRules.WithoutFleet(fromManager, postQuantumOff: false));
        Assert.True(FleetRules.WithoutFleet(new FleetSettings(Paranoid: true), postQuantumOff: false).Paranoid);
    }
}
