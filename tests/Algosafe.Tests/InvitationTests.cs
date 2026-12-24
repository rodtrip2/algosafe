using Algosafe.Core.Invitations;
using Algosafe.Core.Keys;

namespace Algosafe.Tests;

/// <summary>0.25.0 : invitation à distance (fichier + code à usage unique envoyé par un autre canal).</summary>
public class InvitationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 18, 0, 0, TimeSpan.Zero);
    private readonly FakeLocalProtection _alicePc = new();

    private sealed record Setup(IdentityStore Store, FolderJournal Journal, FolderAccess Access);

    private static Setup NewFolder()
    {
        var store = new IdentityStore(TestData.TempDir());
        var claire = new IdentityProtector(new InsecureSimulationProtector("S-1-5-21-1-1-1-1001"), store, null);
        store.Create(claire);
        using var key = store.OpenOwn(claire);
        var (record, ring) = FolderKeys.Create(claire, key, [TestData.Recovery.Public], "Comptabilite");
        ring.Dispose();
        var journal = FolderJournal.Create(TestData.TempDir(), record);
        return new Setup(store, journal, new FolderAccess(() => FolderJournal.Load(journal.Folder), claire, store));
    }

    [Fact]
    public void CodesAreLongAndToleratesSpacesAndLookalikes()
    {
        var code = InvitationRules.NewCode();
        Assert.Matches("^[0-9A-Z]{5}(-[0-9A-Z]{5}){4}$", code);
        Assert.NotEqual(code, InvitationRules.NewCode());
        var spaced = code.Replace("-", " ").ToLowerInvariant();
        Assert.Equal(code.Replace("-", ""), InvitationRules.NormalizeCode(spaced));
        Assert.Equal("0000011111000001111100000", InvitationRules.NormalizeCode("OOOOO-IIIII-00000-LLLLL-00000"));
        Assert.Throws<FormatException>(() => InvitationRules.NormalizeCode("ABCDE"));
        Assert.Throws<FormatException>(() => InvitationRules.NormalizeCode("UUUUU-UUUUU-UUUUU-UUUUU-UUUUU"));
    }

    [Fact]
    public void TheInviteeJoinsWithTheRightCodeAndTheFolderIsPinned()
    {
        var s = NewFolder();
        var (alice, aliceLocal, _) = OffDomainIdentity.Create("Alice Martin", _alicePc, TestData.FastArgon, TestData.Hybrid);

        var (invitation, code) = s.Access.Invite("CORP\\claire", Role.Writer, "Comptabilité", "kDrive > Partagés > Compta", Now);
        Assert.Equal(Now + InvitationRules.Validity, invitation.Expires);
        Assert.Equal(s.Journal.Entries[0].Hash(), invitation.GenesisHash);
        var json = System.Text.Encoding.UTF8.GetString(invitation.ToJson());
        Assert.DoesNotContain("Comptabilit", json); // nom du dossier et emplacement chiffrés par le code
        Assert.DoesNotContain("kDrive", json);

        var opened = InvitationRules.Open(Invitation.FromJson(invitation.ToJson()), code, Now.AddDays(1));
        Assert.Equal("Comptabilité", opened.FolderName);
        Assert.Equal("kDrive > Partagés > Compta", opened.Location);

        var response = InvitationRules.Respond(invitation, code.Replace("-", " "), alice, Now.AddDays(1));
        Assert.Null(response.Identity.Backup); // la copie de secours ne voyage pas
        s.Access.AcceptInvitation(invitation, code, InvitationResponse.FromJson(response.ToJson()), Now.AddDays(2));

        var member = s.Access.Current.Member(alice.Sid)!;
        Assert.Equal(Role.Writer, member.Role);
        using var opened2 = OffDomainIdentity.Open(aliceLocal, _alicePc);
        using (FolderKeys.Unlock(s.Access.Current, new IdentityProtector(null, s.Store, opened2))) { }
    }

    [Fact]
    public void WrongCodeTamperingAndExpiryAreRefused()
    {
        var s = NewFolder();
        var (alice, _, _) = OffDomainIdentity.Create("Alice", _alicePc, TestData.FastArgon, TestData.Hybrid);
        var (mallory, _, _) = OffDomainIdentity.Create("Mallory", new FakeLocalProtection("m", 0x22), TestData.FastArgon);
        var (invitation, code) = s.Access.Invite("claire", Role.Reader, "Compta", null, Now);
        var other = InvitationRules.NewCode();

        Assert.Throws<UnauthorizedAccessException>(() => InvitationRules.Open(invitation, other, Now));
        Assert.Throws<UnauthorizedAccessException>(() => InvitationRules.Open(invitation with { Role = Role.CoAdmin }, code, Now));
        Assert.Throws<UnauthorizedAccessException>(() => InvitationRules.Open(invitation with { GenesisHash = new byte[32] }, code, Now));
        Assert.Throws<InvalidOperationException>(() => InvitationRules.Open(invitation, code, Now.AddDays(8)));

        // Réponse fabriquée sans le code, ou fiche remplacée après coup : refusées.
        var forged = InvitationRules.Respond(invitation, code, alice, Now) with { Identity = mallory with { Backup = null } };
        Assert.Throws<UnauthorizedAccessException>(() => s.Access.AcceptInvitation(invitation, code, forged, Now));
        var (otherInvitation, otherCode) = s.Access.Invite("claire", Role.Reader, "Compta", null, Now);
        var elsewhere = InvitationRules.Respond(otherInvitation, otherCode, mallory, Now);
        Assert.Throws<InvalidDataException>(() => s.Access.AcceptInvitation(invitation, code, elsewhere, Now));
        var late = InvitationRules.Respond(invitation, code, alice, Now);
        Assert.Throws<InvalidOperationException>(() => s.Access.AcceptInvitation(invitation, code, late, Now.AddDays(8)));
        Assert.Null(s.Access.Current.Member(mallory.Sid));
        Assert.Null(s.Access.Current.Member(alice.Sid));

        Assert.Throws<ArgumentException>(() => s.Access.Invite("claire", Role.Owner, "Compta", null, Now));
    }

    [Fact]
    public void NoInvitationWhenTheOrganisationOnlyAllowsItsDomain()
    {
        var s = NewFolder();
        var strict = new FolderAccess(() => FolderJournal.Load(s.Journal.Folder), new IdentityProtector(new InsecureSimulationProtector("S-1-5-21-1-1-1-1001"), s.Store, null), s.Store)
        {
            DomainRule = new Algosafe.Core.Services.DomainRule("S-1-5-21-1-1-1", Now),
        };
        Assert.Throws<UnauthorizedAccessException>(() => strict.Invite("claire", Role.Reader, "Compta", null, Now));
    }

    [Fact]
    public void PendingInvitationsKeepTheCodeProtectedAndForgetExpiredOnes()
    {
        var s = NewFolder();
        var dir = TestData.TempDir();
        var pending = new PendingInvitations(dir, b => b.Select(v => (byte)(v ^ 0x5A)).ToArray(), b => b.Select(v => (byte)(v ^ 0x5A)).ToArray());
        var (invitation, code) = s.Access.Invite("claire", Role.Reader, "Compta", null, Now);
        pending.Save(invitation, "Alice", code);
        Assert.DoesNotContain(code.Replace("-", ""), File.ReadAllText(Directory.GetFiles(dir)[0]));
        var found = pending.Find(invitation.Id, Now)!;
        Assert.Equal(code.Replace("-", ""), found.Code);
        Assert.Equal("Alice", found.Person);
        Assert.Single(pending.All(Now, invitation.FolderId));
        Assert.Empty(pending.All(Now, Guid.NewGuid()));
        Assert.Empty(pending.All(Now.AddDays(8)));
        Assert.Empty(Directory.GetFiles(dir));
    }

    [Fact]
    public void DroppedAnswerStillBeingCopiedIsNotRefused()
    {
        var s = NewFolder();
        var (alice, _, _) = OffDomainIdentity.Create("Alice", _alicePc, TestData.FastArgon, TestData.Hybrid);
        var (invitation, code) = s.Access.Invite("claire", Role.Reader, "Compta", null, Now);
        var answer = InvitationRules.Respond(invitation, code, alice, Now).ToJson();
        var path = Path.Combine(TestData.TempDir(), "reponse");

        Assert.Equal((null, null), InvitationRules.ReadDropped(path, invitation, code, Now)); // pas encore là
        File.WriteAllBytes(path, answer[..(answer.Length / 2)]);
        File.SetLastWriteTimeUtc(path, Now.UtcDateTime);
        Assert.Equal((null, null), InvitationRules.ReadDropped(path, invitation, code, Now.AddSeconds(20)));
        Assert.NotNull(InvitationRules.ReadDropped(path, invitation, code, Now.AddMinutes(10)).Refusal); // jamais terminé

        Algosafe.Core.Files.AtomicFile.Write(path, answer);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
        Assert.Equal(alice.Sid, InvitationRules.ReadDropped(path, invitation, code, Now).Response!.Identity.Sid);
        Assert.NotNull(InvitationRules.ReadDropped(path, invitation, InvitationRules.NewCode(), Now).Refusal);
    }
}
