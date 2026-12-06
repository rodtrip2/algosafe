using Algosafe.Core.Licensing;

namespace Algosafe.Tests;

public class LicenceRequestTests
{
    private static readonly DateOnly Today = new(2026, 12, 6);

    private static LicenceRequest Sample(string message = "Bonjour,\nmerci.") => LicenceRequest.Create(
        " Association Les Érables ", "Anaïs Martin", "anais@example.org", "association", 8, true, true,
        LicenceTerms.Free, message, "Windows 0.34.0", Today);

    [Fact]
    public void Block_round_trips()
    {
        var r = Sample();
        var back = LicenceRequest.FromText(r.ToBlock());
        Assert.Equal(r, back);
        Assert.Equal("Association Les Érables", back.Licensee);
    }

    [Fact]
    public void Block_survives_a_quoted_and_rewrapped_email()
    {
        var r = Sample();
        var quoted = "Re: demande\n\n" + string.Join("\n", r.EmailBody().Split('\n').Select(l => "> " + l)).Replace("\n> -----FIN", "\r\n>  -----FIN");
        Assert.Equal(r.Id, LicenceRequest.FromText(quoted).Id);
    }

    [Fact]
    public void Email_holds_summary_and_block()
    {
        var r = Sample();
        Assert.Contains("Statut : Association ou ONG", r.EmailBody());
        Assert.Contains(LicenceRequest.Begin, r.EmailBody());
        var uri = r.MailtoUri();
        Assert.StartsWith("mailto:support@algosafe.fr?subject=", uri);
        Assert.DoesNotContain(" ", uri);
        Assert.DoesNotContain("\n", uri);
    }

    /// <summary>Bloc produit par le formulaire du site (site/site.js, JSON.stringify + base64url) : même format.</summary>
    [Fact]
    public void Reads_the_block_made_by_the_web_page()
    {
        const string text = """
            -----DEBUT DEMANDE DE LICENCE ALGOSAFE-----
            eyJmb3JtYXQiOjEsInR5cGUiOiJhbGdvc2FmZS1kZW1hbmRlLWxpY2VuY2UiLCJp
            ZCI6IjBmOGMyYTdlLTExMTEtNDIyMi04MzMzLTQ0NDQ1NTU1NjY2NiIsImRhdGUi
            OiIyMDI2LTEyLTA2IiwibGljZW5zZWUiOiJDbGluaXF1ZSBkZXMgw4lyYWJsZXMi
            LCJjb250YWN0IjoiQW5hw69zIE1hcnRpbiIsImVtYWlsIjoiYW5haXNAZXhhbXBs
            ZS5vcmciLCJzdGF0dXMiOiJlbnRyZXByaXNlIiwic2VhdHMiOjEyLCJ3aW5kb3dz
            Ijp0cnVlLCJhbmRyb2lkIjpmYWxzZSwia2luZCI6InBheWFudGUiLCJtZXNzYWdl
            IjoiQm9uam91cixcbjEyIHBvc3Rlcy4iLCJzb3VyY2UiOiJzaXRlIn0
            -----FIN DEMANDE DE LICENCE ALGOSAFE-----
            """;
        var r = LicenceRequest.FromText(text);
        Assert.Equal("Clinique des Érables", r.Licensee);
        Assert.Equal("entreprise", r.Status);
        Assert.Equal(12, r.Seats);
        Assert.True(r.Windows);
        Assert.False(r.Android);
        Assert.Equal(LicenceTerms.Paid, r.Kind);
        Assert.Equal("Bonjour,\n12 postes.", r.Message);
    }

    [Theory]
    [InlineData("", "a@b.fr", "particulier", 1, true, "gratuite")]
    [InlineData("X", "pas-une-adresse", "particulier", 1, true, "gratuite")]
    [InlineData("X", "a@b.fr", "inconnu", 1, true, "gratuite")]
    [InlineData("X", "a@b.fr", "particulier", 0, true, "gratuite")]
    [InlineData("X", "a@b.fr", "particulier", 1, false, "gratuite")]
    [InlineData("X", "a@b.fr", "particulier", 1, true, "offerte")]
    public void Refuses_incomplete_requests(string licensee, string email, string status, int seats, bool windows, string kind) =>
        Assert.Throws<ArgumentException>(() => LicenceRequest.Create(licensee, "", email, status, seats, windows, false, kind, "", "test", Today));

    [Fact]
    public void Refuses_text_without_a_request()
    {
        Assert.Throws<InvalidDataException>(() => LicenceRequest.FromText("Bonjour, je voudrais une licence."));
        Assert.Throws<InvalidDataException>(() => LicenceRequest.FromText(LicenceRequest.Begin + "\nAAAA\n" + LicenceRequest.End));
    }
}
