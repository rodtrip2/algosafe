using System.Text;
using Algosafe.Core.Keys;
using Algosafe.Core.Signing;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

/// <summary>Modifications simultanées de la liste d'accès sur un stockage en ligne : réunion automatique.</summary>
public class JournalMergeTests : IDisposable
{
    private readonly User _claire = new("S-1-5-21-1-1-1-1001"); // propriétaire
    private readonly User _marc = new("S-1-5-21-1-1-1-1002");   // co-administrateur
    private readonly User _paul = new("S-1-5-21-1-1-1-1003");
    private readonly User _lea = new("S-1-5-21-1-1-1-1004");
    private readonly string _dir = TestData.TempDir();
    private readonly FolderJournal _journal;

    public JournalMergeTests()
    {
        var (record, ring) = FolderKeys.Create(_claire.Protector, _claire.Key, [TestData.Recovery.Public], "Compta");
        _journal = FolderJournal.Create(_dir, record);
        _journal.Append(FolderKeys.AddMember(_journal.Current, ring, _marc.Sid, Role.CoAdmin, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        _journal.Append(FolderKeys.AddMember(_journal.Current, ring, _paul.Sid, Role.Writer, _paul.Key.PublicKey, _claire.Protector, _claire.Key));
        _journal.Append(FolderKeys.AddMember(_journal.Current, ring, _lea.Sid, Role.Writer, _lea.Key.PublicKey, _claire.Protector, _claire.Key));
        ring.Dispose();
    }

    public void Dispose() { _claire.Dispose(); _marc.Dispose(); _paul.Dispose(); _lea.Dispose(); }

    private static SigningKey Copy(User u) => SigningKey.ImportPrivate(u.Key.ExportPrivate());

    private string Aside(string name)
    {
        var d = Path.Combine(JournalMerge.AsideRoot(_dir), name);
        Directory.CreateDirectory(d);
        return d;
    }

    /// <summary>Copie du journal jusqu'à l'entrée commune, avec l'entrée perdue en plus (le poste de Marc avant la synchronisation).</summary>
    private string MarcsPc(FolderKeyRecord fork, FolderKeyRecord lost)
    {
        var other = TestData.TempDir();
        var dir = FolderJournal.JournalDirectory(other);
        Directory.CreateDirectory(dir);
        for (int i = 1; i <= fork.Sequence; i++)
            File.Copy(Path.Combine(FolderJournal.JournalDirectory(_dir), $"{i:D6}.json"), Path.Combine(dir, $"{i:D6}.json"));
        File.WriteAllBytes(Path.Combine(dir, $"{lost.Sequence:D6}.json"), lost.ToJson());
        return other;
    }

    [Fact]
    public void SimultaneousRemovalsAreBothAppliedAndLostKeyFilesReencrypted()
    {
        var fork = _journal.Current;
        // Claire retire Paul, Marc retire Léa, en même temps : le fournisseur garde l'entrée de Claire.
        using var claireRing = FolderKeys.Unlock(fork, _claire.Protector);
        var (kept, r1) = FolderKeys.RemoveMember(fork, claireRing, _paul.Sid, _claire.Protector, _claire.Key);
        using var marcRing = FolderKeys.Unlock(fork, _marc.Protector);
        var (lost, r2) = FolderKeys.RemoveMember(fork, marcRing, _lea.Sid, _marc.Protector, _marc.Key);
        r1.Dispose(); r2.Dispose();
        _journal.Append(kept);

        // Avant la synchronisation, Marc a enregistré un fichier avec la clé de son entrée.
        var marcPc = MarcsPc(fork, lost);
        using (var marcFolder = new SecureFolder(marcPc, FolderJournal.Load(marcPc), FolderKeys.Unlock(lost, _marc.Protector), Copy(_marc), _marc.Sid))
        {
            var e = marcFolder.Write("budget.txt", new MemoryStream(Encoding.UTF8.GetBytes("chiffres")), DateTimeOffset.UtcNow);
            File.Copy(e.SecPath, Path.Combine(_dir, Path.GetFileName(e.SecPath)));
        }
        File.WriteAllBytes(Path.Combine(Aside("20261205190000000" + JournalMerge.ConflictSuffix), "000005 (1).json"), lost.ToJson());

        var branch = Assert.Single(JournalMerge.Find(FolderJournal.Load(_dir)));
        Assert.Equal(fork.Hash(), branch.ForkPoint.Hash());
        Assert.True(branch.HasLostKeys);

        var plan = JournalMerge.Plan(branch, _journal.Current);
        Assert.Equal(new[] { _lea.Sid }, plan.Removed);
        Assert.True(plan.Rotate);
        using (var ring = FolderKeys.Unlock(_journal.Current, _claire.Protector))
        {
            var (merged, newRing) = JournalMerge.Apply(plan, _journal.Current, ring, _claire.Protector, _claire.Key)!.Value;
            newRing?.Dispose();
            _journal.Append(merged);
        }
        var journal = FolderJournal.Load(_dir);
        Assert.Null(journal.Current.Member(_paul.Sid));
        Assert.Null(journal.Current.Member(_lea.Sid));
        Assert.True(JournalMerge.Plan(branch, journal.Current).Empty); // rien de plus à refaire

        using var claire = new SecureFolder(_dir, journal, FolderKeys.Unlock(journal.Current, _claire.Protector), Copy(_claire), _claire.Sid);
        claire.Scan();
        Assert.Single(claire.Unreadable); // chiffré avec la clé perdue
        var lostKeys = JournalMerge.LostKeys(branch, _claire.Protector);
        var result = claire.ReencryptLostKeyFiles(lostKeys, branch.WriterKey);
        Assert.Equal(1, result.Done);
        Assert.Equal(0, result.Remaining);

        var j2 = FolderJournal.Load(_dir);
        using var marc = new SecureFolder(_dir, j2, FolderKeys.Unlock(j2.Current, _marc.Protector), Copy(_marc), _marc.Sid);
        var file = Assert.Single(marc.List());
        var output = new MemoryStream();
        marc.DecryptTo(file.FileId, output);
        Assert.Equal("chiffres", Encoding.UTF8.GetString(output.ToArray()));
        Assert.Empty(marc.Unreadable);

        JournalMerge.MarkMerged(branch, _dir);
        Assert.Empty(JournalMerge.Find(j2));
    }

    [Fact]
    public void PlanKeepsTheMostRestrictiveAndReplaysAdditions()
    {
        var fork = _journal.Current;
        using var ring = FolderKeys.Unlock(fork, _claire.Protector);
        using var tom = new User("S-1-5-21-1-1-1-1005");
        // Branche perdue (Marc) : Paul devient lecteur, Léa co-administratrice, Tom ajouté, et la propriété passe à Marc… impossible
        // pour un co-administrateur : on se contente des trois premiers.
        var lost = FolderKeys.SetRole(fork, _lea.Sid, Role.CoAdmin, _marc.Protector, _marc.Key);
        lost = FolderKeys.AddMember(lost, ring, tom.Sid, Role.Reader, tom.Key.PublicKey, _marc.Protector, _marc.Key);
        // Journal gardé (Claire) : Léa devient lectrice.
        var kept = FolderKeys.SetRole(fork, _lea.Sid, Role.Reader, _claire.Protector, _claire.Key);

        var plan = JournalMerge.Plan(new LostBranch(fork, [lost], []), kept);
        Assert.Equal(new[] { tom.Sid }, plan.Added);
        Assert.Empty(plan.Removed);
        Assert.Equal(Role.Reader, plan.Members.Single(m => m.Sid == _lea.Sid).Role); // lectrice contre co-administratrice : lectrice
        Assert.False(plan.Rotate);

        var merged = FolderKeys.Replace(kept, ring, plan.Members, _claire.Protector, _claire.Key);
        FolderKeys.VerifySuccessor(kept, merged);
        Assert.NotNull(FolderKeys.Unlock(merged, tom.Protector).Current);
    }

    [Fact]
    public void ABrokenTailIsSetAsideAndOwnReplacedEntriesAreFound()
    {
        var fork = _journal.Entries[^2];
        using var ring = FolderKeys.Unlock(fork, _claire.Protector);
        // Le poste de Marc avait écrit l'entrée 4 (Léa lectrice) puis 5 ; le fournisseur a gardé l'entrée 4 de Claire et la 5 de Marc.
        var lost4 = FolderKeys.AddMember(fork, ring, _lea.Sid, Role.Reader, _lea.Key.PublicKey, _marc.Protector, _marc.Key);
        var (lost5, r) = FolderKeys.RemoveMember(lost4, FolderKeys.Unlock(lost4, _marc.Protector), _paul.Sid, _marc.Protector, _marc.Key);
        r.Dispose();
        File.WriteAllBytes(Path.Combine(FolderJournal.JournalDirectory(_dir), "000005.json"), lost5.ToJson());
        Assert.Throws<InvalidDataException>(() => FolderJournal.Load(_dir));

        Assert.Equal(1, FolderJournal.SetAsideBrokenTail(_dir));
        var journal = FolderJournal.Load(_dir);
        Assert.Equal(4, journal.Entries.Count);
        Assert.Empty(JournalMerge.Find(journal)); // l'entrée 5 seule ne suit aucune entrée du journal

        // L'entrée 4 de Marc, gardée par son poste, recolle la branche.
        Assert.Equal(1, JournalMerge.KeepReplaced(_dir, [lost4.ToJson()]));
        var branch = Assert.Single(JournalMerge.Find(journal));
        Assert.Equal(2, branch.Entries.Count);
        var plan = JournalMerge.Plan(branch, journal.Current);
        Assert.Equal(new[] { _paul.Sid }, plan.Removed);
        Assert.Equal(Role.Reader, plan.Members.Single(m => m.Sid == _lea.Sid).Role); // ajoutée des deux côtés : lectrice plutôt que rédactrice
        Assert.True(plan.Rotate);
    }
}
