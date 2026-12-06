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
}
