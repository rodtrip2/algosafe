using Algosafe.Agent;

namespace Algosafe.Agent.Tests;

/// <summary>Options de l'installation pour tous les comptes : seules celles qui valent pour chaque compte sont gardées.</summary>
public class MachineInstallTests
{
    [Fact]
    public void OnlyOptionsValidForEveryAccountAreKept()
    {
        var kept = MachineInstall.Filter(["installer", "--tous-les-comptes", "--services", @"\\srv\p\.algosafe-services", "--empreinte", "ABCD", "--bureau", "oui", "--forcer"]);
        Assert.Equal(["--services", @"\\srv\p\.algosafe-services", "--empreinte", "ABCD", "--bureau", "oui"], kept);
        Assert.Throws<ArgumentException>(() => MachineInstall.Filter(["installer", "--tous-les-comptes", "--dossier-local", @"D:\Algosafe"]));
        Assert.Throws<ArgumentException>(() => MachineInstall.Filter(["--inconnue", "x"]));
        Assert.Throws<ArgumentException>(() => MachineInstall.Filter(["--services"])); // valeur manquante
    }

    private static Algosafe.Core.Services.ServiceDirectory NewList(string dir, string sid)
    {
        var who = new Algosafe.Core.Keys.InsecureSimulationProtector(sid);
        var store = new Algosafe.Core.Keys.IdentityStore(Path.Combine(dir, "annuaire-" + sid));
        store.Create(who);
        using var key = store.OpenOwn(who);
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var rk = new Algosafe.Core.Recovery.RecoveryPublicKey("Responsable des services", rsa.ExportSubjectPublicKeyInfo());
        return Algosafe.Core.Services.ServiceDirectory.Create(Path.Combine(dir, sid, Algosafe.Core.Services.ServiceDirectory.DefaultName),
            Algosafe.Core.Services.ServiceRules.Create(key, sid, rk, null));
    }

    [Fact]
    public void PinsReplacedInTheProfileArePutBackFromTheInstallation()
    {
        var dir = Path.Combine(Path.GetTempPath(), "algosafe-epingles-" + Guid.NewGuid().ToString("N"));
        try
        {
            var list = NewList(dir, "S-1-5-21-7-7-7-950");
            var fake = NewList(dir, "S-1-5-21-7-7-7-951");
            var fp = Convert.ToHexString(list.Versions[0].Hash());
            var options = new List<string> { "--services", list.Path, "--empreinte", fp[..16] };
            var pins = new Algosafe.Core.Keys.PinStore(Path.Combine(dir, "epingles"));
            var config = new AgentConfig();
            var log = new List<string>();
            Algosafe.Core.Services.ServiceDirectory.PinAtInstall(list.Path, pins, fp[..16]);
            Assert.Empty(MachineInstall.CheckPins(config, pins, options, log.Add));

            // Un programme lancé sous le compte remplace l'épingle et l'emplacement de la liste.
            pins.SetNamed(Algosafe.Core.Services.ServiceDirectory.PinName(list.Path), fake.Versions[0].Hash());
            config.Services = fake.Path;
            var alerts = MachineInstall.CheckPins(config, pins, options, log.Add);
            Assert.Equal(2, alerts.Count);
            Assert.Equal(list.Path, config.Services);
            Assert.NotNull(Algosafe.Core.Services.ServiceDirectory.LoadPinned(list.Path, pins));
            Assert.Empty(MachineInstall.CheckPins(config, pins, options, log.Add));
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch (IOException) { } }
    }
}
