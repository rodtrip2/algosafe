using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;

namespace Algosafe.Tests;

public class ServicePinTests
{
    private static ServiceDirectory NewList(User pole)
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var recovery = new RecoveryPublicKey("Responsable des services", rsa.ExportSubjectPublicKeyInfo());
        return ServiceDirectory.Create(Path.Combine(TestData.TempDir(), ServiceDirectory.DefaultName), ServiceRules.Create(pole.Key, pole.Sid, recovery, null));
    }

    [Fact]
    public void DeploymentPinsTheListWithItsFingerprint()
    {
        using var pole = new User("S-1-5-21-9-9-9-600");
        var list = NewList(pole);
        var pins = new PinStore(TestData.TempDir());
        var hex = Convert.ToHexString(list.Versions[0].Hash());

        ServiceDirectory.PinExplicit(list.Path, pins, hex[..16].ToLowerInvariant());
        Assert.Equal(list.Versions[0].Hash(), pins.GetNamed(ServiceDirectory.PinName(list.Path)));
        ServiceDirectory.PinExplicit(list.Path, pins, hex); // une deuxième fois : rien ne change
    }

    [Fact]
    public void AnotherListOrAShortFingerprintIsRefused()
    {
        using var pole = new User("S-1-5-21-9-9-9-601");
        using var intruder = new User("S-1-5-21-9-9-9-602");
        var list = NewList(pole);
        var fake = NewList(intruder);
        var pins = new PinStore(TestData.TempDir());

        Assert.Throws<ArgumentException>(() => ServiceDirectory.PinExplicit(list.Path, pins, "ABCD"));
        Assert.Throws<InvalidDataException>(() =>
            ServiceDirectory.PinExplicit(fake.Path, pins, Convert.ToHexString(list.Versions[0].Hash())));
        Assert.Null(pins.GetNamed(ServiceDirectory.PinName(fake.Path)));
    }
}
