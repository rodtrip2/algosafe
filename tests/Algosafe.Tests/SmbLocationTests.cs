using Algosafe.Remote.Smb;

namespace Algosafe.Tests;

public class SmbLocationTests
{
    [Theory]
    [InlineData(@"\\serveur\donnees\Algosafe\Compta", "serveur", "donnees", @"Algosafe\Compta")]
    [InlineData("smb://serveur.example.org/donnees/Algosafe", "serveur.example.org", "donnees", "Algosafe")]
    [InlineData("//10.0.0.5/partage/", "10.0.0.5", "partage", "")]
    public void SharesAreParsed(string text, string server, string share, string basePath)
    {
        var l = SmbLocation.Parse(text);
        Assert.Equal((server, share, basePath), (l.Server, l.Share, l.BasePath));
    }

    [Fact]
    public void RelativePathsBecomeSharePaths()
    {
        var l = SmbLocation.Parse(@"\\serveur\donnees\Algosafe");
        Assert.Equal(@"Algosafe\.algosafe\journal\000001.json", l.Full(".algosafe/journal/000001.json"));
        Assert.Equal("Algosafe", l.Full(""));
        Assert.Equal("a.sec", SmbLocation.Parse(@"\\s\p").Full("a.sec"));
        Assert.Throws<ArgumentException>(() => SmbLocation.Parse(@"C:\donnees"));
        Assert.Throws<ArgumentException>(() => SmbLocation.Parse(@"\\serveur"));
    }

    [Fact]
    public void ETagChangesWithDateOrSize()
    {
        var t = new DateTime(2026, 12, 5, 19, 0, 0, DateTimeKind.Utc);
        Assert.NotEqual(SmbStore.ETagOf(t, 10), SmbStore.ETagOf(t, 11));
        Assert.NotEqual(SmbStore.ETagOf(t, 10), SmbStore.ETagOf(t.AddTicks(1), 10));
    }
}
