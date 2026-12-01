using Algosafe.Core.Diagnostics;

namespace Algosafe.Tests;

public class LogNamesTests
{
    private readonly LogNames _names = new(new byte[32]);

    [Fact]
    public void NamesAreReplacedByAStableLabelKeepingAShortExtension()
    {
        var a = _names.Of("Notes/Planning des gardes.xlsx");
        Assert.Matches(@"^\[nom [0-9a-f]{8}\]\.xlsx$", a);
        Assert.Equal(a, _names.Of("notes\\planning des gardes.xlsx"));
        Assert.NotEqual(a, _names.Of("Autres/Planning des gardes.xlsx"));
        Assert.NotEqual(a, new LogNames(Enumerable.Repeat((byte)1, 32).ToArray()).Of("Notes/Planning des gardes.xlsx"));
        Assert.DoesNotContain(".secret-trop-longue", _names.Of("a.secret-trop-longue"));
    }

    [Fact]
    public void NamesQuotedInEngineDetailsAreMasked()
    {
        var d = _names.InDetail("renommé (ancien nom : Rapport (v2).docx)");
        Assert.DoesNotContain("Rapport", d);
        Assert.EndsWith(".docx)", d);
        Assert.DoesNotContain("Budget", _names.InDetail("votre version est enregistrée sous « Budget (conflit).xlsx »"));
        Assert.DoesNotContain("Budget", _names.InDetail("your version is saved as \"Budget (conflict).xlsx\""));
        Assert.Equal("hors ligne depuis plus de 7 jours", _names.InDetail("hors ligne depuis plus de 7 jours"));
    }

    [Fact]
    public void TheKeyIsCreatedOnceOnThisPc()
    {
        var path = Path.Combine(TestData.TempDir(), "journal-noms.cle");
        var first = LogNames.Load(path).Of("x.txt");
        Assert.Equal(first, LogNames.Load(path).Of("x.txt"));
    }
}
