using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;

namespace Algosafe.Tests;

/// <summary>Installation d'un poste qui n'atteint pas encore le partage : empreinte complète épinglée sans lecture (0.41.0).</summary>
public class InstallPinTests
{
    private static FleetDirectory NewFleet(User installer) =>
        FleetDirectory.Create(Path.Combine(TestData.TempDir(), FleetDirectory.DefaultName),
            FleetRules.Create(installer.Key, installer.Sid, "Installateur"), new PinStore(TestData.TempDir()));

    private static ServiceDirectory NewList(User pole)
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var recovery = new RecoveryPublicKey("Responsable des services", rsa.ExportSubjectPublicKeyInfo());
        return ServiceDirectory.Create(Path.Combine(TestData.TempDir(), ServiceDirectory.DefaultName), ServiceRules.Create(pole.Key, pole.Sid, recovery, null));
    }

    /// <summary>Le partage devient joignable : les fichiers apparaissent à l'emplacement épinglé.</summary>
    private static void CopyTo(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
    }

    [Fact]
    public void FleetPinnedOfflineIsCheckedWhenTheShareAnswers()
    {
        using var inst = new User("S-1-5-21-7-7-7-730");
        var fleet = NewFleet(inst);
        var pins = new PinStore(TestData.TempDir()); // le nouveau poste
        var unreachable = Path.Combine(TestData.TempDir(), "partage", FleetDirectory.DefaultName);

        Assert.Null(FleetDirectory.PinAtInstall(unreachable, pins, fleet.Fingerprint.ToLowerInvariant()));
        Assert.Equal(fleet.Versions[0].Hash(), pins.GetNamed(FleetDirectory.PinName(unreachable)));
        Assert.True(FleetDirectory.IsPinned(unreachable, pins));
        Assert.Null(FleetDirectory.LoadPinned(unreachable, pins)); // toujours injoignable : rien d'appliqué, pas d'erreur

        CopyTo(fleet.Path, unreachable);
        Assert.Equal(fleet.Fingerprint, FleetDirectory.LoadPinned(unreachable, pins)!.Fingerprint);
        // Relancer le programme d'installation, joignable cette fois : rien ne change.
        Assert.NotNull(FleetDirectory.PinAtInstall(unreachable, pins, fleet.Fingerprint));
    }

    [Fact]
    public void AnotherFleetFoundLaterIsRefused()
    {
        using var inst = new User("S-1-5-21-7-7-7-731");
        using var intruder = new User("S-1-5-21-7-7-7-732");
        var fleet = NewFleet(inst);
        var fake = NewFleet(intruder);
        var pins = new PinStore(TestData.TempDir());
        var unreachable = Path.Combine(TestData.TempDir(), "partage", FleetDirectory.DefaultName);

        FleetDirectory.PinAtInstall(unreachable, pins, fleet.Fingerprint);
        CopyTo(fake.Path, unreachable);
        Assert.Throws<InvalidDataException>(() => FleetDirectory.LoadPinned(unreachable, pins));
        Assert.Throws<InvalidDataException>(() => FleetDirectory.PinAtInstall(unreachable, pins, fake.Fingerprint));
        // Une autre empreinte complète, toujours hors réseau, ne remplace pas l'épingle.
        var elsewhere = Path.Combine(TestData.TempDir(), "partage2", FleetDirectory.DefaultName);
        FleetDirectory.PinAtInstall(elsewhere, pins, fleet.Fingerprint);
        Assert.Throws<InvalidDataException>(() => FleetDirectory.PinAtInstall(elsewhere, pins, fake.Fingerprint));
    }

    [Fact]
    public void ShortFingerprintNeedsTheShare()
    {
        using var inst = new User("S-1-5-21-7-7-7-733");
        var fleet = NewFleet(inst);
        var pins = new PinStore(TestData.TempDir());
        var unreachable = Path.Combine(TestData.TempDir(), "partage", FleetDirectory.DefaultName);

        Assert.Throws<IOException>(() => FleetDirectory.PinAtInstall(unreachable, pins, fleet.Fingerprint[..16]));
        Assert.Throws<IOException>(() => FleetDirectory.PinAtInstall(unreachable, pins, new string('Z', InstallPin.FullLength)));
        Assert.Null(pins.GetNamed(FleetDirectory.PinName(unreachable)));
        // Joignable, une empreinte raccourcie suffit toujours.
        Assert.NotNull(FleetDirectory.PinAtInstall(fleet.Path, pins, fleet.Fingerprint[..16]));
    }

    [Fact]
    public void ServiceListPinnedOfflineIsCheckedWhenTheShareAnswers()
    {
        using var pole = new User("S-1-5-21-9-9-9-630");
        using var intruder = new User("S-1-5-21-9-9-9-631");
        var list = NewList(pole);
        var fake = NewList(intruder);
        var hex = Convert.ToHexString(list.Versions[0].Hash());
        var pins = new PinStore(TestData.TempDir());
        var unreachable = Path.Combine(TestData.TempDir(), "partage", ServiceDirectory.DefaultName);

        Assert.Null(ServiceDirectory.PinAtInstall(unreachable, pins, hex));
        Assert.Throws<IOException>(() => ServiceDirectory.PinAtInstall(Path.Combine(TestData.TempDir(), "autre"), pins, hex[..16]));
        CopyTo(list.Path, unreachable);
        Assert.Equal(hex, Convert.ToHexString(ServiceDirectory.LoadPinned(unreachable, pins).Versions[0].Hash()));

        var other = Path.Combine(TestData.TempDir(), "partage", "b", ServiceDirectory.DefaultName);
        ServiceDirectory.PinAtInstall(other, pins, hex);
        CopyTo(fake.Path, other);
        Assert.Throws<InvalidDataException>(() => ServiceDirectory.LoadPinned(other, pins));
    }

    [Fact]
    public void APinReplacedInTheProfileIsSeenAndCanBePutBack()
    {
        using var pole = new User("S-1-5-21-9-9-9-640");
        using var other = new User("S-1-5-21-9-9-9-641");
        var list = NewList(pole);
        var fp = Convert.ToHexString(list.Versions[0].Hash());
        var pins = new PinStore(TestData.TempDir());
        var name = ServiceDirectory.PinName(list.Path);
        Assert.Equal(InstallPin.State.Absent, InstallPin.Compare(pins, name, fp));
        ServiceDirectory.PinAtInstall(list.Path, pins, fp[..16]);
        Assert.Equal(InstallPin.State.Matches, InstallPin.Compare(pins, name, fp[..16]));
        Assert.Equal(InstallPin.State.Matches, InstallPin.Compare(pins, name, fp));

        // Un programme lancé sous le compte de l'utilisateur remplace l'épingle par celle d'une autre liste (revue du 12/12, M3).
        var fake = NewList(other);
        pins.SetNamed(name, fake.Versions[0].Hash());
        Assert.Equal(InstallPin.State.Differs, InstallPin.Compare(pins, name, fp[..16]));

        // L'agent la retire (avec la marque de sa chaîne) et remet celle de l'installation.
        pins.RemoveNamed(name);
        ServiceDirectory.PinAtInstall(list.Path, pins, fp);
        Assert.Equal(InstallPin.State.Matches, InstallPin.Compare(pins, name, fp));
        Assert.NotNull(ServiceDirectory.LoadPinned(list.Path, pins));
    }
}
