using System.Net;
using Algosafe.Core.Settings;
using Algosafe.Core.Sync;

namespace Algosafe.Tests;

/// <summary>Adresse IP d'un partage remplacée par le nom du serveur (0.56.0).</summary>
public class ServerNameTests
{
    [Theory]
    [InlineData(@"\\192.168.1.10\Partage\Dossier", "192.168.1.10")]
    [InlineData(@"\\192.168.1.10", "192.168.1.10")]
    [InlineData(@"\\srv-fichiers\Partage", null)]
    [InlineData(@"\\10\Partage", null)] // une machine peut s'appeler « 10 »
    [InlineData(@"\\?\C:\essai", null)]
    [InlineData(@"C:\192.168.1.10\essai", null)]
    public void OnlyAFullAddressIsRecognised(string path, string? address) => Assert.Equal(address, ServerName.AddressOf(path));

    [Fact]
    public void OnlyTheServerChangesInThePath()
    {
        Assert.Equal(@"\\SRV\Partage\192.168.1.10\a", ServerName.WithServer(@"\\192.168.1.10\Partage\192.168.1.10\a", "SRV"));
        Assert.Equal(@"\\SRV", ServerName.WithServer(@"\\192.168.1.10", "SRV"));
    }

    [Fact]
    public void ShortNamesComeFirstAndOddAnswersAreDropped() =>
        Assert.Equal(["SRV", "autre", "srv.exemple.lan", "autre.exemple.lan"],
            ServerName.Candidates([@"SRV", "srv.exemple.lan.", "autre.exemple.lan", "192.168.1.10", "", null, @"a\b", "a b", "localhost"]));

    [Fact]
    public void ANameLeadingElsewhereIsRefused()
    {
        var dns = new Dictionary<string, IPAddress[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["perime"] = [IPAddress.Parse("192.168.1.99")],
            ["srv"] = [IPAddress.Parse("fe80::1"), IPAddress.Parse("::ffff:192.168.1.10")],
        };
        IEnumerable<IPAddress> Resolve(string n) => dns.TryGetValue(n, out var a) ? a : [];
        Assert.Equal(["srv"], ServerName.Confirmed("192.168.1.10", ["perime", "inconnu", "srv"], Resolve));
        Assert.Empty(ServerName.Confirmed("192.168.1.10", ["perime"], Resolve));
    }

    [Fact]
    public void AFolderLinkedByAddressOnOnePcAndByNameOnAnotherIsNotOfferedAgain()
    {
        var pc = new PcSettings("aaaaaaaaaaaaaaaa", "Bureau", DateTimeOffset.UnixEpoch,
            [new(@"\\SRV\p\A", "A", false, null, false, null, null), new(@"\\SRV\p\B", "B", false, null, false, null, null)], new Dictionary<string, string>());
        Assert.Equal([@"\\SRV\p\B"], PersonalSettings.MissingHere([pc], "b", [@"\\192.168.1.10\p\a"]).Select(m => m.Folder.SharePath));
        Assert.Equal(2, PersonalSettings.MissingHere([pc], "b", [@"\\AUTRE\p\a"]).Count); // deux noms différents : deux serveurs
    }
}
