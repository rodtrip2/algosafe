using System.Net;
using System.Net.Sockets;

namespace Algosafe.Agent.Tests;

/// <summary>Adresse IP remplacée par le nom du serveur, sur le vrai partage administratif de la machine (CI Windows).</summary>
public class ServerNamesTests
{
    /// <summary>Le dossier temporaire vu par l'adresse IP de la machine (\\adresse\C$\…).</summary>
    private static string ByAddress(string local)
    {
        var ip = Dns.GetHostAddresses(Environment.MachineName).First(a => a.AddressFamily == AddressFamily.InterNetwork);
        return $@"\\{ip}\{local[0]}$\{local[3..]}";
    }

    private static string TempDir() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "algosafe-nom-" + Guid.NewGuid().ToString("N")[..8])).FullName;

    [Fact]
    public void TheRealServerNameIsFoundAndChecked()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = TempDir();
        try
        {
            var path = ByAddress(dir);
            Assert.True(Directory.Exists(path), path);
            var log = new List<string>();
            var plan = ServerNames.Survey(new AgentConfig(), [path, @"Z:\lettre", dir], log.Add);
            var change = Assert.Single(plan.Pins);
            Assert.Equal(path, change.From);
            Assert.StartsWith(@"\\" + Environment.MachineName + @"\", change.To, StringComparison.OrdinalIgnoreCase);
            Assert.True(ServerNames.SameDirectory(dir, change.To));
            Assert.Empty(plan.Unverified);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void AnotherFolderBehindTheNameIsNotOffered()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = TempDir();
        try
        {
            var a = Directory.CreateDirectory(Path.Combine(dir, "a")).FullName;
            var b = Directory.CreateDirectory(Path.Combine(dir, "b")).FullName;
            Assert.True(ServerNames.SameDirectory(a, a + "\\"));
            Assert.False(ServerNames.SameDirectory(a, b));
            Assert.False(ServerNames.SameDirectory(a, Path.Combine(dir, "absent")));

            // Le réseau annonce un nom qui mène à une autre adresse : rien n'est proposé.
            var path = ByAddress(a);
            var plan = ServerNames.Survey(new AgentConfig(), [path], _ => ["leurre"], _ => [IPAddress.Parse("192.0.2.1")], _ => { });
            Assert.Empty(plan.Pins);
            Assert.Equal([path], plan.Unverified);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RememberedPathsFollowExceptTheAdministratorsOnes()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string ip = @"\\192.0.2.10\p\", name = @"\\SRV\p\";
        var c = new AgentConfig { Services = ip + "services", Fleet = ip + "parc", LastFleet = ip + "parc", Updates = @"\\autre\maj" };
        c.Folders.Add(new FolderLink(ip + "A", "A") { Directory = ip + "annuaire" });
        ServerNames.ApplyRelated(c, [.. new[] { "services", "parc", "annuaire" }.Select(n => new ServerChange(ip + n, name + n))], ["--services", ip + "services"]);
        Assert.Equal(ip + "services", c.Services); // donné par l'administrateur du poste
        Assert.Equal(name + "parc", c.Fleet);
        Assert.Equal(name + "parc", c.LastFleet);
        Assert.Equal(name + "annuaire", c.Folders[0].Directory);
        Assert.Equal(@"\\autre\maj", c.Updates);
    }

    [Fact]
    public void APinnedFolderIsReplacedInQuickAccess()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = TempDir();
        var from = ByAddress(dir);
        var to = ServerNames.Survey(new AgentConfig(), [from], _ => { }).Pins.Single().To;
        try
        {
            Assert.True(QuickAccess.Pin(from), "épinglage refusé ; épinglés : " + string.Join(", ", QuickAccess.Pinned()));
            Assert.Contains(from, QuickAccess.Pinned(), StringComparer.OrdinalIgnoreCase);
            Assert.True(QuickAccess.Replace(from, to));
            var pinned = QuickAccess.Pinned();
            Assert.Contains(to, pinned, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(from, pinned, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            QuickAccess.Unpin(from);
            QuickAccess.Unpin(to);
            Directory.Delete(dir, true);
        }
    }
}
