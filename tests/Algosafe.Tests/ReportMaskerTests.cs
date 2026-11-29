using Algosafe.Core.Diagnostics;

namespace Algosafe.Tests;

public class ReportMaskerTests
{
    [Fact]
    public void OffDomainIdsAreShortened()
    {
        var masked = new ReportMasker().Mask("Identité sans domaine créée : K-0123456789abcdef0123456789abcdef.");
        Assert.Equal("Identité sans domaine créée : K-0123….", masked);
    }

    [Fact]
    public void NamesPathsSidsAndCodesAreMasked()
    {
        var m = new ReportMasker();
        m.AddFolder("Cardio", @"\\srv-fictif\partage\Cardio", @"C:\Users\moi\Algosafe\Cardio");
        m.AddFile("Comptes rendus/2026/Janvier fictif.txt");
        m.AddFile("Notes.txt");
        m.AddSecret("POSTE-FICTIF", "[poste]");

        var log = string.Join('\n',
            @"2026-11-27 10:00:00 [Cardio] Uploaded : Comptes rendus/2026/Janvier fictif.txt — nouveau",
            @"2026-11-27 10:00:01 [Cardio] PlaceholderCreated : Notes.txt",
            @"Ouverture de C:\Users\moi\Algosafe\Cardio\Comptes rendus\2026\Janvier fictif.txt par explorer.exe",
            @"Partage \\srv-fictif\partage\Cardio injoignable depuis POSTE-FICTIF",
            "Membre S-1-5-21-111-222-333-1105 retiré ; code 123456-123456-123456-123456-123456-123456-123456-123456",
            "Notesbis et Cardiologie ne sont pas des noms connus",
            @"Liste des services lue dans \\srv-fictif\partage\.algosafe-services");
        var masked = m.Mask(log);

        foreach (var secret in new[] { "Janvier", "Comptes rendus", "srv-fictif", "POSTE-FICTIF", "111-222-333", "123456-123456" })
            Assert.DoesNotContain(secret, masked, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[[dossier 1]] Uploaded : [fichier 1] — nouveau", masked);
        Assert.StartsWith("2026-11-27 10:00:00", masked); // les dates ne sont pas prises pour le sous-dossier « 2026 »
        Assert.Contains("[fichier 2]", masked);
        Assert.Contains("[partage 1] injoignable depuis [poste]", masked);
        Assert.Contains("S-1-5-21-…-1105", masked);
        Assert.Contains(@"\\[serveur]\partage\.algosafe-services", masked);
        Assert.Contains("[code masqué]", masked);
        Assert.Contains("Notesbis et Cardiologie", masked); // pas de remplacement au milieu d'un mot
    }
}
