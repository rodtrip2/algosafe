using System.Text.Json;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

// Correctifs de l'audit de sécurité du 30/11 (v0.12.0) : retour en arrière du journal, fichiers écrits avec une ancienne
// clé, rétrogradation, fiche d'identité fabriquée dans l'annuaire, empreinte trop courte.

public partial class SyncEngineTests
{
    private void RemoveMarc()
    {
        var journal = FolderJournal.Load(_dir);
        using var ring = FolderKeys.Unlock(journal.Current, _claire.Protector);
        var (record, newRing) = FolderKeys.RemoveMember(journal.Current, ring, _marc.Sid, _claire.Protector, _claire.Key);
        newRing.Dispose();
        journal.Append(record);
    }

    [Fact]
    public void DeletedJournalEntriesArePutBackFromThisPc()
    {
        var pins = new PinStore(TestData.TempDir());
        Assert.Equal(2, SecureFolder.LoadJournal(_dir, pins).Entries.Count);
        RemoveMarc();
        Assert.Equal(3, SecureFolder.LoadJournal(_dir, pins).Entries.Count);

        // Marc, qui garde l'écriture sur le partage (ou une restauration d'une sauvegarde plus ancienne), supprime
        // l'entrée de son retrait : la chaîne seule reste valide…
        var third = Path.Combine(FolderJournal.JournalDirectory(_dir), "000003.json");
        File.Delete(third);
        Assert.Equal(2, FolderJournal.Load(_dir).Entries.Count);
        // La copie chiffrée hors ligne (sur le poste, éventuellement en retard) n'est pas concernée.
        Assert.Equal(2, SecureFolder.LoadJournal(_dir, pins, trackLatest: false).Entries.Count);
        // … mais ce poste se souvient de l'entrée 3 et la remet sur le partage.
        int repaired = 0;
        var j = SecureFolder.LoadJournal(_dir, pins, repaired: n => repaired = n);
        Assert.Equal(1, repaired);
        Assert.Equal(3, j.Entries.Count);
        Assert.True(File.Exists(third));
        Assert.Null(j.Current.Member(_marc.Sid));
        // Les autres postes retrouvent la chaîne complète.
        Assert.Null(FolderJournal.Load(_dir).Current.Member(_marc.Sid));
    }

    [Fact]
    public void OpeningAFileWrittenWithAnOldKeyByARemovedMemberIsRefused()
    {
        var mine = _claireFolder.Write("claire.txt", new MemoryStream("de Claire"u8.ToArray()), _clock.GetUtcNow());
        var marcs = _marcFolder.Write("marc.txt", new MemoryStream("écrit quand Marc était rédacteur"u8.ToArray()), _clock.GetUtcNow());
        RemoveMarc();
        var j = FolderJournal.Load(_dir);
        using var claire = new SecureFolder(_dir, j, FolderKeys.Unlock(j.Current, _claire.Protector),
            SigningKey.ImportPrivate(_claire.Key.ExportPrivate()), _claire.Sid);

        // Marc, avec son ancien journal et l'ancienne clé, remplace son fichier.
        var forged = _marcFolder.Write("marc.txt", new MemoryStream("piégé"u8.ToArray()), _clock.GetUtcNow(), marcs.FileId, marcs.VersionTag);
        var ex = Assert.Throws<InvalidDataException>(() => claire.DecryptTo(forged.FileId, Stream.Null));
        Assert.Contains("ancienne clé", ex.Message);

        // Une version que ce poste connaissait avant le retrait reste lisible.
        claire.IsKnownVersion = (id, tag) => id == forged.FileId && tag == forged.VersionTag;
        claire.DecryptTo(forged.FileId, Stream.Null);
        claire.IsKnownVersion = null;
        // Un fichier chiffré avec l'ancienne clé par quelqu'un qui écrit toujours reste lisible.
        claire.DecryptTo(mine.FileId, Stream.Null);

        // Le rechiffrement de l'administrateur ne blanchit pas la version piégée sous sa propre signature.
        var r = claire.ReencryptOldFiles(claire.Journal.RevokedBelow());
        Assert.Contains(r.Errors, e => e.Contains("ancienne clé"));
        Assert.Throws<InvalidDataException>(() => claire.DecryptTo(forged.FileId, Stream.Null));
        claire.DecryptTo(mine.FileId, Stream.Null);
    }
}

public class IdentityGuardTests
{
    private static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Ce que n'importe quel compte peut faire : sa propre clé, chiffrée par DPAPI-NG pour le SID de la victime.</summary>
    private static void Forge(string annuaire, User victim, SigningKey mallory) =>
        File.WriteAllText(Path.Combine(annuaire, victim.Sid + ".json"), JsonSerializer.Serialize(
            new IdentityRecord(victim.Sid, mallory.PublicKey, victim.Protector.Protect(victim.Sid, mallory.ExportPrivate())), Camel));

    [Fact]
    public void ReplacedRecordIsRefusedOnThePcThatCreatedTheKey()
    {
        var dir = TestData.TempDir();
        var annuaire = Path.Combine(dir, "annuaire");
        using var victim = new User("S-1-5-21-7-7-7-1001");
        using var mallory = SigningKey.Generate();
        var store = new IdentityStore(annuaire) { OwnGuard = new OwnIdentityGuard(new PinStore(Path.Combine(dir, "epingles"))) };
        store.Create(victim.Protector);
        using (store.OpenOwn(victim.Protector)) { }

        Forge(annuaire, victim, mallory);
        // Sans garde, l'agent de la victime adopterait la clé de Mallory sans erreur…
        using (var adopted = new IdentityStore(annuaire) { OwnGuard = null }.OpenOwn(victim.Protector))
            Assert.Equal(mallory.PublicKey, adopted.PublicKey);
        // … avec la garde, la fiche remplacée est refusée.
        var ex = Assert.Throws<IdentityTamperedException>(() => store.OpenOwn(victim.Protector));
        Assert.Contains("remplacer", ex.Message);
    }

    [Fact]
    public void RecordPlacedByAnotherAccountIsRefusedAtFirstUse()
    {
        var dir = TestData.TempDir();
        var annuaire = Path.Combine(dir, "annuaire");
        Directory.CreateDirectory(annuaire);
        using var victim = new User("S-1-5-21-7-7-7-1002");
        using var mallory = SigningKey.Generate();
        Forge(annuaire, victim, mallory);

        var planted = new IdentityStore(annuaire) { OwnGuard = new OwnIdentityGuard(new PinStore(Path.Combine(dir, "p1")), _ => "S-1-5-21-7-7-7-1666") };
        Assert.Throws<IdentityTamperedException>(() => planted.OpenOwn(victim.Protector));

        // Fiche déposée par la victime elle-même (autre poste) : adoptée, puis mémorisée.
        var own = new IdentityStore(annuaire) { OwnGuard = new OwnIdentityGuard(new PinStore(Path.Combine(dir, "p2")), _ => victim.Sid) };
        using (own.OpenOwn(victim.Protector)) { }
        using var other = SigningKey.Generate();
        Forge(annuaire, victim, other);
        Assert.Throws<IdentityTamperedException>(() => own.OpenOwn(victim.Protector));
    }

    [Fact]
    public void RecordPlacedByAdministratorsIsAdoptedWithAWarning()
    {
        var dir = TestData.TempDir();
        var annuaire = Path.Combine(dir, "annuaire");
        Directory.CreateDirectory(annuaire);
        using var victim = new User("S-1-5-21-7-7-7-1003");
        using var copied = SigningKey.Generate();
        Forge(annuaire, victim, copied);

        // Revue du 12/12, F2 : fiche déposée par le groupe Administrateurs adoptée, mais signalée pour vérifier l'empreinte.
        var guard = new OwnIdentityGuard(new PinStore(Path.Combine(dir, "p")), _ => OwnIdentityGuard.AdministratorsSid);
        var raised = new List<string>();
        guard.AdministratorsOwned += raised.Add;
        using (new IdentityStore(annuaire) { OwnGuard = guard }.OpenOwn(victim.Protector)) { }
        Assert.Single(raised);
        Assert.Equal(raised, guard.AdministratorsOwnedRecords);

        // Fiche déposée par le compte lui-même : aucun signalement.
        var own = new OwnIdentityGuard(new PinStore(Path.Combine(dir, "p2")), _ => victim.Sid);
        using (new IdentityStore(annuaire) { OwnGuard = own }.OpenOwn(victim.Protector)) { }
        Assert.Empty(own.AdministratorsOwnedRecords);
    }
}
