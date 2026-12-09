using Algosafe.Core.Settings;

namespace Algosafe.Tests;

/// <summary>Réglages personnels qui suivent la personne d'un poste à l'autre (0.32.0).</summary>
public class PersonalSettingsTests : IDisposable
{
    private readonly User _claire = new("S-1-5-21-1-1-1-1001");
    private readonly User _marc = new("S-1-5-21-1-1-1-1002");
    private readonly string _dir = TestData.TempDir();
    private readonly DateTimeOffset _now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    public void Dispose() { _claire.Dispose(); _marc.Dispose(); }

    private PcSettings Pc(string tag, string name, DateTimeOffset saved, params string[] shares) =>
        new(tag, name, saved, shares.Select(s => new RoamingFolder(s, Path.GetFileName(s), Offline: s.EndsWith('B'))).ToList(),
            new Dictionary<string, string> { ["Langue"] = name == "Bureau" ? "fr" : "en" });

    [Fact]
    public void EachPcKeepsItsOwnSectionAndANewPcFindsTheFolders()
    {
        PersonalSettings.Write(_dir, _claire.Protector, _claire.Key, Pc("aaaaaaaaaaaaaaaa", "Bureau", _now, @"\\srv\p\A", @"\\srv\p\B"), _now);
        PersonalSettings.Write(_dir, _claire.Protector, _claire.Key, Pc("bbbbbbbbbbbbbbbb", "Portable", _now.AddHours(1), @"\\srv\p\A", @"\\srv\p\C"), _now);

        var pcs = PersonalSettings.Read(_dir, _claire.Protector, _claire.Key)!;
        Assert.Equal(2, pcs.Count);

        // Nouveau poste où seul A est relié : B et C sont proposés, une seule fois chacun.
        var missing = PersonalSettings.MissingHere(pcs, "cccccccccccccccc", [@"\\SRV\p\A\"]);
        Assert.Equal([@"\\srv\p\C", @"\\srv\p\B"], missing.Select(m => m.Folder.SharePath));
        Assert.True(missing.Single(m => m.Folder.SharePath.EndsWith('B')).Folder.Offline);
        Assert.Equal("Portable", PersonalSettings.LatestOther(pcs, "cccccccccccccccc")!.PcName);

        // Le fichier ne montre ni les chemins ni le nom des postes.
        var raw = File.ReadAllText(PersonalSettings.PathFor(_dir, _claire.Sid));
        // « srv » suivi d'une barre oblique inverse : trois lettres seules apparaissent parfois par hasard dans le base64 chiffré.
        Assert.DoesNotContain("srv\\", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Portable", raw);
    }

    [Fact]
    public void SettingsAreReadableOnlyByTheirOwnerAndTamperingIsDetected()
    {
        PersonalSettings.Write(_dir, _claire.Protector, _claire.Key, Pc("aaaaaaaaaaaaaaaa", "Bureau", _now, @"\\srv\p\A"), _now);
        var path = PersonalSettings.PathFor(_dir, _claire.Sid);
        Assert.Null(PersonalSettings.Read(_dir, _marc.Protector, _marc.Key)); // Marc n'a pas de réglages

        // Fichier de Claire recopié sous le nom de Marc : refusé (identifiant et signature).
        File.Copy(path, PersonalSettings.PathFor(_dir, _marc.Sid));
        Assert.Throws<InvalidDataException>(() => PersonalSettings.Read(_dir, _marc.Protector, _marc.Key));

        // Réglages fabriqués pour Claire par quelqu'un d'autre (signés d'une autre clé) : refusés.
        File.Delete(path);
        PersonalSettings.Write(_dir, _claire.Protector, _marc.Key, Pc("dddddddddddddddd", "Piège", _now, @"\\pirate\x"), _now);
        Assert.Throws<InvalidDataException>(() => PersonalSettings.Read(_dir, _claire.Protector, _claire.Key));

        // Claire réécrit : le faux est remplacé, seule sa section reste.
        PersonalSettings.Write(_dir, _claire.Protector, _claire.Key, Pc("aaaaaaaaaaaaaaaa", "Bureau", _now, @"\\srv\p\A"), _now);
        Assert.Equal("Bureau", Assert.Single(PersonalSettings.Read(_dir, _claire.Protector, _claire.Key)!).PcName);
    }

    [Fact]
    public void OldPcsAreForgotten()
    {
        PersonalSettings.Write(_dir, _claire.Protector, _claire.Key, Pc("aaaaaaaaaaaaaaaa", "Ancien", _now.AddDays(-200), @"\\srv\p\A"), _now);
        PersonalSettings.Write(_dir, _claire.Protector, _claire.Key, Pc("bbbbbbbbbbbbbbbb", "Portable", _now, @"\\srv\p\C"), _now);
        Assert.Equal("Portable", Assert.Single(PersonalSettings.Read(_dir, _claire.Protector, _claire.Key)!).PcName);
    }
}
