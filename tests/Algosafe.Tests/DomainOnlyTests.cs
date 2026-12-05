using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;

namespace Algosafe.Tests;

/// <summary>0.24.0 : règle « comptes du domaine seulement » de la liste des services.</summary>
public class DomainOnlyTests
{
    private const string Domain = "S-1-5-21-1-1-1";
    private const string LocalAccount = "S-1-5-21-7-7-7-1001"; // même forme, autre machine
    private const string OtherDomain = "S-1-5-21-2-2-2-1001";
    private const string OffDomain = "K-0123456789abcdef";

    private readonly User _claire = new("S-1-5-21-1-1-1-1001");
    private readonly User _marc = new("S-1-5-21-1-1-1-1002");
    private readonly User _local = new(LocalAccount);
    private readonly Algosafe.Core.Signing.SigningKey _guestKey = Algosafe.Core.Signing.SigningKey.Generate();
    private string GuestSid => OffDomainIdentity.IdFor(_guestKey.PublicKey);

    private static RecoveryPublicKey Key(string label)
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        return new RecoveryPublicKey(label, rsa.ExportSubjectPublicKeyInfo());
    }

    [Fact]
    public void DomainAccountsAreRecognisedFromTheirSid()
    {
        Assert.True(DomainAccounts.InDomain(Domain, "S-1-5-21-1-1-1-500"));
        Assert.True(DomainAccounts.InDomain(Domain.ToLowerInvariant(), "S-1-5-21-1-1-1-1001"));
        Assert.False(DomainAccounts.InDomain(Domain, LocalAccount));
        Assert.False(DomainAccounts.InDomain(Domain, OtherDomain));
        Assert.False(DomainAccounts.InDomain(Domain, OffDomain));
        Assert.False(DomainAccounts.InDomain(Domain, "S-1-5-18"));
        Assert.Equal(Domain, DomainAccounts.DomainOf("S-1-5-21-1-1-1-1001"));
        Assert.True(DomainAccounts.IsDomainSid(Domain));
        Assert.False(DomainAccounts.IsDomainSid("S-1-5-21-1-1-1-1001"));
    }

    [Fact]
    public void OnlyTheDepartmentsManagerSetsTheRuleAndListsWithoutItKeepTheirBytes()
    {
        using var pole = new User("S-1-5-21-1-1-1-740");
        using var cadre = new User("S-1-5-21-1-1-1-741");
        var first = ServiceRules.Create(pole.Key, pole.Sid, Key("Pôle"), null);
        Assert.DoesNotContain("domainOnly", System.Text.Encoding.UTF8.GetString(first.ToJson()), StringComparison.OrdinalIgnoreCase);

        var path = Path.Combine(TestData.TempDir(), ServiceDirectory.DefaultName);
        var list = ServiceDirectory.Create(path, first);
        list.Append(ServiceRules.Sign(ServiceRules.AddService(list.Current, "Cardiologie", cadre.Sid, cadre.Key.PublicKey, Key("Cadre")), pole.Sid, pole.Key));
        list.Append(ServiceRules.Sign(ServiceRules.SetMember(list.Current, "Cardiologie", OffDomain, true), cadre.Sid, cadre.Key));

        // Un membre hors domaine dans un service : la règle est refusée tant qu'il y est.
        Assert.Throws<InvalidDataException>(() => ServiceRules.SetDomainOnly(list.Current, Domain));
        list.Append(ServiceRules.Sign(ServiceRules.SetMember(list.Current, "Cardiologie", OffDomain, false), cadre.Sid, cadre.Key));

        // Un responsable de service ne peut pas poser la règle.
        var byCadre = ServiceRules.Sign(ServiceRules.SetDomainOnly(list.Current, Domain), cadre.Sid, cadre.Key);
        Assert.Throws<InvalidDataException>(() => ServiceRules.VerifySuccessor(list.Current, byCadre));

        list.Append(ServiceRules.Sign(ServiceRules.SetDomainOnly(list.Current, Domain.ToLowerInvariant()), pole.Sid, pole.Key));
        var reloaded = ServiceDirectory.Load(path).Current;
        Assert.Equal(Domain, reloaded.DomainOnly!.DomainSid);
        Assert.True(reloaded.AllowsAccount(_marc.Sid));
        Assert.False(reloaded.AllowsAccount(LocalAccount));

        // Ensuite, le responsable de service gère toujours ses membres, mais seulement des comptes du domaine.
        list.Append(ServiceRules.Sign(ServiceRules.SetMember(list.Current, "Cardiologie", _marc.Sid, true), cadre.Sid, cadre.Key));
        Assert.Throws<InvalidDataException>(() => ServiceRules.SetMember(list.Current, "Cardiologie", OtherDomain, true));
        Assert.Throws<ArgumentException>(() => ServiceRules.SetDomainOnly(list.Current, "S-1-5-21-1-1-1-1001"));

        list.Append(ServiceRules.Sign(ServiceRules.SetDomainOnly(list.Current, null), pole.Sid, pole.Key));
        Assert.Null(ServiceDirectory.Load(path).Current.DomainOnly);
    }

    [Fact]
    public void MembersOutsideTheDomainAreRemovedAfterTheNoticeOrAtOnceWhenAddedAfterTheRule()
    {
        var (record, ring) = FolderKeys.Create(_claire.Protector, _claire.Key, [TestData.Recovery.Public], "Cardiologie");
        var journal = FolderJournal.Create(TestData.TempDir(), record);
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _marc.Sid, Role.Writer, _marc.Key.PublicKey, _claire.Protector, _claire.Key));
        journal.Append(FolderKeys.AddMember(journal.Current, ring, _local.Sid, Role.Reader, _local.Key.PublicKey, _claire.Protector, _claire.Key));

        var rule = new DomainRule(Domain, DateTimeOffset.UtcNow.AddMinutes(1)); // posée après l'ajout du compte local
        Assert.Equal(new[] { _local.Sid }, FolderKeys.OutOfDomain(journal.Current, rule).Select(m => m.Sid));
        Assert.Empty(FolderKeys.OutOfDomainDue(journal.Entries, rule, rule.Since.AddDays(13)));

        // Ajout d'une personne sans domaine après la règle (par un poste qui l'ignore) : retirée tout de suite.
        journal.Append(FolderKeys.AddMember(journal.Current, ring, GuestSid, Role.Reader, _guestKey.PublicKey, _claire.Protector, _claire.Key));
        Assert.Equal(new[] { GuestSid }, FolderKeys.OutOfDomainDue(journal.Entries, rule with { Since = journal.Current.Timestamp }, journal.Current.Timestamp).Select(m => m.Sid));

        var due = FolderKeys.OutOfDomainDue(journal.Entries, rule, rule.RemovalDate).Select(m => m.Sid).ToHashSet();
        Assert.Equal(new HashSet<string> { _local.Sid, GuestSid }, due);
        var (removed, ring2) = FolderKeys.RemoveMembers(journal.Current, ring, due, _claire.Protector, _claire.Key)!.Value;
        journal.Append(removed);
        ring2.Dispose();
        Assert.Null(journal.Current.Member(_local.Sid));
        Assert.Null(journal.Current.Member(GuestSid));
        Assert.NotNull(journal.Current.Member(_marc.Sid));
        Assert.Throws<NotAMemberException>(() => FolderKeys.Unlock(journal.Current, _local.Protector));
        Assert.Null(FolderKeys.RemoveMembers(journal.Current, ring, due, _claire.Protector, _claire.Key));
    }

    [Fact]
    public void TheOwnerIsNeverRemovedAndAddingAnOutsideAccountIsRefused()
    {
        var (record, ring) = FolderKeys.Create(_local.Protector, _local.Key, [TestData.Recovery.Public], "Cardiologie");
        var journal = FolderJournal.Create(TestData.TempDir(), record);
        var rule = new DomainRule(Domain, DateTimeOffset.UtcNow.AddDays(-30));
        Assert.Single(FolderKeys.OutOfDomain(journal.Current, rule));
        Assert.Empty(FolderKeys.OutOfDomainDue(journal.Entries, rule, DateTimeOffset.UtcNow));
        ring.Dispose();

        var access = new FolderAccess(() => journal, _local.Protector, new IdentityStore(TestData.TempDir())) { DomainRule = rule };
        Assert.Throws<UnauthorizedAccessException>(() => access.Add(OtherDomain, Role.Reader, "0123456789ABCDEF"));
        Assert.Empty(access.OffDomainCandidates());
    }
}
