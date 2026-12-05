using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;

namespace Algosafe.Tests;

/// <summary>0.23.0 : nom de l'organisation, signé par le responsable des services, sans changer les listes qui n'en ont pas.</summary>
public class OrganisationNameTests
{
    private static RecoveryPublicKey Key(string label)
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        return new RecoveryPublicKey(label, rsa.ExportSubjectPublicKeyInfo());
    }

    [Fact]
    public void UnnamedListKeepsItsBytesAndOnlyTheDepartmentsManagerNamesIt()
    {
        using var pole = new User("S-1-5-21-9-9-9-740");
        using var cadre = new User("S-1-5-21-9-9-9-741");
        var unnamed = ServiceRules.Create(pole.Key, pole.Sid, Key("Pôle"), null);
        Assert.DoesNotContain("organisation", System.Text.Encoding.UTF8.GetString(unnamed.ToJson()), StringComparison.OrdinalIgnoreCase);

        var path = Path.Combine(TestData.TempDir(), ServiceDirectory.DefaultName);
        var list = ServiceDirectory.Create(path, unnamed);
        list.Append(ServiceRules.Sign(ServiceRules.AddService(list.Current, "Cardiologie", cadre.Sid, cadre.Key.PublicKey, Key("Cadre")), pole.Sid, pole.Key));
        list.Append(ServiceRules.Sign(ServiceRules.SetOrganisation(list.Current, "  Hôpital A  "), pole.Sid, pole.Key));
        Assert.Equal("Hôpital A", ServiceDirectory.Load(path).Current.Organisation);

        // Un responsable de service ne peut pas renommer l'organisation.
        var renamed = ServiceRules.Sign(ServiceRules.SetOrganisation(list.Current, "Autre"), cadre.Sid, cadre.Key);
        Assert.Throws<InvalidDataException>(() => ServiceRules.VerifySuccessor(list.Current, renamed));
        // … mais peut toujours gérer ses membres sans toucher au nom.
        var members = ServiceRules.Sign(ServiceRules.SetMember(list.Current, "Cardiologie", "S-1-5-21-9-9-9-742", true), cadre.Sid, cadre.Key);
        ServiceRules.VerifySuccessor(list.Current, members);

        Assert.Equal("GHT X", ServiceRules.Create(pole.Key, pole.Sid, Key("Pôle"), null, "GHT X").Organisation);
        Assert.Throws<InvalidDataException>(() => ServiceRules.SetOrganisation(list.Current, new string('x', 121)));
    }
}
