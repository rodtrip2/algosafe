using Algosafe.Core.Files;
using Algosafe.Core.Keys;
using Algosafe.Core.Services;

namespace Algosafe.Tests;

/// <summary>
/// 0.19.3 : la liste des services et l'annuaire sont cherchés dans les dossiers parents et à côté des autres dossiers
/// reliés, pas seulement juste à côté du dossier (dossier chiffré au fond de « Services\&lt;service&gt;\&lt;équipe&gt; »).
/// </summary>
public class ShareLocatorTests
{
    private static string FakeList(string parent)
    {
        var path = Path.Combine(parent, ServiceDirectory.DefaultName);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "000001.json"), "{}"); // seule la présence compte ici
        return path;
    }

    private static void Pin(PinStore pins, string path) => pins.SetNamed(ServiceDirectory.PinName(path), new byte[32]);

    [Fact]
    public void ListHigherUpTheShareIsFound()
    {
        var root = TestData.TempDir();
        var team = Path.Combine(root, "Services", "Psychiatrie", "Equipe");
        Directory.CreateDirectory(team);
        var list = FakeList(root);
        var pins = new PinStore(TestData.TempDir());

        Assert.Equal(list, ShareLocator.Services(Path.Combine(team, "Dossier"), [], pins));
        Assert.Equal(list, ShareLocator.Services(team, [], pins));
    }

    [Fact]
    public void NearestListComesFirst()
    {
        var root = TestData.TempDir();
        var service = Path.Combine(root, "Services", "Psychiatrie");
        Directory.CreateDirectory(service);
        FakeList(root);
        var near = FakeList(service);

        Assert.Equal(near, ShareLocator.Up(Path.Combine(service, "Equipe"), ServiceDirectory.DefaultName, ServiceDirectory.Exists).First());
    }

    [Fact]
    public void PinnedListOfAnotherFolderIsUsedWhenNoneAbove()
    {
        var root = TestData.TempDir();
        var elsewhere = Path.Combine(root, "Algosafe");
        var team = Path.Combine(root, "Services", "Psychiatrie", "Equipe");
        Directory.CreateDirectory(elsewhere);
        Directory.CreateDirectory(team);
        var known = FakeList(elsewhere);
        var pins = new PinStore(TestData.TempDir());

        Assert.Null(ShareLocator.Services(team, [known], pins)); // pas encore vérifiée sur ce poste : ignorée
        Pin(pins, known);
        Assert.Equal(known, ShareLocator.Services(team, [known], pins));
    }

    [Fact]
    public void ListDroppedNearbyDoesNotReplaceThePinnedOne()
    {
        var root = TestData.TempDir();
        var elsewhere = Path.Combine(root, "Algosafe");
        var service = Path.Combine(root, "Services", "Psychiatrie");
        Directory.CreateDirectory(elsewhere);
        Directory.CreateDirectory(service);
        var known = FakeList(elsewhere);
        var dropped = FakeList(service);
        var pins = new PinStore(TestData.TempDir());
        Pin(pins, known);

        Assert.Equal(known, ShareLocator.Services(Path.Combine(service, "Equipe"), [known], pins));
        Pin(pins, dropped); // vérifiée par son empreinte : la plus proche reprend la main
        Assert.Equal(dropped, ShareLocator.Services(Path.Combine(service, "Equipe"), [known], pins));
    }

    [Fact]
    public void DirectoryBesideTheListIsPreferred()
    {
        var root = TestData.TempDir();
        var service = Path.Combine(root, "Services");
        Directory.CreateDirectory(Path.Combine(service, TechnicalFolders.Directory));
        Directory.CreateDirectory(Path.Combine(root, TechnicalFolders.Directory));
        var list = FakeList(root);

        Assert.Equal(Path.Combine(root, TechnicalFolders.Directory), ShareLocator.Directory(Path.Combine(service, "Equipe"), list, []));
        Assert.Equal(Path.Combine(service, TechnicalFolders.Directory), ShareLocator.Directory(Path.Combine(service, "Equipe"), null, []));
    }
}
