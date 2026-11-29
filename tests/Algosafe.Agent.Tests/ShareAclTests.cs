using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Signing;

namespace Algosafe.Agent.Tests;

/// <summary>Refus NTFS d'écrire pour les lecteurs, posé et retiré selon la liste d'accès (CI Windows).</summary>
public class ShareAclTests
{
    [Fact]
    public void ReadersGetADenyAndLoseItWhenPromoted()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Path.Combine(Path.GetTempPath(), "algosafe-acl-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var owner = new InsecureSimulationProtector("S-1-5-21-1111111111-2222222222-3333333333-1001");
        const string reader = "S-1-5-21-1111111111-2222222222-3333333333-1002";
        using var ownerKey = SigningKey.Generate();
        using var readerKey = SigningKey.Generate();
        var (pub, _, _) = RecoveryKeys.Generate("Cadre", new Argon2Parameters(1024, 1, 1));
        var (genesis, ring) = FolderKeys.Create(owner, ownerKey, [pub], "Essai");
        var journal = FolderJournal.Create(dir, genesis);
        journal.Append(FolderKeys.AddMember(journal.Current, ring, reader, Role.Reader, readerKey.PublicKey, owner, ownerKey));
        var everyone = journal.Entries.SelectMany(e => e.Members).Select(m => m.Sid);

        Assert.Equal((1, 0), ShareAcl.Apply(dir, journal.Current, everyone));
        Assert.Equal([reader], ShareAcl.DeniedSids(dir));
        Assert.Equal((0, 0), ShareAcl.Apply(dir, journal.Current, everyone)); // rien à refaire

        journal.Append(FolderKeys.SetRole(journal.Current, reader, Role.Writer, owner, ownerKey));
        Assert.Equal((0, 1), ShareAcl.Apply(dir, journal.Current, everyone));
        Assert.Empty(ShareAcl.DeniedSids(dir));
        ring.Dispose();
    }
}
